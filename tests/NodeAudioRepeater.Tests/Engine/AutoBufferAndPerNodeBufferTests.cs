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
        // VAC MS=3 @ 96kHz: Min=288, Fund=288, Max=864 -> targets ~5.3ms -> 576 (exact multiple of 288)
        var vacMs3 = new AudioDevicePeriodCapabilities(288, 864, 288, 864, SupportsAudioClient3: true);
        Assert.Equal(576, AutoBufferPolicy.ResolveInitialAutoBuffer(96000, vacMs3, exclusiveMode: false));
        Assert.Equal(864, AutoBufferPolicy.GetNextEscalationBufferSize(576, 96000, vacMs3, exclusiveMode: false));
        Assert.Equal(1024, AutoBufferPolicy.GetNextEscalationBufferSize(864, 96000, vacMs3, exclusiveMode: false));
        Assert.Equal(2048, AutoBufferPolicy.GetNextEscalationBufferSize(1024, 96000, vacMs3, exclusiveMode: false));
        Assert.Equal(2048, AutoBufferPolicy.GetNextEscalationBufferSize(2048, 96000, vacMs3, exclusiveMode: false));

        // Legacy Shared Voicemod @ 48kHz (no IAudioClient3): uses exact DefaultPeriodFrames = 480
        var legacyVoicemod = new AudioDevicePeriodCapabilities(480, 480, 480, 480, SupportsAudioClient3: false);
        Assert.Equal(480, AutoBufferPolicy.ResolveInitialAutoBuffer(48000, legacyVoicemod, exclusiveMode: false));

        // Physical DAC @ 48kHz / 96kHz / 192kHz (Shared ~5.3ms, Exclusive ~2.7ms)
        var dac48 = new AudioDevicePeriodCapabilities(128, 480, 128, 480, SupportsAudioClient3: true);
        var dac96 = new AudioDevicePeriodCapabilities(256, 960, 256, 960, SupportsAudioClient3: true);
        var dac192 = new AudioDevicePeriodCapabilities(512, 1920, 256, 1920, SupportsAudioClient3: true);

        Assert.Equal(256, AutoBufferPolicy.ResolveInitialAutoBuffer(48000, dac48, exclusiveMode: false));
        Assert.Equal(512, AutoBufferPolicy.ResolveInitialAutoBuffer(96000, dac96, exclusiveMode: false));
        Assert.Equal(1024, AutoBufferPolicy.ResolveInitialAutoBuffer(192000, dac192, exclusiveMode: false));
        Assert.Equal(128, AutoBufferPolicy.ResolveInitialAutoBuffer(48000, dac48, exclusiveMode: true));
    }

    [Fact]
    public void AutoBufferSupervisor_EscalatesCushionAndAutomaticallyRelaxesBackToZeroWhenStable()
    {
        var sup = new AutoBufferSupervisor
        {
            IsEnabled = true,
            CushionRelaxInterval = TimeSpan.FromSeconds(20.0)
        };
        var caps = new AudioDevicePeriodCapabilities(256, 960, 256, 960, SupportsAudioClient3: true);
        var t0 = new DateTimeOffset(2026, 11, 19, 18, 0, 0, TimeSpan.Zero);

        Assert.Null(sup.EvaluateNode("in-1", true, false, 512, 96000, caps, false, 0, t0));

        // Escalate Tier A to +3 ms and +6 ms
        Assert.Null(sup.EvaluateNode("in-1", true, false, 512, 96000, caps, false, 1, t0.AddSeconds(3.0)));
        var up1 = sup.EvaluateNode("in-1", true, false, 512, 96000, caps, false, 2, t0.AddSeconds(3.5));
        Assert.NotNull(up1);
        Assert.True(up1!.EscalatedCushion);
        Assert.Equal(3, up1.ExtraCushionMs);

        Assert.Null(sup.EvaluateNode("in-1", true, false, 512, 96000, caps, false, 3, t0.AddSeconds(7.5)));
        var up2 = sup.EvaluateNode("in-1", true, false, 512, 96000, caps, false, 4, t0.AddSeconds(8.0));
        Assert.NotNull(up2);
        Assert.True(up2!.EscalatedCushion);
        Assert.Equal(6, up2.ExtraCushionMs);

        // No glitches for 19s -> still holding +6 ms
        Assert.Null(sup.EvaluateNode("in-1", true, false, 512, 96000, caps, false, 4, t0.AddSeconds(27.0)));

        // After 20s clean -> relaxes +6 ms -> +3 ms
        var down1 = sup.EvaluateNode("in-1", true, false, 512, 96000, caps, false, 4, t0.AddSeconds(28.5));
        Assert.NotNull(down1);
        Assert.True(down1!.RelaxedCushion);
        Assert.Equal(3, down1.ExtraCushionMs);

        // After another 20s clean -> relaxes +3 ms -> 0 ms
        var down2 = sup.EvaluateNode("in-1", true, false, 512, 96000, caps, false, 4, t0.AddSeconds(49.0));
        Assert.NotNull(down2);
        Assert.True(down2!.RelaxedCushion);
        Assert.Equal(0, down2.ExtraCushionMs);

        // Already at 0 ms -> no further relaxation
        Assert.Null(sup.EvaluateNode("in-1", true, false, 512, 96000, caps, false, 4, t0.AddSeconds(80.0)));
    }

    [Fact]
    public void AutoBufferSupervisor_LegacySharedMode_DoesNotLoopOnFixed960Period()
    {
        var sup = new AutoBufferSupervisor { IsEnabled = true };
        var legacy96 = new AudioDevicePeriodCapabilities(960, 960, 960, 960, SupportsAudioClient3: false);
        var t0 = new DateTimeOffset(2026, 11, 19, 18, 0, 0, TimeSpan.Zero);

        // Master output starts at 960 (legacy Shared Mode)
        Assert.Null(sup.EvaluateNode("out-legacy", true, true, 960, 96000, legacy96, false, 0, t0));

        // 3 glitches -> escalates 960 -> 1024
        Assert.Null(sup.EvaluateNode("out-legacy", true, true, 960, 96000, legacy96, false, 1, t0.AddSeconds(3.0)));
        Assert.Null(sup.EvaluateNode("out-legacy", true, true, 960, 96000, legacy96, false, 2, t0.AddSeconds(3.2)));
        var step1 = sup.EvaluateNode("out-legacy", true, true, 960, 96000, legacy96, false, 3, t0.AddSeconds(3.4));
        Assert.NotNull(step1);
        Assert.True(step1!.EscalatedHardwareBuffer);
        Assert.Equal(1024, step1.NewBufferFrames);

        // Even if driver still reports 960 period, supervisor monotonically tracks 1024 -> next step MUST be 2048, NEVER 1024 again!
        Assert.Null(sup.EvaluateNode("out-legacy", true, true, 960, 96000, legacy96, false, 4, t0.AddSeconds(16.0)));
        Assert.Null(sup.EvaluateNode("out-legacy", true, true, 960, 96000, legacy96, false, 5, t0.AddSeconds(16.2)));
        var step2 = sup.EvaluateNode("out-legacy", true, true, 960, 96000, legacy96, false, 6, t0.AddSeconds(16.4));
        Assert.NotNull(step2);
        Assert.Equal(2048, step2!.NewBufferFrames);

        // At 2048 -> never restarts again!
        Assert.Null(sup.EvaluateNode("out-legacy", true, true, 960, 96000, legacy96, false, 7, t0.AddSeconds(30.0)));
        Assert.Null(sup.EvaluateNode("out-legacy", true, true, 960, 96000, legacy96, false, 8, t0.AddSeconds(30.2)));
        Assert.Null(sup.EvaluateNode("out-legacy", true, true, 960, 96000, legacy96, false, 9, t0.AddSeconds(30.4)));
    }

    [Fact]
    public void PersistAutoBufferAdjustments_SavesAndRestoresLearnedCalibrationAcrossSessions()
    {
        var mockEnum = MockAudioDeviceEnumerator.CreateWithDefaultTestDevices();
        string tempSettings = Path.Combine(Path.GetTempPath(), $"nar_persist_auto_{Guid.NewGuid():N}.json");
        try
        {
            string devId;
            using (var audioSvc = new DesktopAudioService(mockEnum))
            {
                var settingsSvc = new AppSettingsService(tempSettings);
                using var vm = new MainViewModel(audioSvc, new StringDslService(), settingsSvc);
                vm.IsGlobalAutoBuffer = true;
                vm.PersistAutoBufferAdjustments = true;

                var inNode = vm.Nodes.First(n => n.IsInputDevice);
                devId = inNode.DeviceId;

                inNode.MarkAutoBufferAdjusted(1024, 6, "Test escalation");
                vm.StopEngine(); // persists learned calibration instead of wiping it

                Assert.True(vm.LearnedAutoBuffers.ContainsKey(devId));
                Assert.Equal(1024, vm.LearnedAutoBuffers[devId].BufferFrames);
                Assert.Equal(6, vm.LearnedAutoBuffers[devId].ExtraCushionMs);
            }

            // Re-open fresh MainViewModel reading same settings file
            using (var audioSvc2 = new DesktopAudioService(mockEnum))
            {
                var settingsSvc2 = new AppSettingsService(tempSettings);
                using var vm2 = new MainViewModel(audioSvc2, new StringDslService(), settingsSvc2);

                Assert.True(vm2.PersistAutoBufferAdjustments);
                Assert.True(vm2.IsGlobalAutoBuffer);
                Assert.True(vm2.LearnedAutoBuffers.ContainsKey(devId));

                var inNode2 = vm2.Nodes.First(n => n.IsInputDevice);
                vm2.StartEngine();

                Assert.True(inNode2.IsAutoBufferAdjusted);
                Assert.Equal(1024, inNode2.BufferFrameSize);
                Assert.Equal(6, inNode2.AutoAdjustedExtraCushionMs);

                // Explicit reset clears learned calibration
                vm2.ClearAllLearnedAutoBuffers();
                Assert.Empty(vm2.LearnedAutoBuffers);
                Assert.False(inNode2.IsAutoBufferAdjusted);
            }
        }
        finally
        {
            if (File.Exists(tempSettings)) File.Delete(tempSettings);
        }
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

            Assert.Equal(NodeBufferMode.Global, inNode.BufferMode);
            Assert.Equal(NodeBufferMode.Global, outNode.BufferMode);

            inNode.SelectedBufferOption = BufferOptionItem.NodeOptions.First(o => o.FrameSize == 2048);
            outNode.SelectedBufferOption = BufferOptionItem.AutoOption;

            Assert.Equal(NodeBufferMode.Manual, inNode.BufferMode);
            Assert.Equal(2048, inNode.BufferFrameSize);
            Assert.Equal(NodeBufferMode.Auto, outNode.BufferMode);
            Assert.True(outNode.IsEffectiveAutoBuffer);

            vm.AddInputNode();
            var globalNode = vm.Nodes.Last(n => n.IsInputDevice);
            Assert.Equal(NodeBufferMode.Global, globalNode.BufferMode);

            vm.MasterBufferFrameSize = 512;

            Assert.Equal(512, globalNode.BufferFrameSize);
            Assert.Equal(NodeBufferMode.Manual, inNode.BufferMode);
            Assert.Equal(2048, inNode.BufferFrameSize);
            Assert.Equal(NodeBufferMode.Auto, outNode.BufferMode);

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
    public void NodeViewModel_AutoBufferHighlight_TurnsOnWhenAdjustedAndClearsOnCushionRelax()
    {
        var node = new NodeViewModel("in-1", "Line 4", AudioNodeType.InputDevice);
        node.SelectedBufferOption = BufferOptionItem.AutoOption;

        Assert.False(node.IsAutoBufferAdjusted);
        node.MarkAutoBufferAdjusted(256, 6, "Расширение подушки");
        Assert.True(node.IsAutoBufferAdjusted);
        Assert.Contains("(+6мс)", node.LatencyMsText);

        node.ApplyAutoCushionRelaxed(256, 256, 3, "Плавное уменьшение");
        Assert.True(node.IsAutoBufferAdjusted);
        Assert.Contains("(+3мс)", node.LatencyMsText);

        node.ApplyAutoCushionRelaxed(256, 256, 0, "Возврат к минимуму");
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
        graph.AddNode(new OutputDeviceNode("out-1", "Headphones", "d2", "Headphones", fmt, new AudioStreamConfig(512, false, 96000, 32, 2))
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