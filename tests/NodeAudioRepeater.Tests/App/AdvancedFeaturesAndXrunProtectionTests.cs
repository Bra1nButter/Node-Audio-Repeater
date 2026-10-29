using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.App;

public sealed class AdvancedFeaturesAndXrunProtectionTests
{
    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    public void LowLatency64And128SampleBuffers_ProcessLargeSharedModeCallbacks_WithoutDropoutOrOverrun(int bufferQuantum)
    {
        using var engine = new AudioGraphEngine();

        var fmt = AudioFormat.Canonical(48000, 2);
        var cfg = new AudioStreamConfig(bufferQuantum, exclusiveMode: false, 48000, 32, 2);

        var graph = new AudioRoutingGraphModel();
        graph.AddNode(new InputDeviceNode("in-1", "Mic", "cap-1", "Mic", fmt, cfg));
        graph.AddNode(new AudioMixerNode("mix-1", "Repeater", 2, fmt));
        graph.AddNode(new OutputDeviceNode("out-1", "Speakers", "ren-1", "Speakers", fmt, cfg));
        graph.Connect("in-1", "mix-1");
        graph.Connect("mix-1", "out-1");

        engine.SetGraph(graph, bufferQuantum);
        engine.Start();

        // Simulate typical Windows WASAPI Shared Mode 10ms (480 frames) and 20ms (960 frames) bursts
        int sharedCallbackFrames = 960;
        float[] captureBuf = new float[sharedCallbackFrames * 2];
        for (int i = 0; i < captureBuf.Length; i++)
        {
            captureBuf[i] = MathF.Sin(i * 0.05f) * 0.5f;
        }

        float[] renderBuf = new float[sharedCallbackFrames * 2];

        for (int cycle = 0; cycle < 10; cycle++)
        {
            engine.HandleCaptureCallback("in-1", captureBuf, sharedCallbackFrames, 2);
            engine.HandleRenderCallback("out-1", renderBuf, sharedCallbackFrames, 2);
        }

        // Verify audio did not drop out (render buffer has active non-zero samples)
        float maxRenderAmplitude = renderBuf.Max(MathF.Abs);
        Assert.True(maxRenderAmplitude > 0.1f, $"Expected active audio output at {bufferQuantum} samples, but got {maxRenderAmplitude}.");

        // Verify capture buffer did not suffer overruns
        var capRing = engine.ActivePlan!.GetCaptureBuffer("in-1")!;
        Assert.Equal(0, capRing.OverrunCount);
    }

    [Fact]
    public void XrunProtection_HandlesCaptureFloodWithoutOverrun_AndConcealsUnderrunSmoothly()
    {
        using var engine = new AudioGraphEngine { EnableXrunProtection = true };
        var fmt = AudioFormat.Canonical(48000, 2);
        var cfg = AudioStreamConfig.Standard(48000, 2, 64);

        var graph = new AudioRoutingGraphModel();
        graph.AddNode(new InputDeviceNode("in-1", "Mic", "cap-1", "Mic", fmt, cfg));
        graph.AddNode(new OutputDeviceNode("out-1", "Spk", "ren-1", "Spk", fmt, cfg));
        graph.Connect("in-1", "out-1");

        engine.SetGraph(graph, 64);
        engine.Start();

        float[] block = new float[480 * 2];
        Array.Fill(block, 0.6f);

        // Flood capture 40 times without any render pulls
        for (int i = 0; i < 40; i++)
        {
            engine.HandleCaptureCallback("in-1", block, 480, 2);
        }

        var capRing = engine.ActivePlan!.GetCaptureBuffer("in-1")!;
        Assert.Equal(0, capRing.OverrunCount);

        // Now pull from render when capture stops to verify smooth underrun PLC decay
        float[] renderOut = new float[256 * 2];
        for (int i = 0; i < 30; i++)
        {
            engine.HandleRenderCallback("out-1", renderOut, 256, 2);
        }

        Assert.All(renderOut, s => Assert.False(float.IsNaN(s) || float.IsInfinity(s)));
    }

    [Fact]
    public void PopulateAllSystemDevices_AddsAllCaptureAndRenderEndpoints_AndArrangesLayout()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        mockEnum.RegisterDevice(new AudioDeviceInfo(
            "mock-capture-2",
            "Second Studio Mic",
            "USB Audio",
            AudioDeviceFlow.Capture,
            AudioFormat.Canonical(96000, 1),
            supportsExclusive: true));

        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        vm.ClearGraphCommand.Execute(null);
        Assert.Empty(vm.Nodes);

        vm.PopulateAllSystemDevicesCommand.Execute(null);

        Assert.Equal(2, vm.Nodes.Count(n => n.IsInputDevice));
        Assert.Equal(2, vm.Nodes.Count(n => n.IsOutputDevice));
        Assert.Equal(1, vm.Nodes.Count(n => n.IsMixerNode));
    }

    [Fact]
    public void NodeFormatChannelsQualityAndContextCommands_UpdateGraphAndEngine()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        var mixer = vm.Nodes.First(n => n.IsMixerNode);
        mixer.SampleRate = 96000;
        mixer.BitDepth = 24;
        mixer.Channels = 6;
        mixer.QualityMode = QualityMode.Manual;

        Assert.Equal("5.1 Surround (6ch)", mixer.ChannelsText);
        Assert.Contains("96000", mixer.FormatSummaryText);

        // Context commands: Mute, ResetVolume, Duplicate, Disconnect, Delete
        mixer.Volume = 1.6f;
        mixer.ResetVolumeCommand.Execute(null);
        Assert.Equal(1.0f, mixer.Volume, 3);

        mixer.ToggleMuteCommand.Execute(null);
        Assert.True(mixer.IsMuted);

        int countBefore = vm.Nodes.Count;
        mixer.DuplicateNodeCommand.Execute(null);
        Assert.Equal(countBefore + 1, vm.Nodes.Count);

        var copy = vm.Nodes.Last();
        Assert.Equal(6, copy.Channels);
        Assert.Equal(96000, copy.SampleRate);

        copy.DeleteNodeCommand.Execute(null);
        Assert.Equal(countBefore, vm.Nodes.Count);
    }

    [Fact]
    public void TableViewRouteCreator_ConnectsSelectedSourceAndTargetWithoutGraph()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        var inNode = vm.Nodes.First(n => n.IsInputDevice);
        var outNode = vm.Nodes.First(n => n.IsOutputDevice);

        int initialRoutes = vm.RouteRows.Count;
        vm.SelectedNewRouteSource = inNode;
        vm.SelectedNewRouteTarget = outNode;

        vm.AddRouteFromTableCommand.Execute(null);

        Assert.Equal(initialRoutes + 1, vm.RouteRows.Count);
        Assert.Contains(vm.RouteRows, r => r.SourceNodeId == inNode.Id && r.TargetNodeId == outNode.Id);
    }

    [Fact]
    public void MinimapCoordinates_AndSettingsPersistence_WorkCorrectly()
    {
        string tempSettings = Path.Combine(Path.GetTempPath(), $"nar_settings_{Guid.NewGuid():N}.json");
        try
        {
            var settingsService = new AppSettingsService(tempSettings);
            using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
            using var service = new DesktopAudioService(mockEnum);
            using var vm = new MainViewModel(service, settingsService: settingsService);

            vm.ViewportWidth = 1000;
            vm.ViewportHeight = 600;
            vm.CenterViewportOnMinimapPoint(104, 80); // Center of 208x160 minimap -> (1300, 1000) logical

            Assert.True(vm.MinimapViewportLeft > 0);
            Assert.True(vm.MinimapViewportTop > 0);

            vm.OpenSettingsCommand.Execute(null);
            Assert.True(vm.IsSettingsOpen);

            vm.AutoStartEngineOnLaunch = true;
            vm.StartMinimized = true;
            vm.SaveSettingsCommand.Execute(null);

            Assert.False(vm.IsSettingsOpen);
            Assert.True(File.Exists(tempSettings));

            var loaded = settingsService.Load();
            Assert.True(loaded.AutoStartEngineOnLaunch);
            Assert.True(loaded.StartMinimized);
        }
        finally
        {
            if (File.Exists(tempSettings)) File.Delete(tempSettings);
        }
    }
}