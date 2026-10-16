using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public sealed class StringDslServiceTests
{
    private readonly StringDslService _dslService = new();

    [Fact]
    public void ParseDslToGraph_WhenEmptyOrWhitespace_ReturnsError()
    {
        var resultEmpty = _dslService.ParseDslToGraph("");
        Assert.False(resultEmpty.Success);
        Assert.NotEmpty(resultEmpty.Errors);

        var resultWhitespace = _dslService.ParseDslToGraph("   \t\r\n  ");
        Assert.False(resultWhitespace.Success);
        Assert.NotEmpty(resultWhitespace.Errors);
    }

    [Fact]
    public void ParseDslToGraph_ValidScript_ConstructsGraphCorrectly()
    {
        string dsl = """
            # Comments should be ignored
            NODE: in1 | Name="Microphone" | Type=Input | DeviceId="mic-dev-123" | Rate=48000 | Bits=32 | Ch=2 | Buffer=64 | Vol=80% | Pos=(150, 200)
            NODE: rep1 | Name="Repeater" | Type=Mixer | Rate=48000 | Bits=32 | Ch=2 | Quality=AutoBest | Limiter=On | Vol=100% | Pos=(400, 200)
            NODE: out1 | Name="Headphones" | Type=Output | DeviceId="out-dev-456" | Rate=48000 | Bits=32 | Ch=2 | Buffer=64 | Vol=90% | Pos=(700, 200)

            ROUTE: in1 -> rep1 | Vol=100%
            ROUTE: rep1 -> out1 | Vol=85% | Mute=False
            """;

        var result = _dslService.ParseDslToGraph(dsl);

        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.NotNull(result.Graph);

        var graph = result.Graph;
        Assert.Equal(3, graph.Nodes.Count);
        Assert.Equal(2, graph.Links.Count);

        var inNode = graph.GetNode("in1") as InputDeviceNode;
        Assert.NotNull(inNode);
        Assert.Equal("Microphone", inNode.Name);
        Assert.Equal("mic-dev-123", inNode.DeviceId);
        Assert.Equal(48000, inNode.DeviceFormat.SampleRate);
        Assert.Equal(32, inNode.DeviceFormat.BitDepth);
        Assert.Equal(2, inNode.DeviceFormat.Channels);
        Assert.Equal(64, inNode.StreamConfig.BufferFrameSize);
        Assert.Equal(0.80f, inNode.Volume, 2);

        var mixerNode = graph.GetNode("rep1") as AudioMixerNode;
        Assert.NotNull(mixerNode);
        Assert.Equal(QualityMode.AutoBestSource, mixerNode.QualityMode);
        Assert.True(mixerNode.EnableSafetyLimiter);

        var outNode = graph.GetNode("out1") as OutputDeviceNode;
        Assert.NotNull(outNode);
        Assert.Equal("Headphones", outNode.Name);
        Assert.Equal("out-dev-456", outNode.DeviceId);
        Assert.Equal(0.90f, outNode.Volume, 2);

        // Check positions
        Assert.True(result.NodePositions.TryGetValue("in1", out var posIn));
        Assert.Equal(150, posIn.X);
        Assert.Equal(200, posIn.Y);

        Assert.True(result.NodePositions.TryGetValue("rep1", out var posRep));
        Assert.Equal(400, posRep.X);
        Assert.Equal(200, posRep.Y);

        // Check routes
        var link1 = graph.Links.FirstOrDefault(l => l.SourceNodeId == "in1" && l.TargetNodeId == "rep1");
        Assert.NotNull(link1);
        Assert.Equal(1.0f, link1.Volume, 2);

        var link2 = graph.Links.FirstOrDefault(l => l.SourceNodeId == "rep1" && l.TargetNodeId == "out1");
        Assert.NotNull(link2);
        Assert.Equal(0.85f, link2.Volume, 2);
        Assert.False(link2.IsMuted);
    }

    [Fact]
    public void ParseDslToGraph_QualityModes_ParsesRussianAndEnglishVariants()
    {
        string dsl = """
            NODE: m1 | Type=Mixer | Quality=AutoWorst
            NODE: m2 | Type=Mixer | Quality="auto (худший источник)"
            NODE: m3 | Type=Mixer | Quality=AutoBest
            NODE: m4 | Type=Mixer | Quality="auto (лучший источник)"
            NODE: m5 | Type=Mixer | Quality=Manual
            """;

        var result = _dslService.ParseDslToGraph(dsl);
        Assert.True(result.Success, string.Join("; ", result.Errors));

        var g = result.Graph!;
        Assert.Equal(QualityMode.AutoWorstSource, ((AudioMixerNode)g.GetNode("m1")!).QualityMode);
        Assert.Equal(QualityMode.AutoWorstSource, ((AudioMixerNode)g.GetNode("m2")!).QualityMode);
        Assert.Equal(QualityMode.AutoBestSource, ((AudioMixerNode)g.GetNode("m3")!).QualityMode);
        Assert.Equal(QualityMode.AutoBestSource, ((AudioMixerNode)g.GetNode("m4")!).QualityMode);
        Assert.Equal(QualityMode.Manual, ((AudioMixerNode)g.GetNode("m5")!).QualityMode);
    }

    [Fact]
    public void ParseDslToGraph_WithSyntaxErrors_ReportsInformativeErrors()
    {
        string dsl = """
            NODE:
            UNKNOWN_DIRECTIVE: something
            ROUTE: nonExistentSource -> nonExistentTarget
            """;

        var result = _dslService.ParseDslToGraph(dsl);
        Assert.False(result.Success);
        Assert.True(result.Errors.Count >= 2);
        Assert.Contains(result.Errors, e => e.Contains("Unrecognized command format", StringComparison.OrdinalIgnoreCase) || e.Contains("empty", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FormatGraphToDsl_AndRoundtripParse_PreservesGraphTopology()
    {
        var graph = new AudioRoutingGraphModel();
        var inFormat = AudioFormat.StandardStereo48k;
        var inCfg = new AudioStreamConfig(128, false, 48000, 32, 2);
        var inNode = new InputDeviceNode("in_mic", "Microphone", "mic-id", "Microphone", inFormat, inCfg)
        {
            Volume = 0.75f
        };

        var mixerNode = new AudioMixerNode("repeater_1", "Main Repeater", 2, inFormat)
        {
            QualityMode = QualityMode.AutoBestSource,
            EnableSafetyLimiter = true,
            Volume = 1.0f
        };

        var outCfg = new AudioStreamConfig(128, false, 48000, 32, 2);
        var outNode = new OutputDeviceNode("out_spk", "Speakers", "spk-id", "Speakers", inFormat, outCfg)
        {
            Volume = 0.95f
        };

        graph.AddNode(inNode);
        graph.AddNode(mixerNode);
        graph.AddNode(outNode);

        graph.Connect("in_mic", "repeater_1", new RouteParameters(0.85f, false));
        graph.Connect("repeater_1", "out_spk", new RouteParameters(1.0f, false));

        var positions = new Dictionary<string, (double X, double Y)>
        {
            ["in_mic"] = (50, 100),
            ["repeater_1"] = (350, 100),
            ["out_spk"] = (650, 100)
        };

        // Format to DSL string
        string formattedDsl = _dslService.FormatGraphToDsl(graph, positions);
        Assert.Contains("NODE: in_mic", formattedDsl);
        Assert.Contains("NODE: repeater_1", formattedDsl);
        Assert.Contains("NODE: out_spk", formattedDsl);
        Assert.Contains("ROUTE: in_mic -> repeater_1", formattedDsl);
        Assert.Contains("ROUTE: repeater_1 -> out_spk", formattedDsl);

        // Parse back
        var parseResult = _dslService.ParseDslToGraph(formattedDsl);
        Assert.True(parseResult.Success, string.Join("; ", parseResult.Errors));

        var parsedGraph = parseResult.Graph!;
        Assert.Equal(3, parsedGraph.Nodes.Count);
        Assert.Equal(2, parsedGraph.Links.Count);

        var roundIn = parsedGraph.GetNode("in_mic") as InputDeviceNode;
        Assert.NotNull(roundIn);
        Assert.Equal(0.75f, roundIn.Volume, 2);

        var roundMixer = parsedGraph.GetNode("repeater_1") as AudioMixerNode;
        Assert.NotNull(roundMixer);
        Assert.Equal(QualityMode.AutoBestSource, roundMixer.QualityMode);
        Assert.True(roundMixer.EnableSafetyLimiter);

        Assert.True(parseResult.NodePositions.TryGetValue("in_mic", out var posMic));
        Assert.Equal(50, posMic.X);
        Assert.Equal(100, posMic.Y);
    }
}
