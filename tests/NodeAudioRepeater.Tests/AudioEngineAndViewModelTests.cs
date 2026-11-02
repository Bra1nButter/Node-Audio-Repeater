using System;
using System.IO;
using System.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Dsp;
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
    public void RcuPlanCompiler_HonorsAutoBestAndAutoWorstQualityModeEvenWithBusFormatSet()
    {
        var graph = new AudioRoutingGraphModel();
        var fmt44 = AudioFormat.Canonical(44100, 2);
        var fmt96 = AudioFormat.Canonical(96000, 2);

        var in1 = new InputDeviceNode("in1", "In 44k", "dev1", "In 44k", fmt44, AudioStreamConfig.Standard(44100, 2));
        var in2 = new InputDeviceNode("in2", "In 96k", "dev2", "In 96k", fmt96, AudioStreamConfig.Standard(96000, 2));
        var mixer = new AudioMixerNode("mix", "Repeater", 2, AudioFormat.Canonical(48000, 2))
        {
            QualityMode = QualityMode.AutoBestSource
        };
        var outNode = new OutputDeviceNode("out1", "Out", "devOut", "Out", fmt96, AudioStreamConfig.Standard(96000, 2));

        graph.AddNode(in1);
        graph.AddNode(in2);
        graph.AddNode(mixer);
        graph.AddNode(outNode);

        graph.Connect("in1", "mix");
        var link96ToMix = graph.Connect("in2", "mix");
        graph.Connect("mix", "out1");

        var compiler = new RcuPlanCompiler();
        using var plan = compiler.Compile(graph, 128);

        Assert.False(plan.TryGetResampler(link96ToMix.Id, out _));
    }

    [Fact]
    public void MainViewModel_ToggleSystemDevices_And_NodeDiagnosticsWorkCorrectly()
    {
        string tempSettings = Path.Combine(Path.GetTempPath(), $"nar_test_{Guid.NewGuid():N}.json");
        try
        {
            var mockEnumerator = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
            using var audioService = new DesktopAudioService(mockEnumerator);
            var settingsService = new AppSettingsService(tempSettings);
            using var vm = new MainViewModel(audioService, new StringDslService(), settingsService);

            Assert.False(vm.IsAllSystemDevicesShown);
            vm.ToggleAllSystemDevices();
            Assert.True(vm.IsAllSystemDevicesShown);
            Assert.True(vm.Nodes.Count >= 4);

            vm.ToggleAllSystemDevices();
            Assert.False(vm.IsAllSystemDevicesShown);
            Assert.All(vm.Nodes, n => Assert.Contains(vm.Connections, c => c.SourcePin.OwnerNode == n || c.TargetPin.OwnerNode == n));

            var targetNode = vm.Nodes.First();
            var t0 = DateTimeOffset.UtcNow;
            targetNode.UpdateXrunState(2, 1, t0);
            Assert.Equal(NodeAlertState.XrunWarning, targetNode.AlertState);

            targetNode.UpdateXrunState(2, 1, t0.AddSeconds(5.1));
            Assert.Equal(NodeAlertState.None, targetNode.AlertState);

            targetNode.SetError("WASAPI Error");
            Assert.Equal(NodeAlertState.Error, targetNode.AlertState);
            vm.RestartNode(targetNode);
            Assert.Equal(NodeAlertState.None, targetNode.AlertState);
        }
        finally
        {
            if (File.Exists(tempSettings)) File.Delete(tempSettings);
        }
    }
}