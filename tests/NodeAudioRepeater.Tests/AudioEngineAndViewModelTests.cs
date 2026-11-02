using System;
using System.IO;
using System.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;

namespace NodeAudioRepeater.Tests;

public sealed class AudioEngineAndViewModelTests
{
    [Fact]
    public void BufferConverter_Handles32BitPcmAndNaNSafely()
    {
        Span<float> src = [0.5f, -0.5f, float.NaN, 1.5f];
        Span<byte> bytes = stackalloc byte[src.Length * 4];
        Span<float> decoded = stackalloc float[src.Length];

        BufferConverter.ConvertFromFloat32(src, bytes, 2, 2, 32, AudioEncoding.Pcm);
        BufferConverter.ConvertToFloat32(bytes, decoded, 2, 2, 32, AudioEncoding.Pcm);

        Assert.InRange(decoded[0], 0.499f, 0.501f);
        Assert.InRange(decoded[1], -0.501f, -0.499f);
        Assert.Equal(0.0f, decoded[2], 4);
        Assert.InRange(decoded[3], 0.999f, 1.001f);
    }

    [Fact]
    public void RingBuffer_PreservesMultiChannelFrameAlignmentOnPartialWrite()
    {
        var ring = new LockFreeSpscRingBuffer<float>(minimumCapacity: 64, elementAlignment: 6);
        float[] frame6Ch = [1f, 2f, 3f, 4f, 5f, 6f, 1f, 2f, 3f, 4f, 5f, 6f];

        int totalWritten = 0;
        for (int i = 0; i < 10; i++)
        {
            int w = ring.Write(frame6Ch);
            Assert.Equal(0, w % 6);
            totalWritten += w;
        }

        Assert.Equal(0, totalWritten % 6);
        Assert.Equal(0, ring.Count % 6);
    }

    [Fact]
    public void RepeaterNode_DynamicallyMaintainsOccupiedPlusOneFreePins()
    {
        var graph = new AudioRoutingGraphModel();
        var fmt = AudioFormat.StandardStereo48k;
        var cfg = AudioStreamConfig.Standard(48000, 2);

        var in1 = new InputDeviceNode("in1", "Mic 1", "d1", "Mic 1", fmt, cfg);
        var in2 = new InputDeviceNode("in2", "Mic 2", "d2", "Mic 2", fmt, cfg);
        var mixer = new AudioMixerNode("rep", "Repeater", 2, fmt);
        var out1 = new OutputDeviceNode("out1", "Spk 1", "d3", "Spk 1", fmt, cfg);
        var out2 = new OutputDeviceNode("out2", "Spk 2", "d4", "Spk 2", fmt, cfg);

        graph.AddNode(in1);
        graph.AddNode(in2);
        graph.AddNode(mixer);
        graph.AddNode(out1);
        graph.AddNode(out2);

        // Initially: 0 occupied + 1 free input, 0 occupied + 1 free output
        Assert.Single(mixer.InputPins);
        Assert.Single(mixer.OutputPins);

        var linkIn1 = graph.Connect("in1", "rep");
        // Now: 1 occupied + 1 free input = 2 input pins
        Assert.Equal(2, mixer.InputPins.Count);
        Assert.Single(mixer.OutputPins);

        var linkIn2 = graph.Connect("in2", "rep");
        // Now: 2 occupied + 1 free input = 3 input pins
        Assert.Equal(3, mixer.InputPins.Count);

        var linkOut1 = graph.Connect("rep", "out1");
        var linkOut2 = graph.Connect("rep", "out2");
        // Now: 2 occupied + 1 free output = 3 output pins
        Assert.Equal(3, mixer.OutputPins.Count);

        // Disconnect 1 input and 1 output -> shrinks back to (1 occupied + 1 free) = 2 pins
        graph.Disconnect(linkIn1.Id);
        graph.Disconnect(linkOut1.Id);
        Assert.Equal(2, mixer.InputPins.Count);
        Assert.Equal(2, mixer.OutputPins.Count);
    }

    [Fact]
    public void SingleSourceOfTruth_SynchronizesGraphTableAndDslAndMeterHoldAndClip()
    {
        string tempSettings = Path.Combine(Path.GetTempPath(), $"nar_test_{Guid.NewGuid():N}.json");
        try
        {
            var mockEnumerator = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
            using var audioService = new DesktopAudioService(mockEnumerator);
            var settingsService = new AppSettingsService(tempSettings);
            using var vm = new MainViewModel(audioService, new StringDslService(), settingsService);

            // Default template has: in-mic -> repeater-main -> out-speakers
            var repeater = vm.Nodes.Single(n => n.IsMixerNode);
            Assert.Equal(2, repeater.InputPins.Count);  // 1 connected + 1 free
            Assert.Equal(2, repeater.OutputPins.Count); // 1 connected + 1 free

            // Table RouteRow mutation updates Central Store and ConnectionViewModel in-place
            var routeRow = vm.RouteRows.First();
            var connVm = vm.Connections.First(c => c.Id == routeRow.ConnectionId);
            routeRow.Volume = 1.5f;
            Assert.Equal(1.5f, connVm.Volume, 3);
            Assert.Equal(1.5f, vm.StateStore.Graph.GetLink(routeRow.ConnectionId)!.Volume, 3);

            // dB VU Meter, 5-second Local Maximum (Peak Hold), and sticky CLIP
            var t0 = DateTimeOffset.UtcNow;
            repeater.UpdatePeakLevel(0.5f, t0); // ~ -6.02 dB
            Assert.InRange(repeater.PeakDecibels, -6.1, -6.0);
            Assert.False(repeater.IsClipping);
            Assert.Equal(0.5f, repeater.PeakHoldLevel, 3);

            // Drop level to 0.1f at t0 + 3s -> Peak Hold stays at 0.5f (< 5 seconds)
            repeater.UpdatePeakLevel(0.1f, t0.AddSeconds(3.0));
            Assert.Equal(0.5f, repeater.PeakHoldLevel, 3);

            // At t0 + 5.1s -> Peak Hold updates to current 0.1f
            repeater.UpdatePeakLevel(0.1f, t0.AddSeconds(5.1));
            Assert.Equal(0.1f, repeater.PeakHoldLevel, 3);

            // Trigger Clipping (>= 1.0f / 0 dBFS) -> Sticky until reset/restart
            repeater.UpdatePeakLevel(1.05f, t0.AddSeconds(6.0));
            Assert.True(repeater.IsClipping);
            repeater.UpdatePeakLevel(0.0f, t0.AddSeconds(15.0));
            Assert.True(repeater.IsClipping); // Still sticky!

            // Reset XRun/Clip counters clears sticky CLIP
            vm.ResetXrunCountersCommand.Execute(null);
            Assert.False(repeater.IsClipping);
        }
        finally
        {
            if (File.Exists(tempSettings)) File.Delete(tempSettings);
        }
    }
}