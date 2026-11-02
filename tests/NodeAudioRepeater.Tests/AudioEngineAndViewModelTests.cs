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

        Assert.Single(mixer.InputPins);
        Assert.Single(mixer.OutputPins);

        var linkIn1 = graph.Connect("in1", "rep");
        Assert.Equal(2, mixer.InputPins.Count);
        Assert.Single(mixer.OutputPins);

        var linkIn2 = graph.Connect("in2", "rep");
        Assert.Equal(3, mixer.InputPins.Count);

        var linkOut1 = graph.Connect("rep", "out1");
        var linkOut2 = graph.Connect("rep", "out2");
        Assert.Equal(3, mixer.OutputPins.Count);

        graph.Disconnect(linkIn1.Id);
        graph.Disconnect(linkOut1.Id);
        Assert.Equal(2, mixer.InputPins.Count);
        Assert.Equal(2, mixer.OutputPins.Count);
    }

    [Fact]
    public void BackgroundTrayMode_ContinuesCountingUnderrunsAndOverruns()
    {
        string tempSettings = Path.Combine(Path.GetTempPath(), $"nar_tray_test_{Guid.NewGuid():N}.json");
        try
        {
            var mockEnumerator = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
            using var audioService = new DesktopAudioService(mockEnumerator);
            var settingsService = new AppSettingsService(tempSettings);
            using var vm = new MainViewModel(audioService, new StringDslService(), settingsService);

            Assert.True(vm.MinimizeToTrayOnClose);

            vm.StartEngine();
            Assert.True(vm.IsRunning);

            // Enter background tray mode
            vm.EnterBackgroundMode();
            Assert.True(vm.IsInBackgroundTrayMode);

            // Simulate an underrun on the capture buffer while in background tray mode
            var inNode = vm.Nodes.First(n => n.IsInputDevice);
            var capBuffer = audioService.Engine.ActivePlan!.GetCaptureBuffer(inNode.Id)!;
            Span<float> dummyRead = stackalloc float[64];
            capBuffer.Read(dummyRead); // Triggers underrun on empty buffer

            var t0 = DateTimeOffset.UtcNow;
            vm.UpdateNodeTelemetry(t0);

            Assert.True(vm.Underruns >= 1);
            Assert.True(inNode.NodeUnderruns >= 1);
            Assert.Equal(NodeAlertState.XrunWarning, inNode.AlertState);

            // Restore from background tray mode
            vm.ExitBackgroundMode();
            Assert.False(vm.IsInBackgroundTrayMode);
            Assert.True(vm.Underruns >= 1);
        }
        finally
        {
            if (File.Exists(tempSettings)) File.Delete(tempSettings);
        }
    }
}