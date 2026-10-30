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

        float maxRenderAmplitude = renderBuf.Max(MathF.Abs);
        Assert.True(maxRenderAmplitude > 0.1f, $"Expected active audio output at {bufferQuantum} samples, but got {maxRenderAmplitude}.");

        var capRing = engine.ActivePlan!.GetCaptureBuffer("in-1")!;
        Assert.Equal(0, capRing.OverrunCount);
    }

    [Theory]
    [InlineData(44100, 48000)]
    [InlineData(96000, 48000)]
    [InlineData(48000, 96000)]
    public void MultiRateResamplingPipeline_StreamsContinuousSineWave_WithoutZeroDropoutGlitches(int inputRate, int outputRate)
    {
        using var engine = new AudioGraphEngine();

        var inFmt = AudioFormat.Canonical(inputRate, 2);
        var outFmt = AudioFormat.Canonical(outputRate, 2);
        var inCfg = new AudioStreamConfig(128, false, inputRate, 32, 2);
        var outCfg = new AudioStreamConfig(128, false, outputRate, 32, 2);

        var graph = new AudioRoutingGraphModel();
        graph.AddNode(new InputDeviceNode("in-1", "Mic", "cap-1", "Mic", inFmt, inCfg));
        graph.AddNode(new AudioMixerNode("mix-1", "Repeater", 2, outFmt));
        graph.AddNode(new OutputDeviceNode("out-1", "Spk", "ren-1", "Spk", outFmt, outCfg));
        graph.Connect("in-1", "mix-1");
        graph.Connect("mix-1", "out-1");

        engine.SetGraph(graph, 128);
        engine.Start();

        int outFramesPerBlock = 256;
        int inFramesPerBlock = (int)Math.Round(outFramesPerBlock * ((double)inputRate / outputRate));
        float[] inBuf = new float[inFramesPerBlock * 2];
        float[] outBuf = new float[outFramesPerBlock * 2];

        double phase = 0.0;
        double phaseStep = 2.0 * Math.PI * 440.0 / inputRate;

        // Warm up filter history and run steady-state blocks
        for (int b = 0; b < 15; b++)
        {
            for (int f = 0; f < inFramesPerBlock; f++)
            {
                float s = (float)Math.Sin(phase) * 0.7f;
                phase += phaseStep;
                inBuf[f * 2] = s;
                inBuf[f * 2 + 1] = s;
            }

            engine.HandleCaptureCallback("in-1", inBuf, inFramesPerBlock, 2);
            engine.HandleRenderCallback("out-1", outBuf, outFramesPerBlock, 2);
        }

        // Verify second half of output buffer is NOT zero-filled (fixes 96k -> 48k half-block dropout bug)
        int secondHalfOffset = outFramesPerBlock; // second half of stereo float array
        float secondHalfPeak = 0f;
        for (int i = secondHalfOffset; i < outBuf.Length; i++)
        {
            float abs = MathF.Abs(outBuf[i]);
            if (abs > secondHalfPeak) secondHalfPeak = abs;
        }

        Assert.True(secondHalfPeak > 0.25f, $"Second half of resampled block ({inputRate} -> {outputRate}) had peak {secondHalfPeak}, indicating dropout.");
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

        for (int i = 0; i < 40; i++)
        {
            engine.HandleCaptureCallback("in-1", block, 480, 2);
        }

        var capRing = engine.ActivePlan!.GetCaptureBuffer("in-1")!;
        Assert.Equal(0, capRing.OverrunCount);

        float[] renderOut = new float[256 * 2];
        for (int i = 0; i < 30; i++)
        {
            engine.HandleRenderCallback("out-1", renderOut, 256, 2);
        }

        Assert.All(renderOut, s => Assert.False(float.IsNaN(s) || float.IsInfinity(s)));
    }

    [Fact]
    public void PopulateAllSystemDevices_AddsAllEndpointsWithoutOverlap_AndWorksWithRepeaters()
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

        var inputs = vm.Nodes.Where(n => n.IsInputDevice).OrderBy(n => n.Y).ToList();
        var outputs = vm.Nodes.Where(n => n.IsOutputDevice).OrderBy(n => n.Y).ToList();
        Assert.Equal(2, inputs.Count);
        Assert.Equal(2, outputs.Count);

        // Verify nodes do not overlap vertically (spacing >= 300px, card height ~270px)
        Assert.True(inputs[1].Y - inputs[0].Y >= 300.0);
        Assert.True(outputs[1].Y - outputs[0].Y >= 300.0);

        // Connect second input (96kHz Mono) to second output (96kHz Stereo) -> auto-creates repeater
        int repeatersBefore = vm.Nodes.Count(n => n.IsMixerNode);
        bool connected = vm.ConnectPins(inputs[1].OutputPins[0], outputs[1].InputPins[0]);
        Assert.True(connected);
        Assert.Equal(repeatersBefore + 1, vm.Nodes.Count(n => n.IsMixerNode));
    }

    [Fact]
    public void QualityModePickers_AutoBestSource_And_AutoWorstSource_UpdateRepeaterFormat()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        vm.ClearGraphCommand.Execute(null);

        var inLow = new NodeViewModel("in-low", "Low Mic", AudioNodeType.InputDevice, 60, 60)
        {
            DeviceId = "mock-capture-default",
            SampleRate = 44100,
            BitDepth = 16,
            Channels = 1
        };
        var inHigh = new NodeViewModel("in-high", "High Mic", AudioNodeType.InputDevice, 60, 380)
        {
            DeviceId = "mock-capture-default",
            SampleRate = 96000,
            BitDepth = 32,
            Channels = 6
        };
        var repeater = new NodeViewModel("rep-1", "Repeater", AudioNodeType.Mixer, 480, 200)
        {
            QualityMode = QualityMode.AutoBestSource
        };

        vm.Nodes.Add(inLow);
        vm.Nodes.Add(inHigh);
        vm.Nodes.Add(repeater);
        inLow.OnChanged = () => vm.ResolveAutoQualityModes();
        inHigh.OnChanged = () => vm.ResolveAutoQualityModes();
        repeater.OnChanged = () => vm.ResolveAutoQualityModes();

        vm.ConnectPins(inLow.OutputPins[0], repeater.InputPins[0]);
        vm.ConnectPins(inHigh.OutputPins[0], repeater.InputPins[1]);

        // AutoBestSource must select 96000 Hz, 32-bit, 6ch
        Assert.Equal(96000, repeater.SampleRate);
        Assert.Equal(32, repeater.BitDepth);
        Assert.Equal(6, repeater.Channels);

        // Switch to AutoWorstSource -> must select 44100 Hz, 16-bit, 1ch
        repeater.QualityMode = QualityMode.AutoWorstSource;
        Assert.Equal(44100, repeater.SampleRate);
        Assert.Equal(16, repeater.BitDepth);
        Assert.Equal(1, repeater.Channels);
    }

    [Fact]
    public void DirectInputToOutputConnection_AutomaticallyCreatesIntermediateRepeaterNode()
    {
        using var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        using var service = new DesktopAudioService(mockEnum);
        using var vm = new MainViewModel(service);

        vm.ClearGraphCommand.Execute(null);
        vm.AddInputNodeCommand.Execute(null);
        vm.AddOutputNodeCommand.Execute(null);

        Assert.Equal(2, vm.Nodes.Count);
        Assert.Equal(0, vm.Nodes.Count(n => n.IsMixerNode));

        var inNode = vm.Nodes.First(n => n.IsInputDevice);
        var outNode = vm.Nodes.First(n => n.IsOutputDevice);

        vm.SelectedNewRouteSource = inNode;
        vm.SelectedNewRouteTarget = outNode;
        vm.AddRouteFromTableCommand.Execute(null);

        // A Repeater node must be automatically created and wired: Input -> Repeater -> Output
        Assert.Equal(1, vm.Nodes.Count(n => n.IsMixerNode));
        var autoRepeater = vm.Nodes.Single(n => n.IsMixerNode);
        Assert.Equal(2, vm.Connections.Count);
        Assert.Contains(vm.Connections, c => c.SourcePin.OwnerNode == inNode && c.TargetPin.OwnerNode == autoRepeater);
        Assert.Contains(vm.Connections, c => c.SourcePin.OwnerNode == autoRepeater && c.TargetPin.OwnerNode == outNode);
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
            vm.CenterViewportOnMinimapPoint(104, 80);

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