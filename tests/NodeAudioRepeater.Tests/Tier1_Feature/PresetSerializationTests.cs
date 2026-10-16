using System;
using System.IO;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization;
using NodeAudioRepeater.Core.Serialization.Dtos;
using NodeAudioRepeater.Core.Serialization.Json;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class PresetSerializationTests
{
    private static GraphPresetDto CreateSamplePreset()
    {
        return new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "preset-1",
            Name = "Studio Broadcast",
            EngineSettings = new EngineSettingsDto
            {
                MasterVolume = 1.0f,
                DefaultLatency = 128,
                IsEngineRunning = true,
                MasterSampleRate = 48000
            },
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "node-mic",
                    Name = "Microphone",
                    Type = NodeTypeDto.InputDevice,
                    Position = new NodePositionDto(100.5, 200.5),
                    Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 32, Channels = 1 },
                    Ports = [new PortDto { Id = "out-0", Name = "Out", Direction = PortDirectionDto.Output, Channels = 1 }]
                },
                new NodePresetDto
                {
                    Id = "node-mix",
                    Name = "Mixer Bus",
                    Type = NodeTypeDto.Mixer,
                    Position = new NodePositionDto(300.0, 200.0),
                    Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 32, Channels = 2 },
                    Ports =
                    [
                        new PortDto { Id = "in-0", Name = "In", Direction = PortDirectionDto.Input, Channels = 2 },
                        new PortDto { Id = "out-0", Name = "Out", Direction = PortDirectionDto.Output, Channels = 2 }
                    ]
                },
                new NodePresetDto
                {
                    Id = "node-spk",
                    Name = "Speakers",
                    Type = NodeTypeDto.OutputDevice,
                    Position = new NodePositionDto(500.0, 200.0),
                    Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 32, Channels = 2 },
                    Ports = [new PortDto { Id = "in-0", Name = "In", Direction = PortDirectionDto.Input, Channels = 2 }]
                }
            ],
            Links =
            [
                new LinkPresetDto
                {
                    Id = "link-1",
                    SourceNodeId = "node-mic",
                    SourcePortId = "out-0",
                    TargetNodeId = "node-mix",
                    TargetPortId = "in-0",
                    Volume = 0.8f
                },
                new LinkPresetDto
                {
                    Id = "link-2",
                    SourceNodeId = "node-mix",
                    SourcePortId = "out-0",
                    TargetNodeId = "node-spk",
                    TargetPortId = "in-0",
                    Volume = 1.0f
                }
            ]
        };
    }

    [Fact]
    public void PresetSerializer_Roundtrip_SimpleGraph_Succeeds()
    {
        var original = CreateSamplePreset();

        string json = PresetSerializer.Serialize(original);
        Assert.NotNull(json);

        var restored = PresetSerializer.Deserialize(json);

        Assert.Equal(original.SchemaVersion, restored.SchemaVersion);
        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(original.Name, restored.Name);
        Assert.Equal(original.Nodes.Count, restored.Nodes.Count);
        Assert.Equal(original.Links.Count, restored.Links.Count);

        Assert.Equal(100.5, restored.Nodes[0].Position.X);
        Assert.Equal(200.5, restored.Nodes[0].Position.Y);
        Assert.Equal(0.8f, restored.Links[0].Volume);
    }

    [Fact]
    public void PresetSerializer_SourceGenerator_ProducesExpectedJson()
    {
        var preset = CreateSamplePreset();
        string json = PresetSerializer.Serialize(preset);

        // Verify camelCase property names
        Assert.Contains("\"schemaVersion\": 1", json);
        Assert.Contains("\"masterVolume\": 1", json);
        Assert.Contains("\"InputDevice\"", json);
        Assert.Contains("\"Mixer\"", json);
    }

    [Fact]
    public void PresetSerializer_StreamOverloads_Succeeds()
    {
        var original = CreateSamplePreset();

        using var ms = new MemoryStream();
        PresetSerializer.Serialize(ms, original);

        ms.Position = 0;
        var restored = PresetSerializer.Deserialize(ms);

        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(original.Nodes.Count, restored.Nodes.Count);
    }

    [Fact]
    public void PresetSerializer_FormatAndQualityMode_SerializesEnumStrings()
    {
        var node = new NodePresetDto
        {
            Id = "node-1",
            QualityMode = QualityModeDto.AutoWorstSource,
            Format = new AudioFormatDto { Encoding = AudioEncodingDto.Pcm }
        };
        var preset = new GraphPresetDto { Nodes = [node] };

        string json = PresetSerializer.Serialize(preset);

        Assert.Contains("\"AutoWorstSource\"", json);
        Assert.Contains("\"Pcm\"", json);
    }

    [Fact]
    public void PresetMappingExtensions_Roundtrip_GraphModel_ToPreset_ToGraphModel()
    {
        var graph = new AudioRoutingGraphModel();
        var inNode = new InputDeviceNode("in-1", "Mic", "dev-mic", "Mic", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));
        var mixNode = new AudioMixerNode("mix-1", "Bus", 2, AudioFormat.StandardStereo48k);
        var outNode = new OutputDeviceNode("out-1", "Speakers", "dev-spk", "Speakers", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

        graph.AddNode(inNode);
        graph.AddNode(mixNode);
        graph.AddNode(outNode);

        graph.Connect("in-1", "mix-1", new RouteParameters(Volume: 0.75f));
        graph.Connect("mix-1", "out-1", new RouteParameters(Volume: 1.25f));

        // Graph -> DTO
        var presetDto = graph.ToPresetDto("Test Preset");
        Assert.Equal(3, presetDto.Nodes.Count);
        Assert.Equal(2, presetDto.Links.Count);

        // DTO -> JSON -> DTO
        string json = PresetSerializer.Serialize(presetDto);
        var deserializedDto = PresetSerializer.Deserialize(json);

        // DTO -> Graph
        var restoredGraph = deserializedDto.ToGraphModel();
        Assert.Equal(3, restoredGraph.Nodes.Count);
        Assert.Equal(2, restoredGraph.Links.Count);

        var restoredIn = restoredGraph.GetNode("in-1");
        Assert.NotNull(restoredIn);
        Assert.Equal("Mic", restoredIn.Name);
    }
}
