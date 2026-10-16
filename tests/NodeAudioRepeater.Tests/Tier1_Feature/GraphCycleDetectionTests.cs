using System;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class GraphCycleDetectionTests
{
    private static InputDeviceNode CreateInput(string id) =>
        new(id, id, Guid.NewGuid().ToString(), id, AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

    private static OutputDeviceNode CreateOutput(string id) =>
        new(id, id, Guid.NewGuid().ToString(), id, AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

    private static AudioMixerNode CreateMixer(string id) =>
        new(id, id, 2, AudioFormat.StandardStereo48k);

    [Fact]
    public void Connect_SelfLoop_ThrowsCycleDetectedException()
    {
        var graph = new AudioRoutingGraphModel();
        var mixer = CreateMixer("mix-1");
        graph.AddNode(mixer);

        var ex = Assert.Throws<CycleDetectedException>(() =>
            graph.Connect("mix-1", "out-0", "mix-1", "in-0"));

        Assert.Contains("Self-connections are not permitted", ex.Message);
    }

    [Fact]
    public void Connect_DirectCycle_ThrowsCycleDetectedException()
    {
        var graph = new AudioRoutingGraphModel();
        var mix1 = CreateMixer("mix-1");
        var mix2 = CreateMixer("mix-2");

        graph.AddNode(mix1);
        graph.AddNode(mix2);

        graph.Connect("mix-1", "mix-2");

        // Attempting to connect mix-2 -> mix-1 creates a 2-node cycle
        var ex = Assert.Throws<CycleDetectedException>(() =>
            graph.Connect("mix-2", "mix-1"));

        Assert.Contains("cycle", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(graph.Links); // Verify the cyclic link was NOT added
    }

    [Fact]
    public void Connect_IndirectCycle_ThrowsCycleDetectedException()
    {
        var graph = new AudioRoutingGraphModel();
        var mix1 = CreateMixer("mix-1");
        var mix2 = CreateMixer("mix-2");
        var mix3 = CreateMixer("mix-3");

        graph.AddNode(mix1);
        graph.AddNode(mix2);
        graph.AddNode(mix3);

        graph.Connect("mix-1", "mix-2");
        graph.Connect("mix-2", "mix-3");

        // Attempting to connect mix-3 -> mix-1 completes a 3-node cycle
        var ex = Assert.Throws<CycleDetectedException>(() =>
            graph.Connect("mix-3", "mix-1"));

        Assert.Contains("cycle", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, graph.Links.Count);
    }

    [Fact]
    public void Topology_LinearPipeline_ProducesCorrectOrder()
    {
        var graph = new AudioRoutingGraphModel();
        var mic = CreateInput("mic");
        var mixer = CreateMixer("mixer");
        var speakers = CreateOutput("speakers");

        graph.AddNode(mic);
        graph.AddNode(mixer);
        graph.AddNode(speakers);

        graph.Connect("mic", "mixer");
        graph.Connect("mixer", "speakers");

        var topoResult = graph.GetTopologicalOrder();

        Assert.True(topoResult.Success);
        var order = topoResult.OrderedNodes.Select(n => n.Id).ToList();

        int micIdx = order.IndexOf("mic");
        int mixerIdx = order.IndexOf("mixer");
        int spkIdx = order.IndexOf("speakers");

        Assert.True(micIdx < mixerIdx);
        Assert.True(mixerIdx < spkIdx);
    }

    [Fact]
    public void Topology_MultiInputMixing_SummingNodeScheduledLast()
    {
        // M:1 mixing (Mic1 + Mic2 -> Mixer)
        var graph = new AudioRoutingGraphModel();
        var mic1 = CreateInput("mic-1");
        var mic2 = CreateInput("mic-2");
        var mixer = CreateMixer("mixer");

        graph.AddNode(mic1);
        graph.AddNode(mic2);
        graph.AddNode(mixer);

        graph.Connect("mic-1", "mixer");
        graph.Connect("mic-2", "mixer");

        var topoResult = graph.GetTopologicalOrder();

        Assert.True(topoResult.Success);
        var order = topoResult.OrderedNodes.Select(n => n.Id).ToList();

        int mic1Idx = order.IndexOf("mic-1");
        int mic2Idx = order.IndexOf("mic-2");
        int mixerIdx = order.IndexOf("mixer");

        Assert.True(mic1Idx < mixerIdx);
        Assert.True(mic2Idx < mixerIdx);
    }

    [Fact]
    public void Topology_MultiOutputFanOut_SourceNodeScheduledFirst()
    {
        // 1:N splitting (Source -> [Sink1, Sink2, Sink3])
        var graph = new AudioRoutingGraphModel();
        var src = CreateInput("src");
        var sink1 = CreateOutput("sink-1");
        var sink2 = CreateOutput("sink-2");
        var sink3 = CreateOutput("sink-3");

        graph.AddNode(src);
        graph.AddNode(sink1);
        graph.AddNode(sink2);
        graph.AddNode(sink3);

        graph.Connect("src", "sink-1");
        graph.Connect("src", "sink-2");
        graph.Connect("src", "sink-3");

        var topoResult = graph.GetTopologicalOrder();

        Assert.True(topoResult.Success);
        var order = topoResult.OrderedNodes.Select(n => n.Id).ToList();

        int srcIdx = order.IndexOf("src");
        Assert.True(srcIdx < order.IndexOf("sink-1"));
        Assert.True(srcIdx < order.IndexOf("sink-2"));
        Assert.True(srcIdx < order.IndexOf("sink-3"));
    }
}
