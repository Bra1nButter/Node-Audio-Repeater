using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.Engine;

public sealed class DynamicStreamReconfigurationTests
{
    [Fact]
    public void SynchronizeStreamClients_RecreatesClient_WhenDeviceIdChangesOnActiveNode()
    {
        var createdClients = new List<MockAudioStreamClient>();
        using var engine = new AudioGraphEngine((dev, cfg) =>
        {
            var client = new MockAudioStreamClient(dev, cfg);
            createdClients.Add(client);
            return client;
        });

        var format = AudioFormat.Canonical(48000, 2);
        var config = AudioStreamConfig.Standard(48000, 2, 128);

        var graph1 = new AudioRoutingGraphModel();
        var inNode1 = new InputDeviceNode("in-1", "Mic 1", "dev-cap-1", "Mic 1", format, config);
        var outNode1 = new OutputDeviceNode("out-1", "Spk 1", "dev-ren-1", "Spk 1", format, config);
        graph1.AddNode(inNode1);
        graph1.AddNode(outNode1);
        graph1.Connect("in-1", "out-1");

        engine.SetGraph(graph1, 128);
        engine.Start();

        Assert.Equal(2, createdClients.Count);
        var initialCapClient = engine.GetStreamClient("in-1")!;
        var initialRenClient = engine.GetStreamClient("out-1")!;
        Assert.True(initialCapClient.IsRunning);
        Assert.True(initialRenClient.IsRunning);

        // Reconfigure input node to use a different hardware DeviceId while keeping output node unchanged
        var graph2 = new AudioRoutingGraphModel();
        var inNode2 = new InputDeviceNode("in-1", "Mic 2", "dev-cap-2", "Mic 2", format, config);
        var outNode2 = new OutputDeviceNode("out-1", "Spk 1", "dev-ren-1", "Spk 1", format, config);
        graph2.AddNode(inNode2);
        graph2.AddNode(outNode2);
        graph2.Connect("in-1", "out-1");

        engine.SetGraph(graph2, 128);

        // Old capture client must be stopped and replaced; render client must remain untouched
        Assert.False(initialCapClient.IsRunning);
        Assert.True(initialRenClient.IsRunning);

        var updatedCapClient = engine.GetStreamClient("in-1")!;
        var updatedRenClient = engine.GetStreamClient("out-1")!;

        Assert.NotSame(initialCapClient, updatedCapClient);
        Assert.Equal("dev-cap-2", updatedCapClient.Device.Id);
        Assert.True(updatedCapClient.IsRunning);

        Assert.Same(initialRenClient, updatedRenClient);
    }

    [Fact]
    public void SynchronizeStreamClients_RecreatesClient_WhenFormatOrBufferSizeChanges()
    {
        var createdClients = new List<MockAudioStreamClient>();
        using var engine = new AudioGraphEngine((dev, cfg) =>
        {
            var client = new MockAudioStreamClient(dev, cfg);
            createdClients.Add(client);
            return client;
        });

        var fmt48k = AudioFormat.Canonical(48000, 2);
        var cfg48k = AudioStreamConfig.Standard(48000, 2, 128);

        var graph = new AudioRoutingGraphModel();
        var inNode = new InputDeviceNode("in-1", "Mic", "dev-cap-1", "Mic", fmt48k, cfg48k);
        var outNode = new OutputDeviceNode("out-1", "Spk", "dev-ren-1", "Spk", fmt48k, cfg48k);
        graph.AddNode(inNode);
        graph.AddNode(outNode);
        graph.Connect("in-1", "out-1");

        engine.SetGraph(graph, 128);
        engine.Start();

        var firstOutClient = engine.GetStreamClient("out-1")!;

        // Mutate output node format to 96kHz in-place and re-apply
        var fmt96k = AudioFormat.Canonical(96000, 2);
        var cfg96k = AudioStreamConfig.Standard(96000, 2, 256);
        outNode.DeviceFormat = fmt96k;
        outNode.StreamConfig = cfg96k;

        engine.SetGraph(graph, 256);

        var secondOutClient = engine.GetStreamClient("out-1")!;
        Assert.NotSame(firstOutClient, secondOutClient);
        Assert.False(firstOutClient.IsRunning);
        Assert.Equal(96000, secondOutClient.Device.Format.SampleRate);
        Assert.Equal(256, secondOutClient.Config.BufferFrameSize);
        Assert.True(secondOutClient.IsRunning);
    }

    [Fact]
    public void AudioGraphEngine_TracksRealTimeNodePeakLevels_DuringStreaming()
    {
        var clients = new Dictionary<string, MockAudioStreamClient>();
        using var engine = new AudioGraphEngine((dev, cfg) =>
        {
            var c = new MockAudioStreamClient(dev, cfg);
            clients[dev.Id] = c;
            return c;
        });

        var fmt = AudioFormat.Canonical(48000, 2);
        var cfg = AudioStreamConfig.Standard(48000, 2, 128);

        var graph = new AudioRoutingGraphModel();
        graph.AddNode(new InputDeviceNode("in-1", "Mic", "cap-1", "Mic", fmt, cfg));
        graph.AddNode(new AudioMixerNode("mix-1", "Mixer", 2, fmt));
        graph.AddNode(new OutputDeviceNode("out-1", "Spk", "ren-1", "Spk", fmt, cfg));
        graph.Connect("in-1", "mix-1");
        graph.Connect("mix-1", "out-1");

        engine.SetGraph(graph, 128);
        engine.Start();

        for (int i = 0; i < 4; i++)
        {
            clients["cap-1"].SimulateBufferCycle(440f);
            clients["ren-1"].SimulateBufferCycle(440f);
        }

        Assert.True(engine.GetNodePeakLevel("in-1") > 0.1f);
        Assert.True(engine.GetNodePeakLevel("mix-1") > 0.1f);
        Assert.True(engine.GetNodePeakLevel("out-1") > 0.1f);
    }
}