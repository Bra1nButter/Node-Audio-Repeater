using System;
using System.IO;
using System.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization;
using NodeAudioRepeater.Core.Serialization.Json;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.Engine;

public sealed class AutoBufferAndPerNodeBufferTests
{
    [Fact]
    public void AutoBufferPolicy_AlignsToHardwareCapabilities_AcrossRatesAndDrivers()
    {
        // VAC MS=3 @ 96kHz: Min=288, Fund=288, Max=864
        var vacMs3 = new AudioDevicePeriodCapabilities(288, 864, 288, 864, SupportsAudioClient3: true);
        Assert.Equal(288, AutoBufferPolicy.ResolveInitialAutoBuffer(96000, vacMs3, exclusiveMode: false));
        Assert.Equal(576, AutoBufferPolicy.GetNextEscalationBufferSize(288, 96000, vacMs3, exclusiveMode: false));
        Assert.Equal(864, AutoBufferPolicy.GetNextEscalationBufferSize(576, 96000, vacMs3, exclusiveMode: false));
        Assert.Equal(1024, AutoBufferPolicy.GetNextEscalationBufferSize(864, 96000, vacMs3, exclusiveMode: false));
        Assert.Equal(2048, AutoBufferPolicy.GetNextEscalationBufferSize(1024, 96000, vacMs3, exclusiveMode: false));
        Assert.Equal(2048, AutoBufferPolicy.GetNextEscalationBufferSize(2048, 96000, vacMs3, exclusiveMode: false));

        // Legacy Shared Voicemod @ 48kHz (no IAudioClient3): uses exact DefaultPeriodFrames = 480
        var legacyVoicemod = new AudioDevicePeriodCapabilities(480, 480, 480, 480, SupportsAudioClient3: false);
        Assert.Equal(480, AutoBufferPolicy.ResolveInitialAutoBuffer(48000, legacyVoicemod, exclusiveMode: false));

        // Physical DAC @ 48kHz / 96kHz / 192kHz
        var dac48 = new AudioDevicePeriodCapabilities(128, 480, 128, 480, SupportsAudioClient3: true);
        var dac96 = new AudioDevicePeriodCapabilities(256, 960, 256, 960, SupportsAudioClient3: true);
        var dac192 = new AudioDevicePeriodCapabilities(512, 1920, 256, 1920, SupportsAudioClient3: true);

        Assert.Equal(128, AutoBufferPolicy.ResolveInitialAutoBuffer(48000, dac48, exclusiveMode: false));
        Assert.Equal(256, AutoBufferPolicy.ResolveInitialAutoBuffer(96000, dac96, exclusiveMode: false));
        Assert.Equal(512, AutoBufferPolicy.ResolveInitialAutoBuffer(192000, dac192, exclusiveMode: false));
    }

    [Fact]
    public void AutoBufferSupervisor_VariantA_EscalatesTierAThenTierB_WithCooldownAndNoAutoStepDown()
    {
        var sup = new AutoBufferSupervisor { IsEnabled = true };
        var caps = new AudioDevicePeriodCapabilities(256, 960, 256, 960, SupportsAudioClient3: true);
        var t0 = new DateTimeOffset(2026, 11, 19, 18, 0, 0, TimeSpan.Zero);

        // Register initial state
        Assert.Null(sup.EvaluateNode("in-1", true, false, 256, 96000, caps, false, 0, t0));

        // Within 2s startup grace period -> ignored
        Assert.Null(sup.EvaluateNode("in-1", true, false, 256, 96000, caps, false, 5, t0.AddSeconds(1.0)));

        // After grace period: 2 glitch events -> Tier A (+3 ms cushion, zero restart)
        Assert.Null(sup.EvaluateNode("in-1", true, false, 256, 96000, caps, false, 6, t0.AddSeconds(3.0)));
        var tierA1 = sup.EvaluateNode("in-1", true, false, 256, 96000, caps, false, 7, t0.AddSeconds(3.5));
        Assert.NotNull(tierA1);
        Assert.True(tierA1!.EscalatedCushion);
        Assert.False(tierA1.EscalatedHardwareBuffer);
        Assert.Equal(3, tierA1.ExtraCushionMs);

        // Cooldown prevents immediate re-trigger
        Assert.Null(sup.EvaluateNode("in-1", true, false, 256, 96000, caps, false, 10, t0.AddSeconds(4.5)));

        // Master output skips Tier A and escalates Tier B hardware buffer (256 -> 512)
        Assert.Null(sup.EvaluateNode("out-master", true, true, 256, 96000, caps, false, 0, t0));
        Assert.Null(sup.EvaluateNode("out-master", true, true, 256, 96000, caps, false, 1, t0.AddSeconds(3.0)));
        Assert.Null(sup.EvaluateNode("out-master", true, true, 256, 96000, caps, false, 2, t0.AddSeconds(3.2)));
        var tierB = sup.EvaluateNode("out-master", true, true, 256, 96000, caps, false, 3, t0.AddSeconds(3.4));
        Assert.NotNull(tierB);
        Assert.True(tierB!.EscalatedHardwareBuffer);
        Assert.Equal(256, tierB.PreviousBufferFrames);
        Assert.Equal(512, tierB.NewBufferFrames);

        // Long clean interval must NEVER step back down (Variant A)
        Assert.Null(sup.EvaluateNode("out-master", true, true, 512, 96000, caps, false, 3, t0.AddMinutes(10)));
    }

    [Fact]
    public void PerNodeBuffers_GlobalChangePreservesManualAndAutoNodes_AndSupports2048AndRoundtrip()
    {
        var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        string tempSettings = Path.Combine(Path.GetTempPath(), $"nar_test_settings_{Guid.NewGuid():N}.json");
        try
        {
            using var audioSvc = new DesktopAudioService(mockEnum);
            var settingsSvc = new AppSettingsService(tempSettings);
            using var vm = new MainViewModel(audioSvc, new StringDslService(), settingsSvc);

            var inNode = vm.Nodes.First(n => n.IsInputDevice);
            var outNode = vm.Nodes.First(n => n.IsOutputDevice);

            // Both start as Global
            Assert.Equal(NodeBufferMode.Global, inNode.BufferMode);
            Assert.Equal(NodeBufferMode.Global, outNode.BufferMode);

            // Pin input node to Manual 2048, set output node to Auto
            inNode.SelectedBufferOption = BufferOptionItem.NodeOptions.First(o => o.FrameSize == 2048);
            outNode.SelectedBufferOption = BufferOptionItem.AutoOption;

            Assert.Equal(NodeBufferMode.Manual, inNode.BufferMode);
            Assert.Equal(2048, inNode.BufferFrameSize);
            Assert.Equal(NodeBufferMode.Auto, outNode.BufferMode);
            Assert.True(outNode.IsEffectiveAutoBuffer);

            // Add another Global input node and change Global buffer to 512
            vm.AddInputNode();
            var globalNode = vm.Nodes.Last(n => n.IsInputDevice);
            Assert.Equal(NodeBufferMode.Global, globalNode.BufferMode);

            vm.MasterBufferFrameSize = 512;

            // Global node follows 512; Manual(2048) and Auto stay preserved!
            Assert.Equal(512, globalNode.BufferFrameSize);
            Assert.Equal(NodeBufferMode.Manual, inNode.BufferMode);
            Assert.Equal(2048, inNode.BufferFrameSize);
            Assert.Equal(NodeBufferMode.Auto, outNode.BufferMode);

            // Preset JSON round-trip preserves BufferMode + Manual 2048 + Global Auto
            vm.IsGlobalAutoBuffer = true;
            string json = vm.ExportPresetToJson("BufferModeTest");
            var dto = PresetSerializer.Deserialize(json);
            Assert.True(dto.EngineSettings.AutoBufferMode);

            var restoredGraph = dto.ToGraphModel();
            var restoredIn = (InputDeviceNode)restoredGraph.GetNode(inNode.Id)!;
            var restoredOut = (OutputDeviceNode)restoredGraph.GetNode(outNode.Id)!;
            var restoredGlobal = (InputDeviceNode)restoredGraph.GetNode(globalNode.Id)!;

            Assert.Equal(NodeBufferMode.Manual, restoredIn.BufferMode);
            Assert.Equal(2048, restoredIn.StreamConfig.BufferFrameSize);
            Assert.Equal(NodeBufferMode.Auto, restoredOut.BufferMode);
            Assert.Equal(NodeBufferMode.Global, restoredGlobal.BufferMode);

            // RcuPlanCompiler handles mixed Global=64 + Manual=2048 safely without buffer overflow
            var compiler = new RcuPlanCompiler();
            using var plan = compiler.Compile(restoredGraph, bufferFrameSize: 64);
            Assert.True(plan.MaxFramesPerBuffer >= 2048);
        }
        finally
        {
            if (File.Exists(tempSettings)) File.Delete(tempSettings);
        }
    }

    [Fact]
    public void NodeViewModel_AutoBufferHighlight_TurnsOnWhenAdjustedAndClearsOnReset()
    {
        var node = new NodeViewModel("in-1", "Line 4", AudioNodeType.InputDevice);
        node.SelectedBufferOption = BufferOptionItem.AutoOption;

        Assert.False(node.IsAutoBufferAdjusted);
        node.MarkAutoBufferAdjusted(512, 3, "Автоувеличение 256 -> 512");

        Assert.True(node.IsAutoBufferAdjusted);
        Assert.Equal(512, node.BufferFrameSize);
        Assert.Contains("↑512f", node.LatencyMsText);

        node.ClearAutoBufferAdjustment();
        Assert.False(node.IsAutoBufferAdjusted);
        Assert.DoesNotContain("↑", node.LatencyMsText);
    }

    [Fact]
    public void StringDslService_RoundTripsBufferModes_AndSupports2048()
    {
        var dslSvc = new StringDslService();
        var graph = new AudioRoutingGraphModel();
        var fmt = AudioFormat.Canonical(96000, 2);

        graph.AddNode(new InputDeviceNode("in-1", "Line1", "d1", "Line1", fmt, new AudioStreamConfig(2048, false, 96000, 32, 2))
        {
            BufferMode = NodeBufferMode.Manual,
            ManualBufferFrameSize = 2048
        });
        graph.AddNode(new OutputDeviceNode("out-1", "Headphones", "d2", "Headphones", fmt, new AudioStreamConfig(256, false, 96000, 32, 2))
        {
            BufferMode = NodeBufferMode.Auto
        });
        graph.Connect("in-1", "out-1");

        string text = dslSvc.FormatGraphToDsl(graph);
        Assert.Contains("Buffer=2048 | BufferMode=Manual", text);
        Assert.Contains("BufferMode=Auto", text);

        var parsed = dslSvc.ParseDslToGraph(text);
        Assert.True(parsed.Success);
        var inParsed = (InputDeviceNode)parsed.Graph!.GetNode("in-1")!;
        var outParsed = (OutputDeviceNode)parsed.Graph!.GetNode("out-1")!;
        Assert.Equal(NodeBufferMode.Manual, inParsed.BufferMode);
        Assert.Equal(2048, inParsed.StreamConfig.BufferFrameSize);
        Assert.Equal(NodeBufferMode.Auto, outParsed.BufferMode);
    }
}