using System;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class GraphModelTests
{
    private static InputDeviceNode CreateInput(string id, string name = "Mic") =>
        new(id, name, Guid.NewGuid().ToString(), name, AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

    private static OutputDeviceNode CreateOutput(string id, string name = "Speakers") =>
        new(id, name, Guid.NewGuid().ToString(), name, AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

    private static AudioMixerNode CreateMixer(string id, string name = "MainBus") =>
        new(id, name, 2, AudioFormat.StandardStereo48k);

    [Fact]
    public void AddNode_ValidNodes_AddedSuccessfully()
    {
        var graph = new AudioRoutingGraphModel();
        var node1 = CreateInput("in-1");
        var node2 = CreateOutput("out-1");

        graph.AddNode(node1);
        graph.AddNode(node2);

        Assert.Equal(2, graph.Nodes.Count);
        Assert.Same(node1, graph.GetNode("in-1"));
        Assert.Same(node2, graph.GetNode("out-1"));
    }

    [Fact]
    public void AddNode_DuplicateId_ThrowsInvalidOperationException()
    {
        var graph = new AudioRoutingGraphModel();
        graph.AddNode(CreateInput("node-1"));

        var ex = Assert.Throws<InvalidOperationException>(() => graph.AddNode(CreateOutput("node-1")));
        Assert.Contains("already exists", ex.Message);
    }

    [Fact]
    public void RemoveNode_CascadesConnectedLinks()
    {
        var graph = new AudioRoutingGraphModel();
        var in1 = CreateInput("in-1");
        var mixer = CreateMixer("mix-1");
        var out1 = CreateOutput("out-1");

        graph.AddNode(in1);
        graph.AddNode(mixer);
        graph.AddNode(out1);

        graph.Connect("in-1", "mix-1");
        graph.Connect("mix-1", "out-1");

        Assert.Equal(2, graph.Links.Count);

        // Remove intermediate mixer -> should remove both incoming and outgoing links
        bool removed = graph.RemoveNode("mix-1");

        Assert.True(removed);
        Assert.Equal(2, graph.Nodes.Count);
        Assert.Empty(graph.Links);
    }

    [Fact]
    public void Connect_DefaultPins_EstablishesLink()
    {
        var graph = new AudioRoutingGraphModel();
        graph.AddNode(CreateInput("in-1"));
        graph.AddNode(CreateOutput("out-1"));

        var link = graph.Connect("in-1", "out-1");

        Assert.NotNull(link);
        Assert.Equal("in-1", link.SourceNodeId);
        Assert.Equal("out-1", link.TargetNodeId);
        Assert.Single(graph.Links);
        Assert.Single(graph.GetIncomingLinks("out-1"));
        Assert.Single(graph.GetOutgoingLinks("in-1"));
    }

    [Fact]
    public void Connect_CustomPins_EstablishesLink()
    {
        var graph = new AudioRoutingGraphModel();
        var inNode = CreateInput("in-1");
        var mixer = CreateMixer("mix-1");

        graph.AddNode(inNode);
        graph.AddNode(mixer);

        var link = graph.Connect("in-1", "out-0", "mix-1", "in-0");

        Assert.NotNull(link);
        Assert.Equal("out-0", link.SourcePortId);
        Assert.Equal("in-0", link.TargetPortId);
    }

    [Fact]
    public void Disconnect_RemovesLink_FiresEvent()
    {
        var graph = new AudioRoutingGraphModel();
        graph.AddNode(CreateInput("in-1"));
        graph.AddNode(CreateOutput("out-1"));

        var link = graph.Connect("in-1", "out-1");
        bool eventFired = false;
        graph.LinkRemoved += (_, args) =>
        {
            if (args.Link.Id == link.Id) eventFired = true;
        };

        bool disconnected = graph.Disconnect(link.Id);

        Assert.True(disconnected);
        Assert.True(eventFired);
        Assert.Empty(graph.Links);
    }

    [Fact]
    public void SetVolume_NodeAndLink_ValidRange_UpdatesSuccessfully()
    {
        var graph = new AudioRoutingGraphModel();
        var node = CreateInput("in-1");
        var sink = CreateOutput("out-1");
        graph.AddNode(node);
        graph.AddNode(sink);
        var link = graph.Connect("in-1", "out-1");

        graph.SetVolume("in-1", 1.5f);
        graph.SetVolume(link.Id, 0.5f);

        Assert.Equal(1.5f, node.Volume);
        Assert.Equal(0.5f, link.Volume);
    }

    [Theory]
    [InlineData(-0.1f)]
    [InlineData(2.1f)]
    public void SetVolume_OutOfRange_ThrowsArgumentOutOfRangeException(float invalidGain)
    {
        var graph = new AudioRoutingGraphModel();
        var node = CreateInput("in-1");
        graph.AddNode(node);

        Assert.Throws<ArgumentOutOfRangeException>(() => graph.SetVolume("in-1", invalidGain));
    }

    [Fact]
    public void SetMute_NodeAndLink_UpdatesSuccessfully()
    {
        var graph = new AudioRoutingGraphModel();
        var node = CreateInput("in-1");
        var sink = CreateOutput("out-1");
        graph.AddNode(node);
        graph.AddNode(sink);
        var link = graph.Connect("in-1", "out-1");

        graph.SetMute("in-1", true);
        graph.SetMute(link.Id, true);

        Assert.True(node.IsMuted);
        Assert.True(link.IsMuted);
    }

    [Fact]
    public void CanConnect_ValidAndInvalidRoutes()
    {
        var graph = new AudioRoutingGraphModel();
        graph.AddNode(CreateInput("in-1"));
        graph.AddNode(CreateMixer("mix-1"));

        Assert.True(graph.CanConnect("in-1", "mix-1", out string? reason1));
        Assert.Null(reason1);

        Assert.False(graph.CanConnect("in-1", "in-1", out string? reason2));
        Assert.Contains("itself", reason2);

        Assert.False(graph.CanConnect("in-1", "non-existent", out string? reason3));
        Assert.Contains("does not exist", reason3);
    }

    [Fact]
    public void Validate_OrphanNodes_GeneratesWarnings()
    {
        var graph = new AudioRoutingGraphModel();
        graph.AddNode(CreateInput("in-1")); // unconnected input
        graph.AddNode(CreateOutput("out-1")); // unconnected output

        var result = graph.Validate();

        Assert.True(result.IsValid); // warnings do not invalidate the graph
        Assert.Equal(2, result.Warnings.Count);
    }
}
