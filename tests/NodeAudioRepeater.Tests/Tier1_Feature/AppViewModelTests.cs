using System;
using System.Linq;
using NodeAudioRepeater.App.ViewModels;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public sealed class AppViewModelTests
{
    [Fact]
    public void NodeViewModel_InitializesPinsBasedOnNodeType()
    {
        var inputVm = new NodeViewModel("in1", "Input Mic", AudioNodeType.InputDevice, 50, 50);
        Assert.Empty(inputVm.InputPins);
        Assert.NotEmpty(inputVm.OutputPins);

        var outputVm = new NodeViewModel("out1", "Speaker Out", AudioNodeType.OutputDevice, 200, 50);
        Assert.NotEmpty(outputVm.InputPins);
        Assert.Empty(outputVm.OutputPins);

        var mixerVm = new NodeViewModel("mix1", "Repeater Node", AudioNodeType.Mixer, 100, 50);
        Assert.NotEmpty(mixerVm.InputPins);
        Assert.NotEmpty(mixerVm.OutputPins);
    }

    [Fact]
    public void NodeViewModel_VolumeAndMute_ClampProperly()
    {
        var node = new NodeViewModel("n1", "Test", AudioNodeType.Mixer, 0, 0);

        node.Volume = 1.5f;
        Assert.Equal(1.5f, node.Volume);

        node.Volume = 3.0f; // Exceeds 2.0 max
        Assert.Equal(2.0f, node.Volume);

        node.Volume = -0.5f; // Below 0.0 min
        Assert.Equal(0.0f, node.Volume);

        node.IsMuted = true;
        Assert.True(node.IsMuted);
    }

    [Fact]
    public void ConnectionViewModel_CalculatesBezierGeometryCorrectly()
    {
        var nodeA = new NodeViewModel("a", "Node A", AudioNodeType.InputDevice, 100, 100);
        var nodeB = new NodeViewModel("b", "Node B", AudioNodeType.OutputDevice, 400, 200);

        var pinA = nodeA.OutputPins[0];
        var pinB = nodeB.InputPins[0];

        var conn = new ConnectionViewModel("a->b", pinA, pinB)
        {
            Volume = 1.0f,
            IsMuted = false
        };

        Assert.Equal("a->b", conn.Id);
        Assert.Equal(1.0f, conn.Volume);
        Assert.False(conn.IsMuted);

        // Geometry should be valid BezierPathGeometry
        Assert.NotNull(conn.BezierPathGeometry);
        Assert.False(conn.BezierPathGeometry.IsEmpty());
    }

    [Fact]
    public void MainViewModel_InitializesWithDefaultTemplate()
    {
        // When running in unit test thread without an active UI Dispatcher frame,
        // Dispatcher.CurrentDispatcher allows DispatcherTimer and ViewModel initialization.
        var vm = new MainViewModel();

        Assert.NotEmpty(vm.Nodes);
        Assert.NotEmpty(vm.Connections);
        Assert.Equal(64, vm.MasterBufferFrameSize);
        Assert.True(vm.MeasuredLatencyMs > 0 && vm.MeasuredLatencyMs < 2.0); // ~1.33 ms
        Assert.True(vm.IsNodeGraphView);
        Assert.False(vm.IsStringTableView);
    }

    [Fact]
    public void MainViewModel_MasterBufferChange_UpdatesLatencyDisplay()
    {
        var vm = new MainViewModel();

        vm.MasterBufferFrameSize = 64;
        Assert.Equal(1.33, vm.MeasuredLatencyMs, 2);

        vm.MasterBufferFrameSize = 128;
        Assert.Equal(2.67, vm.MeasuredLatencyMs, 2);

        vm.MasterBufferFrameSize = 256;
        Assert.Equal(5.33, vm.MeasuredLatencyMs, 2);
    }

    [Fact]
    public void MainViewModel_ViewSwitch_SyncsToDslAndTable()
    {
        var vm = new MainViewModel();

        // Switch to String/Table view
        vm.CurrentViewMode = AppViewMode.StringTable;

        Assert.True(vm.IsStringTableView);
        Assert.False(vm.IsNodeGraphView);
        Assert.NotEmpty(vm.DslText);
        Assert.NotEmpty(vm.RouteRows);

        // Check that DSL text mentions the nodes
        Assert.Contains("NODE:", vm.DslText);
        Assert.Contains("ROUTE:", vm.DslText);
    }

    [Fact]
    public void MainViewModel_ApplyDslText_UpdatesVisualNodesAndConnections()
    {
        var vm = new MainViewModel();

        string customDsl = """
            NODE: mic_src | Name="Studio Mic" | Type=Input | DeviceId="mic-1" | Rate=48000 | Bits=32 | Ch=2 | Buffer=64 | Vol=100% | Pos=(100, 100)
            NODE: main_rep | Name="DSP Core" | Type=Mixer | Rate=48000 | Bits=32 | Ch=2 | Quality=AutoBest | Limiter=On | Vol=100% | Pos=(350, 100)
            NODE: phones_out | Name="Monitor" | Type=Output | DeviceId="out-1" | Rate=48000 | Bits=32 | Ch=2 | Buffer=64 | Vol=80% | Pos=(600, 100)

            ROUTE: mic_src -> main_rep | Vol=100%
            ROUTE: main_rep -> phones_out | Vol=90%
            """;

        vm.DslText = customDsl;
        vm.ApplyDslCommand.Execute(null);

        Assert.False(vm.HasDslError);
        Assert.Equal(3, vm.Nodes.Count);
        Assert.Equal(2, vm.Connections.Count);

        var micNode = vm.Nodes.FirstOrDefault(n => n.Id == "mic_src");
        Assert.NotNull(micNode);
        Assert.Equal("Studio Mic", micNode.Name);

        var repNode = vm.Nodes.FirstOrDefault(n => n.Id == "main_rep");
        Assert.NotNull(repNode);
        Assert.Equal(QualityMode.AutoBestSource, repNode.QualityMode);

        var monitorNode = vm.Nodes.FirstOrDefault(n => n.Id == "phones_out");
        Assert.NotNull(monitorNode);
        Assert.Equal(0.80f, monitorNode.Volume, 2);
    }

    [Fact]
    public void MainViewModel_InteractivePinConnecting_CreatesConnectionAndValidatesRules()
    {
        var vm = new MainViewModel();
        vm.ClearGraphCommand.Execute(null);

        Assert.Empty(vm.Nodes);
        Assert.Empty(vm.Connections);

        vm.AddInputNodeCommand.Execute(null);
        vm.AddOutputNodeCommand.Execute(null);

        Assert.Equal(2, vm.Nodes.Count);
        var inputNode = vm.Nodes[0];
        var outputNode = vm.Nodes[1];

        var outPin = inputNode.OutputPins[0];
        var inPin = outputNode.InputPins[0];

        // 1. Connection between two output pins should fail
        var secondOutputNode = new NodeViewModel("out-2", "Out 2", AudioNodeType.OutputDevice, 720, 200);
        bool invalidSameDirection = vm.ConnectPins(outPin, outPin);
        Assert.False(invalidSameDirection);
        Assert.Empty(vm.Connections);

        // 2. Connection from Output pin to Input pin succeeds
        bool success = vm.ConnectPins(outPin, inPin);
        Assert.True(success);
        Assert.Single(vm.Connections);

        // 3. Duplicate connection should return false and not create duplicates
        bool duplicate = vm.ConnectPins(outPin, inPin);
        Assert.False(duplicate);
        Assert.Single(vm.Connections);
    }
}
