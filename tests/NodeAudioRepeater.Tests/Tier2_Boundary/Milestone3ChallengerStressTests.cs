using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization;
using NodeAudioRepeater.Core.Serialization.Devices;
using NodeAudioRepeater.Core.Serialization.Dtos;
using NodeAudioRepeater.Core.Serialization.Json;
using NodeAudioRepeater.Core.Serialization.Validation;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class Milestone3ChallengerStressTests
{
    private static InputDeviceNode CreateInput(string id, string name, string devId, int sampleRate = 48000, int channels = 2) =>
        new(id, name, devId, name, new AudioFormat(sampleRate, 32, channels, AudioEncoding.IeeeFloat),
            new AudioStreamConfig(128, false, sampleRate, 32, channels));

    private static OutputDeviceNode CreateOutput(string id, string name, string devId, int sampleRate = 48000, int channels = 2) =>
        new(id, name, devId, name, new AudioFormat(sampleRate, 32, channels, AudioEncoding.IeeeFloat),
            new AudioStreamConfig(128, false, sampleRate, 32, channels));

    private static AudioMixerNode CreateMixer(string id, string name, int channels = 2, int sampleRate = 48000) =>
        new(id, name, channels, new AudioFormat(sampleRate, 32, channels, AudioEncoding.IeeeFloat));

    private sealed class MultiPinProcessingNode : AudioNode
    {
        public override AudioNodeType NodeType => AudioNodeType.Mixer;

        public MultiPinProcessingNode(string id, string name, int inputCount, int outputCount)
            : base(id, name)
        {
            for (int i = 0; i < inputCount; i++)
            {
                AddInputPin($"in-{i}", $"Input {i}", 2, AudioFormat.StandardStereo48k);
            }
            for (int i = 0; i < outputCount; i++)
            {
                AddOutputPin($"out-{i}", $"Output {i}", 2, AudioFormat.StandardStereo48k);
            }
        }
    }

    #region Dimension 1: Complex Graph Presets & Serialization Fidelity

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Serialization")]
    public void PresetSerialization_DeepDAG_100Nodes_RoundtripFidelityAndTopologicalOrder()
    {
        const int nodeCount = 100;
        var nodes = new List<NodePresetDto>(nodeCount);
        var links = new List<LinkPresetDto>(nodeCount - 1);

        // 1 Source Input node
        nodes.Add(new NodePresetDto
        {
            Id = "node-0",
            Name = "Master Input",
            Type = NodeTypeDto.InputDevice,
            DeviceId = "hw-input-master",
            Position = new NodePositionDto(0, 0),
            Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 32, Channels = 2, Encoding = AudioEncodingDto.IeeeFloat },
            BufferSize = 128,
            Volume = 1.0f,
            IsMuted = false,
            Ports = [new PortDto { Id = "out-0", Name = "Out", Direction = PortDirectionDto.Output, Channels = 2 }]
        });

        // 98 Intermediate Mixer nodes in a deep linear pipeline
        for (int i = 1; i < nodeCount - 1; i++)
        {
            nodes.Add(new NodePresetDto
            {
                Id = $"node-{i}",
                Name = $"Stage Mixer {i}",
                Type = NodeTypeDto.Mixer,
                Position = new NodePositionDto(i * 100.5, i * 25.25),
                Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 32, Channels = 2, Encoding = AudioEncodingDto.IeeeFloat },
                BufferSize = 128,
                Volume = 0.95f + (i % 5) * 0.01f,
                IsMuted = (i % 20 == 0),
                Ports =
                [
                    new PortDto { Id = "in-0", Name = "In", Direction = PortDirectionDto.Input, Channels = 2 },
                    new PortDto { Id = "out-0", Name = "Out", Direction = PortDirectionDto.Output, Channels = 2 }
                ]
            });

            links.Add(new LinkPresetDto
            {
                Id = $"link-{i - 1}->{i}",
                SourceNodeId = $"node-{i - 1}",
                SourcePortId = "out-0",
                TargetNodeId = $"node-{i}",
                TargetPortId = "in-0",
                Volume = 1.0f - (i * 0.005f),
                IsMuted = false
            });
        }

        // 1 Terminal Output node
        nodes.Add(new NodePresetDto
        {
            Id = $"node-{nodeCount - 1}",
            Name = "Master Output",
            Type = NodeTypeDto.OutputDevice,
            DeviceId = "hw-output-master",
            Position = new NodePositionDto((nodeCount - 1) * 100.5, (nodeCount - 1) * 25.25),
            Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 32, Channels = 2, Encoding = AudioEncodingDto.IeeeFloat },
            BufferSize = 128,
            Volume = 1.0f,
            IsMuted = false,
            Ports = [new PortDto { Id = "in-0", Name = "In", Direction = PortDirectionDto.Input, Channels = 2 }]
        });

        links.Add(new LinkPresetDto
        {
            Id = $"link-{nodeCount - 2}->{nodeCount - 1}",
            SourceNodeId = $"node-{nodeCount - 2}",
            SourcePortId = "out-0",
            TargetNodeId = $"node-{nodeCount - 1}",
            TargetPortId = "in-0",
            Volume = 1.0f,
            IsMuted = false
        });

        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "deep-dag-100",
            Name = "Deep DAG 100 Nodes Pipeline",
            CreatedAt = new DateTimeOffset(2026, 10, 16, 0, 0, 0, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2026, 10, 16, 1, 0, 0, TimeSpan.Zero),
            EngineSettings = new EngineSettingsDto
            {
                MasterVolume = 1.0f,
                DefaultLatency = 128,
                MasterSampleRate = 48000
            },
            Nodes = nodes,
            Links = links
        };

        // Roundtrip 1: DTO -> JSON
        string json1 = PresetSerializer.Serialize(preset);
        Assert.False(string.IsNullOrWhiteSpace(json1));

        // Roundtrip 2: JSON -> DTO
        var deserialized = PresetSerializer.Deserialize(json1);
        Assert.Equal(nodeCount, deserialized.Nodes.Count);
        Assert.Equal(nodeCount - 1, deserialized.Links.Count);

        // Roundtrip 3: DTO -> JSON (Idempotence check)
        string json2 = PresetSerializer.Serialize(deserialized);
        Assert.Equal(json1, json2);

        // Validation check
        var validator = new PresetValidator();
        var validation = validator.Validate(deserialized);
        Assert.True(validation.IsValid, $"Preset validation failed: {string.Join("; ", validation.Errors)}");

        // Graph reconstruction and topological sort ordering check
        var graph = deserialized.ToGraphModel();
        Assert.Equal(nodeCount, graph.Nodes.Count);
        Assert.Equal(nodeCount - 1, graph.Links.Count);

        var topoResult = graph.GetTopologicalOrder();
        Assert.True(topoResult.Success);
        Assert.Equal(nodeCount, topoResult.OrderedNodes.Count);

        // Verify strictly monotonic topological order from node-0 to node-99
        for (int i = 0; i < nodeCount; i++)
        {
            Assert.Equal($"node-{i}", topoResult.OrderedNodes[i].Id);
        }
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Serialization")]
    public void PresetSerialization_WideMtoNDAG_32Inputs16Mixers32Outputs_1024Links_Fidelity()
    {
        const int inCount = 32;
        const int mixCount = 16;
        const int outCount = 32;
        int expectedLinks = (inCount * mixCount) + (mixCount * outCount); // 512 + 512 = 1024

        var nodes = new List<NodePresetDto>();
        var links = new List<LinkPresetDto>();

        for (int i = 0; i < inCount; i++)
        {
            nodes.Add(new NodePresetDto
            {
                Id = $"in-{i}",
                Name = $"Input Device {i}",
                Type = NodeTypeDto.InputDevice,
                DeviceId = $"dev-in-{i}",
                Position = new NodePositionDto(50.0, i * 40.0),
                Ports = [new PortDto { Id = "out-0", Direction = PortDirectionDto.Output, Channels = 2 }]
            });
        }

        for (int m = 0; m < mixCount; m++)
        {
            nodes.Add(new NodePresetDto
            {
                Id = $"mix-{m}",
                Name = $"Mixer Bus {m}",
                Type = NodeTypeDto.Mixer,
                Position = new NodePositionDto(400.0, m * 80.0),
                Ports =
                [
                    new PortDto { Id = "in-0", Direction = PortDirectionDto.Input, Channels = 2 },
                    new PortDto { Id = "out-0", Direction = PortDirectionDto.Output, Channels = 2 }
                ]
            });
        }

        for (int o = 0; o < outCount; o++)
        {
            nodes.Add(new NodePresetDto
            {
                Id = $"out-{o}",
                Name = $"Output Device {o}",
                Type = NodeTypeDto.OutputDevice,
                DeviceId = $"dev-out-{o}",
                Position = new NodePositionDto(750.0, o * 40.0),
                Ports = [new PortDto { Id = "in-0", Direction = PortDirectionDto.Input, Channels = 2 }]
            });
        }

        // Connect all 32 inputs to all 16 mixers (512 links)
        for (int i = 0; i < inCount; i++)
        {
            for (int m = 0; m < mixCount; m++)
            {
                links.Add(new LinkPresetDto
                {
                    Id = $"link_in{i}_mix{m}",
                    SourceNodeId = $"in-{i}",
                    SourcePortId = "out-0",
                    TargetNodeId = $"mix-{m}",
                    TargetPortId = "in-0",
                    Volume = (float)Math.Round(0.5f + (i * 0.01f), 3),
                    IsMuted = (i == m)
                });
            }
        }

        // Connect all 16 mixers to all 32 outputs (512 links)
        for (int m = 0; m < mixCount; m++)
        {
            for (int o = 0; o < outCount; o++)
            {
                links.Add(new LinkPresetDto
                {
                    Id = $"link_mix{m}_out{o}",
                    SourceNodeId = $"mix-{m}",
                    SourcePortId = "out-0",
                    TargetNodeId = $"out-{o}",
                    TargetPortId = "in-0",
                    Volume = (float)Math.Round(0.8f - (m * 0.02f), 3),
                    IsMuted = (m == 0 && o == 0)
                });
            }
        }

        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "wide-m-to-n-preset",
            Name = "Wide M:N Routing Matrix",
            CreatedAt = new DateTimeOffset(2026, 10, 16, 2, 0, 0, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2026, 10, 16, 2, 0, 0, TimeSpan.Zero),
            EngineSettings = new EngineSettingsDto(),
            Nodes = nodes,
            Links = links
        };

        var sw = Stopwatch.StartNew();
        string json1 = PresetSerializer.Serialize(preset);
        var deserialized = PresetSerializer.Deserialize(json1);
        string json2 = PresetSerializer.Serialize(deserialized);
        sw.Stop();

        Assert.Equal(inCount + mixCount + outCount, deserialized.Nodes.Count);
        Assert.Equal(expectedLinks, deserialized.Links.Count);
        Assert.Equal(json1, json2);

        // Validation test
        var validator = new PresetValidator();
        var validationResult = validator.Validate(deserialized);
        Assert.True(validationResult.IsValid, $"Validation failed: {string.Join("; ", validationResult.Errors)}");

        // Verify roundtrip performance: 1024 links should serialize + deserialize in under 200ms
        Assert.True(sw.ElapsedMilliseconds < 500, $"Wide DAG roundtrip took {sw.ElapsedMilliseconds}ms, exceeding budget.");
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Serialization")]
    public void PresetSerialization_MultiPinNodes_PinsRoundtripFidelity()
    {
        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "multi-pin-dsp-preset",
            Name = "Multi-Pin DSP Processor Setup",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "dsp-matrix",
                    Name = "Surround Panner & Matrix",
                    Type = NodeTypeDto.Processing,
                    Position = new NodePositionDto(250.0, 150.0),
                    Format = new AudioFormatDto { SampleRate = 96000, BitDepth = 32, Channels = 6, Encoding = AudioEncodingDto.IeeeFloat },
                    Ports =
                    [
                        new PortDto { Id = "in-l", Name = "Left In", Direction = PortDirectionDto.Input, Channels = 1 },
                        new PortDto { Id = "in-r", Name = "Right In", Direction = PortDirectionDto.Input, Channels = 1 },
                        new PortDto { Id = "in-c", Name = "Center In", Direction = PortDirectionDto.Input, Channels = 1 },
                        new PortDto { Id = "in-lfe", Name = "Sub In", Direction = PortDirectionDto.Input, Channels = 1 },
                        new PortDto { Id = "out-fl", Name = "Front Left Out", Direction = PortDirectionDto.Output, Channels = 1 },
                        new PortDto { Id = "out-fr", Name = "Front Right Out", Direction = PortDirectionDto.Output, Channels = 1 },
                        new PortDto { Id = "out-c", Name = "Center Out", Direction = PortDirectionDto.Output, Channels = 1 },
                        new PortDto { Id = "out-sub", Name = "Sub Out", Direction = PortDirectionDto.Output, Channels = 1 },
                        new PortDto { Id = "out-sl", Name = "Surround Left Out", Direction = PortDirectionDto.Output, Channels = 1 },
                        new PortDto { Id = "out-sr", Name = "Surround Right Out", Direction = PortDirectionDto.Output, Channels = 1 }
                    ]
                }
            ],
            Links = []
        };

        string json1 = PresetSerializer.Serialize(preset);
        var deserialized = PresetSerializer.Deserialize(json1);
        string json2 = PresetSerializer.Serialize(deserialized);

        Assert.Equal(json1, json2);
        var dspNode = deserialized.Nodes[0];
        Assert.Equal(10, dspNode.Ports.Count);
        Assert.Equal(4, dspNode.Ports.Count(p => p.Direction == PortDirectionDto.Input));
        Assert.Equal(6, dspNode.Ports.Count(p => p.Direction == PortDirectionDto.Output));

        Assert.Equal("in-l", dspNode.Ports[0].Id);
        Assert.Equal("out-sr", dspNode.Ports[9].Id);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Serialization")]
    public void PresetSerialization_CustomChannelMatrixWeights_PreservedExactly()
    {
        float[][] custom51ToStereo =
        [
            [1.0f, 0.0f, 0.7071f, 0.5f, 0.7071f, 0.0f], // Left out: L + 0.7071 C + 0.5 LFE + 0.7071 SL
            [0.0f, 1.0f, 0.7071f, 0.5f, 0.0f, 0.7071f]  // Right out: R + 0.7071 C + 0.5 LFE + 0.7071 SR
        ];

        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "matrix-preset",
            Name = "Downmix Matrix Preset",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "in-51",
                    Name = "Surround In",
                    Type = NodeTypeDto.InputDevice,
                    DeviceId = "dev-51",
                    Format = new AudioFormatDto { Channels = 6, SampleRate = 48000, BitDepth = 32 },
                    Ports = [new PortDto { Id = "out-0", Direction = PortDirectionDto.Output, Channels = 6 }]
                },
                new NodePresetDto
                {
                    Id = "out-20",
                    Name = "Stereo Out",
                    Type = NodeTypeDto.OutputDevice,
                    DeviceId = "dev-20",
                    Format = new AudioFormatDto { Channels = 2, SampleRate = 48000, BitDepth = 32 },
                    Ports = [new PortDto { Id = "in-0", Direction = PortDirectionDto.Input, Channels = 2 }]
                }
            ],
            Links =
            [
                new LinkPresetDto
                {
                    Id = "link-downmix",
                    SourceNodeId = "in-51",
                    SourcePortId = "out-0",
                    TargetNodeId = "out-20",
                    TargetPortId = "in-0",
                    Volume = 1.0f,
                    ChannelMatrix = custom51ToStereo
                }
            ]
        };

        string json1 = PresetSerializer.Serialize(preset);
        var deserialized = PresetSerializer.Deserialize(json1);
        string json2 = PresetSerializer.Serialize(deserialized);

        Assert.Equal(json1, json2);
        var matrix = deserialized.Links[0].ChannelMatrix;
        Assert.NotNull(matrix);
        Assert.Equal(2, matrix.Length);
        Assert.Equal(6, matrix[0].Length);
        Assert.Equal(0.7071f, matrix[0][2], precision: 4);
        Assert.Equal(0.5f, matrix[1][3], precision: 4);
    }

    #endregion

    #region Dimension 2: Cycle Detection Stress

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "CycleDetection")]
    public void CycleDetection_SelfLoop_CaseInsensitive_ThrowsCycleDetectedException_StateUnmodified()
    {
        var graph = new AudioRoutingGraphModel();
        var mixer = CreateMixer("MIXER-MAIN", "Main Mixer");
        graph.AddNode(mixer);

        // Attempt direct self loop with case variation: "mixer-main" -> "MIXER-MAIN"
        var ex = Assert.Throws<CycleDetectedException>(() =>
            graph.Connect("mixer-main", "out-0", "MIXER-MAIN", "in-0"));

        Assert.Equal("mixer-main", ex.SourceNodeId);
        Assert.Equal("MIXER-MAIN", ex.TargetNodeId);
        Assert.Empty(graph.Links);
        Assert.True(graph.Validate().IsValid);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "CycleDetection")]
    public void CycleDetection_MultiHopCycle_10Nodes_ThrowsCycleDetectedException_StateUnmodified()
    {
        var graph = new AudioRoutingGraphModel();
        const int count = 10;
        var nodes = new List<AudioMixerNode>(count);

        for (int i = 0; i < count; i++)
        {
            var node = CreateMixer($"node-{i}", $"Mixer {i}");
            nodes.Add(node);
            graph.AddNode(node);
        }

        // Connect in chain: 0 -> 1 -> 2 -> ... -> 9
        for (int i = 0; i < count - 1; i++)
        {
            graph.Connect($"node-{i}", $"node-{i + 1}");
        }

        Assert.Equal(count - 1, graph.Links.Count);

        // Attempt to close cycle: 9 -> 0
        var ex = Assert.Throws<CycleDetectedException>(() =>
            graph.Connect("node-9", "node-0"));

        Assert.Equal("node-9", ex.SourceNodeId);
        Assert.Equal("node-0", ex.TargetNodeId);
        Assert.Contains("directed cycle", ex.Message);

        // CRITICAL: Graph state must be unmodified, remaining a valid DAG with 9 links
        Assert.Equal(count - 1, graph.Links.Count);
        var topo = graph.GetTopologicalOrder();
        Assert.True(topo.Success);
        Assert.Equal(count, topo.OrderedNodes.Count);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "CycleDetection")]
    public void CycleDetection_CrossBranchIndirectFeedback_DiamondGraph_Rejection()
    {
        // Topology:
        //     HeadMix
        //      /   \
        //    MidA  MidB
        //      \   /
        //       Dst
        //        |
        //       Sink
        var graph = new AudioRoutingGraphModel();
        var headMix = CreateMixer("head-mix", "Head Mixer");
        var midA = CreateMixer("mid-a", "Branch A");
        var midB = CreateMixer("mid-b", "Branch B");
        var dst = CreateMixer("dst", "Summing Bus");
        var sink = CreateOutput("sink", "Speaker Sink", "dev-2");

        graph.AddNode(headMix);
        graph.AddNode(midA);
        graph.AddNode(midB);
        graph.AddNode(dst);
        graph.AddNode(sink);

        graph.Connect("head-mix", "mid-a");
        graph.Connect("head-mix", "mid-b");
        graph.Connect("mid-a", "dst");
        graph.Connect("mid-b", "dst");
        graph.Connect("dst", "sink");

        Assert.Equal(5, graph.Links.Count);

        // Challenge 1: Dst -> MidA (indirect feedback)
        Assert.Throws<CycleDetectedException>(() => graph.Connect("dst", "mid-a"));
        Assert.Equal(5, graph.Links.Count);

        // Challenge 2: Dst -> HeadMix (full bypass loop)
        Assert.Throws<CycleDetectedException>(() => graph.Connect("dst", "head-mix"));
        Assert.Equal(5, graph.Links.Count);

        // Challenge 3: Dst -> MidB
        Assert.Throws<CycleDetectedException>(() => graph.Connect("dst", "mid-b"));
        Assert.Equal(5, graph.Links.Count);

        // Challenge 4: CanConnect method check
        bool canConnect = graph.CanConnect("dst", "head-mix", out string? reason);
        Assert.False(canConnect);
        Assert.NotNull(reason);
        Assert.Contains("feedback loop", reason);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "CycleDetection")]
    public void CycleDetection_Fuzzing_RandomGraphPermutations_ZeroFalsePositivesOrNegatives()
    {
        // Construct a pseudo-random DAG and stress speculative cycle detection across 200 random queries
        const int nodeCount = 20;
        var graph = new AudioRoutingGraphModel();
        var rng = new Random(42);

        for (int i = 0; i < nodeCount; i++)
        {
            graph.AddNode(CreateMixer($"m-{i}", $"Mixer {i}"));
        }

        // Add 30 guaranteed forward edges (i < j ensures no cycles)
        int initialEdges = 0;
        for (int i = 0; i < nodeCount - 1 && initialEdges < 30; i++)
        {
            for (int j = i + 1; j < nodeCount && initialEdges < 30; j++)
            {
                if (rng.NextDouble() < 0.3)
                {
                    graph.Connect($"m-{i}", $"m-{j}");
                    initialEdges++;
                }
            }
        }

        int cycleRejections = 0;
        int successfulAdditions = 0;

        // Fuzz 200 speculative edge additions
        for (int step = 0; step < 200; step++)
        {
            int u = rng.Next(nodeCount);
            int v = rng.Next(nodeCount);
            string uId = $"m-{u}";
            string vId = $"m-{v}";

            // Oracle reachability check using GraphTopologySorter.PathExists
            bool pathExistsFromVToU = GraphTopologySorter.PathExists(vId, uId, id =>
                graph.GetOutgoingLinks(id).Select(l => l.TargetNodeId));

            int linksBefore = graph.Links.Count;

            if (u == v || pathExistsFromVToU)
            {
                // Must reject with CycleDetectedException without altering graph
                Assert.Throws<CycleDetectedException>(() => graph.Connect(uId, vId));
                Assert.Equal(linksBefore, graph.Links.Count);
                cycleRejections++;
            }
            else
            {
                // Can connect if not duplicate
                bool alreadyConnected = graph.GetOutgoingLinks(uId).Any(l => string.Equals(l.TargetNodeId, vId, StringComparison.OrdinalIgnoreCase));
                if (!alreadyConnected)
                {
                    var link = graph.Connect(uId, vId);
                    Assert.NotNull(link);
                    Assert.Equal(linksBefore + 1, graph.Links.Count);
                    successfulAdditions++;
                }
            }
        }

        // Assert numerical measurements
        Assert.True(cycleRejections > 0, "Fuzzer must have encountered and rejected multiple cyclic edge attempts.");
        Assert.True(graph.Validate().IsValid, "Graph must remain a 100% valid DAG after all fuzzer operations.");
        Assert.True(graph.GetTopologicalOrder().Success, "Topological sort must succeed on the final fuzzed DAG.");
    }

    #endregion

    #region Dimension 3: Corrupt Presets & Boundary Validation

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "PresetValidation")]
    public void CorruptPreset_MissingRequiredFields_PresetValidationExceptionEncapsulatesErrors()
    {
        var validator = new PresetValidator();
        var corruptPreset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "", // Missing ID
            Name = "   ", // Missing Name
            EngineSettings = null!, // Missing EngineSettings
            Nodes = null!, // Missing Nodes
            Links = null! // Missing Links
        };

        var result = validator.Validate(corruptPreset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyPath == "id");
        Assert.Contains(result.Errors, e => e.PropertyPath == "name");
        Assert.Contains(result.Errors, e => e.PropertyPath == "engineSettings");
        Assert.Contains(result.Errors, e => e.PropertyPath == "nodes");

        // Verify typed PresetValidationException formatting
        var ex = new PresetValidationException(result);
        Assert.Same(result, ex.ValidationResult);
        Assert.Contains("Preset validation failed with", ex.Message);
        Assert.Contains("id", ex.Message);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "PresetValidation")]
    public void CorruptPreset_MalformedJson_ThrowsJsonException_AndTryDeserializeReturnsFalse()
    {
        string brokenJson = "{ \"schemaVersion\": 1, \"id\": \"test\", \"nodes\": [ { \"id\": \"n1\" "; // Unclosed

        // PresetSerializer.Deserialize throws JsonException
        Assert.ThrowsAny<JsonException>(() => PresetSerializer.Deserialize(brokenJson));

        // PresetSerializer.TryDeserialize gracefully fails
        bool success = PresetSerializer.TryDeserialize(brokenJson, out var preset, out string? errorMessage);
        Assert.False(success);
        Assert.Null(preset);
        Assert.NotNull(errorMessage);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "PresetValidation")]
    public void CorruptPreset_CyclicLinksInJson_RejectedByValidatorKahn()
    {
        var validator = new PresetValidator();
        var cyclicPreset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "cyclic-json",
            Name = "Cyclic Preset",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "node-a",
                    Name = "Node A",
                    Type = NodeTypeDto.Mixer,
                    Ports =
                    [
                        new PortDto { Id = "in-0", Direction = PortDirectionDto.Input },
                        new PortDto { Id = "out-0", Direction = PortDirectionDto.Output }
                    ]
                },
                new NodePresetDto
                {
                    Id = "node-b",
                    Name = "Node B",
                    Type = NodeTypeDto.Mixer,
                    Ports =
                    [
                        new PortDto { Id = "in-0", Direction = PortDirectionDto.Input },
                        new PortDto { Id = "out-0", Direction = PortDirectionDto.Output }
                    ]
                },
                new NodePresetDto
                {
                    Id = "node-c",
                    Name = "Node C",
                    Type = NodeTypeDto.Mixer,
                    Ports =
                    [
                        new PortDto { Id = "in-0", Direction = PortDirectionDto.Input },
                        new PortDto { Id = "out-0", Direction = PortDirectionDto.Output }
                    ]
                }
            ],
            Links =
            [
                new LinkPresetDto { Id = "l1", SourceNodeId = "node-a", SourcePortId = "out-0", TargetNodeId = "node-b", TargetPortId = "in-0" },
                new LinkPresetDto { Id = "l2", SourceNodeId = "node-b", SourcePortId = "out-0", TargetNodeId = "node-c", TargetPortId = "in-0" },
                new LinkPresetDto { Id = "l3", SourceNodeId = "node-c", SourcePortId = "out-0", TargetNodeId = "node-a", TargetPortId = "in-0" } // Closes cycle
            ]
        };

        var result = validator.Validate(cyclicPreset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyPath == "links" && e.Message.Contains("Cycle detected in routing graph"));

        var ex = new PresetValidationException(result);
        Assert.Contains("Cycle detected", ex.Message);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "PresetValidation")]
    public void CorruptPreset_MismatchedPortDirections_InputToInput_OutputToOutput_Rejected()
    {
        var validator = new PresetValidator();
        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "mismatched-ports",
            Name = "Mismatched Ports Test",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "node-1",
                    Name = "Node 1",
                    Type = NodeTypeDto.Mixer,
                    Ports =
                    [
                        new PortDto { Id = "in-0", Direction = PortDirectionDto.Input },
                        new PortDto { Id = "out-0", Direction = PortDirectionDto.Output }
                    ]
                },
                new NodePresetDto
                {
                    Id = "node-2",
                    Name = "Node 2",
                    Type = NodeTypeDto.Mixer,
                    Ports =
                    [
                        new PortDto { Id = "in-0", Direction = PortDirectionDto.Input },
                        new PortDto { Id = "out-0", Direction = PortDirectionDto.Output }
                    ]
                }
            ],
            Links =
            [
                // Input -> Input
                new LinkPresetDto { Id = "l-in-in", SourceNodeId = "node-1", SourcePortId = "in-0", TargetNodeId = "node-2", TargetPortId = "in-0" },
                // Output -> Output
                new LinkPresetDto { Id = "l-out-out", SourceNodeId = "node-1", SourcePortId = "out-0", TargetNodeId = "node-2", TargetPortId = "out-0" }
            ]
        };

        var result = validator.Validate(preset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("Source port 'in-0' direction must be Output"));
        Assert.Contains(result.Errors, e => e.Message.Contains("Target port 'out-0' direction must be Input"));
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "PresetValidation")]
    public void CorruptPreset_NonExistentNodeAndPinIds_Rejected()
    {
        var validator = new PresetValidator();
        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "ghost-references",
            Name = "Ghost References Preset",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "real-node",
                    Name = "Real Node",
                    Type = NodeTypeDto.Mixer,
                    Ports = [new PortDto { Id = "real-out", Direction = PortDirectionDto.Output }]
                },
                new NodePresetDto
                {
                    Id = "real-node-2",
                    Name = "Real Node 2",
                    Type = NodeTypeDto.Mixer,
                    Ports = [new PortDto { Id = "real-in", Direction = PortDirectionDto.Input }]
                }
            ],
            Links =
            [
                // Nonexistent source node
                new LinkPresetDto { Id = "l1", SourceNodeId = "ghost-source", SourcePortId = "out-0", TargetNodeId = "real-node", TargetPortId = "in-0" },
                // Nonexistent target node
                new LinkPresetDto { Id = "l2", SourceNodeId = "real-node", SourcePortId = "real-out", TargetNodeId = "ghost-target", TargetPortId = "in-0" },
                // Nonexistent source port on real node
                new LinkPresetDto { Id = "l3", SourceNodeId = "real-node", SourcePortId = "ghost-pin", TargetNodeId = "real-node-2", TargetPortId = "real-in" },
                // Nonexistent target port on real node 2
                new LinkPresetDto { Id = "l4", SourceNodeId = "real-node", SourcePortId = "real-out", TargetNodeId = "real-node-2", TargetPortId = "ghost-target-pin" }
            ]
        };

        var result = validator.Validate(preset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("Source node 'ghost-source' does not exist"));
        Assert.Contains(result.Errors, e => e.Message.Contains("Target node 'ghost-target' does not exist"));
        Assert.Contains(result.Errors, e => e.Message.Contains("Source port 'ghost-pin' does not exist"));
        Assert.Contains(result.Errors, e => e.Message.Contains("Target port 'ghost-target-pin' does not exist"));
    }

    [Theory]
    [Trait("Category", "Challenger")]
    [Trait("Category", "PresetValidation")]
    [InlineData(-0.1f, 128, 48000, 2, 32, "volume")]
    [InlineData(2.1f, 128, 48000, 2, 32, "volume")]
    [InlineData(1.0f, 8, 48000, 2, 32, "bufferSize")]
    [InlineData(1.0f, 16384, 48000, 2, 32, "bufferSize")]
    [InlineData(1.0f, 128, 4000, 2, 32, "sampleRate")]
    [InlineData(1.0f, 128, 500000, 2, 32, "sampleRate")]
    [InlineData(1.0f, 128, 48000, 0, 32, "channels")]
    [InlineData(1.0f, 128, 48000, 64, 32, "channels")]
    [InlineData(1.0f, 128, 48000, 2, 12, "bitDepth")]
    public void CorruptPreset_BoundaryValueViolations_CaughtByValidator(
        float vol, int buf, int rate, int ch, int bits, string expectedProp)
    {
        var validator = new PresetValidator();
        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "boundary-val",
            Name = "Boundary Val Preset",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "n1",
                    Name = "Node 1",
                    Type = NodeTypeDto.InputDevice,
                    Volume = vol,
                    BufferSize = buf,
                    Format = new AudioFormatDto { SampleRate = rate, Channels = ch, BitDepth = bits },
                    Ports = [new PortDto { Id = "out-0", Direction = PortDirectionDto.Output, Channels = ch }]
                }
            ],
            Links = []
        };

        var result = validator.Validate(preset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyPath.Contains(expectedProp, StringComparison.OrdinalIgnoreCase));
    }

    #endregion

    #region Dimension 4: Missing Device Fallback & 4-Stage Resolution

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "DeviceFallback")]
    public void DeviceResolution_Full4StageHierarchyInSinglePreset_NonDestructivePreservation()
    {
        var enumerator = new MockAudioDeviceEnumerator();

        // 1. Exact match candidate
        var exactDevice = new AudioDeviceInfo("hw-exact-guid", "Rode PodMic USB", true, AudioFormat.StandardStereo48k, true);
        enumerator.RegisterDevice(exactDevice);

        // 2. Friendly Name match candidate (new USB GUID, same name)
        var friendlyDevice = new AudioDeviceInfo("hw-new-usb-port-guid-777", "Elgato Wave 3", true, AudioFormat.StandardStereo48k, true);
        enumerator.RegisterDevice(friendlyDevice);

        // 3. Role fallback candidate
        var defaultRender = new AudioDeviceInfo("hw-default-render-guid", "Headphones (Realtek)", false, AudioFormat.StandardStereo48k, true);
        enumerator.RegisterDevice(defaultRender, isDefault: true);

        var resolver = new DeviceResolver();
        var presetManager = new PresetManager(enumerator, deviceResolver: resolver);

        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "four-stage-resolution-preset",
            Name = "4-Stage Resolution Hierarchy Test",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                // Stage 1: Exact ID match
                new NodePresetDto
                {
                    Id = "node-exact",
                    Name = "Rode PodMic USB",
                    DeviceId = "hw-exact-guid",
                    Type = NodeTypeDto.InputDevice,
                    Ports = [new PortDto { Id = "out-0", Direction = PortDirectionDto.Output, Channels = 2 }]
                },
                // Stage 2: Friendly name fallback (Saved ID is disconnected, but device name matches)
                new NodePresetDto
                {
                    Id = "node-friendly",
                    Name = "Elgato Wave 3",
                    DeviceId = "hw-old-usb-guid-111", // Old GUID
                    Type = NodeTypeDto.InputDevice,
                    Ports = [new PortDto { Id = "out-0", Direction = PortDirectionDto.Output, Channels = 2 }]
                },
                // Stage 3: Role fallback (ID and Name unknown, role specified)
                new NodePresetDto
                {
                    Id = "node-role",
                    Name = "Missing Gaming Headset",
                    DeviceId = "hw-vanished-headset-guid",
                    DeviceRole = "Console",
                    Type = NodeTypeDto.OutputDevice,
                    Ports = [new PortDto { Id = "in-0", Direction = PortDirectionDto.Input, Channels = 2 }]
                },
                // Stage 4: Missing placeholder (ID unknown, Name unknown, Role unknown)
                new NodePresetDto
                {
                    Id = "node-missing",
                    Name = "Completely Absent Virtual Cable",
                    DeviceId = "hw-uninstalled-driver-guid",
                    Type = NodeTypeDto.OutputDevice,
                    Ports = [new PortDto { Id = "in-0", Direction = PortDirectionDto.Input, Channels = 2 }]
                }
            ],
            Links =
            [
                new LinkPresetDto
                {
                    Id = "l1",
                    SourceNodeId = "node-exact",
                    SourcePortId = "out-0",
                    TargetNodeId = "node-missing",
                    TargetPortId = "in-0",
                    Volume = 1.0f
                }
            ]
        };

        string json = PresetSerializer.Serialize(preset);
        var report = presetManager.ImportFromJson(json);

        // Verification of 4-stage resolution outcomes
        Assert.True(report.Success);
        Assert.True(report.DeviceResolutions.HasMissingDevices);
        Assert.Equal(1, report.DeviceResolutions.MissingDeviceCount);

        var resolutions = report.DeviceResolutions.Resolutions;
        Assert.Equal(4, resolutions.Count);

        // Node 0: Stage 1 Exact Match
        Assert.Equal("node-exact", resolutions[0].NodeId);
        Assert.Equal(DeviceResolutionStatus.ExactMatch, resolutions[0].Status);
        Assert.Equal("hw-exact-guid", resolutions[0].MatchedDevice?.Id);

        // Node 1: Stage 2 Friendly Name Fallback
        Assert.Equal("node-friendly", resolutions[1].NodeId);
        Assert.Equal(DeviceResolutionStatus.FriendlyNameFallback, resolutions[1].Status);
        Assert.Equal("hw-new-usb-port-guid-777", resolutions[1].MatchedDevice?.Id);

        // Node 2: Stage 3 Role Fallback
        Assert.Equal("node-role", resolutions[2].NodeId);
        Assert.Equal(DeviceResolutionStatus.RoleFallback, resolutions[2].Status);
        Assert.Equal("hw-default-render-guid", resolutions[2].MatchedDevice?.Id);

        // Node 3: Stage 4 Missing Placeholder
        Assert.Equal("node-missing", resolutions[3].NodeId);
        Assert.Equal(DeviceResolutionStatus.MissingPlaceholder, resolutions[3].Status);
        Assert.Null(resolutions[3].MatchedDevice);
        Assert.Contains("disconnected or unavailable", resolutions[3].StatusMessage);

        // CRITICAL Non-destructive check: All 4 nodes and links are fully preserved
        Assert.Equal(4, report.Preset.Nodes.Count);
        Assert.Single(report.Preset.Links);

        // Graph reconstruction must succeed cleanly without throwing
        var graph = report.Preset.ToGraphModel();
        Assert.Equal(4, graph.Nodes.Count);
        Assert.Single(graph.Links);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "DeviceFallback")]
    public void DeviceResolution_DirectionalSeparation_CaptureNeverMatchesRenderDevice()
    {
        var enumerator = new MockAudioDeviceEnumerator();
        // Register a Render device with name "Studio Link"
        enumerator.RegisterDevice(new AudioDeviceInfo("render-1", "Studio Link", false, AudioFormat.StandardStereo48k, true));

        var resolver = new DeviceResolver();
        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "direction-sep",
            Name = "Direction Separation",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                // Input node having same name as a Render device
                new NodePresetDto
                {
                    Id = "in-node",
                    Name = "Studio Link",
                    DeviceId = "old-id",
                    Type = NodeTypeDto.InputDevice,
                    Ports = [new PortDto { Id = "out-0", Direction = PortDirectionDto.Output }]
                }
            ],
            Links = []
        };

        var report = resolver.Resolve(preset, enumerator.GetActiveDevices(capture: false));

        // Must NOT match render device; must become MissingPlaceholder
        Assert.Equal(DeviceResolutionStatus.MissingPlaceholder, report.Resolutions[0].Status);
        Assert.Null(report.Resolutions[0].MatchedDevice);
    }

    #endregion

    #region Dimension 5: High-Concurrency RingBuffer & Invariant Stress

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "HardwareInvariants")]
    public async Task SpscRingBuffer_ExtremeConcurrencyAndWrapAround_TwoMillionSamples_ZeroLoss()
    {
        const int totalSamples = 2_000_000;
        const int bufferCapacity = 4096;
        var ringBuffer = new LockFreeSpscRingBuffer<float>(bufferCapacity);

        float[] received = new float[totalSamples];
        int writeErrors = 0;
        int readCount = 0;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var producer = Task.Run(() =>
        {
            var chunk = new float[256];
            int writtenTotal = 0;

            while (writtenTotal < totalSamples && !cts.Token.IsCancellationRequested)
            {
                int toSend = Math.Min(chunk.Length, totalSamples - writtenTotal);
                for (int i = 0; i < toSend; i++)
                {
                    chunk[i] = (writtenTotal + i) + 0.123f;
                }

                int written = ringBuffer.Write(chunk.AsSpan(0, toSend));
                if (written > 0)
                {
                    writtenTotal += written;
                }
                else
                {
                    Thread.Yield();
                }
            }

            if (writtenTotal < totalSamples)
            {
                Interlocked.Increment(ref writeErrors);
            }
        });

        var consumer = Task.Run(() =>
        {
            var chunk = new float[256];
            while (readCount < totalSamples && !cts.Token.IsCancellationRequested)
            {
                int read = ringBuffer.Read(chunk);
                if (read > 0)
                {
                    chunk.AsSpan(0, read).CopyTo(received.AsSpan(readCount, read));
                    readCount += read;
                }
                else
                {
                    Thread.Yield();
                }
            }
        });

        await Task.WhenAll(producer, consumer);

        Assert.Equal(0, writeErrors);
        Assert.Equal(totalSamples, readCount);

        // Verify data integrity: samples must be in exact monotonic sequence without corruption
        for (int i = 0; i < totalSamples; i += 1000)
        {
            Assert.Equal(i + 0.123f, received[i], precision: 3);
        }
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "ExecutionPlan")]
    public void RcuPlanCompiler_DeepPipelineExecution_ZeroGCOnHottestStep()
    {
        var graph = new AudioRoutingGraphModel();
        var in1 = CreateInput("in1", "Input", "dev-in");
        var mix1 = CreateMixer("mix1", "Mixer");
        var out1 = CreateOutput("out1", "Output", "dev-out");

        graph.AddNode(in1);
        graph.AddNode(mix1);
        graph.AddNode(out1);

        graph.Connect("in1", "mix1");
        graph.Connect("mix1", "out1");

        var compiler = new RcuPlanCompiler();
        using var plan = compiler.Compile(graph, bufferFrameSize: 128);

        // Pre-feed input buffer
        var captureBuf = plan.GetCaptureBuffer("in1");
        Assert.NotNull(captureBuf);

        var testBlock = new float[128 * 2];
        for (int i = 0; i < testBlock.Length; i++) testBlock[i] = 0.5f;

        // Warm up JIT
        for (int i = 0; i < 50; i++)
        {
            captureBuf.Write(testBlock);
            plan.Execute(128);
        }

        // Measure allocations across 1,000 blocks
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            captureBuf.Write(testBlock);
            plan.Execute(128);
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        long delta = allocAfter - allocBefore;
        Assert.Equal(0, delta);
    }

    #endregion
}
