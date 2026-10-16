using System.Text.Json;
using NodeAudioRepeater.Core.Serialization.Dtos;
using NodeAudioRepeater.Core.Serialization.Json;
using NodeAudioRepeater.Core.Serialization.Validation;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class PresetValidationBoundaryTests
{
    private readonly PresetValidator _validator = new();

    private static GraphPresetDto CreateBasePreset() => new()
    {
        SchemaVersion = 1,
        Id = "preset-test",
        Name = "Test Preset",
        EngineSettings = new EngineSettingsDto(),
        Nodes =
        [
            new NodePresetDto
            {
                Id = "node-1",
                Name = "Input",
                Type = NodeTypeDto.InputDevice,
                Ports = [new PortDto { Id = "out-0", Direction = PortDirectionDto.Output, Channels = 2 }]
            },
            new NodePresetDto
            {
                Id = "node-2",
                Name = "Output",
                Type = NodeTypeDto.OutputDevice,
                Ports = [new PortDto { Id = "in-0", Direction = PortDirectionDto.Input, Channels = 2 }]
            }
        ],
        Links =
        [
            new LinkPresetDto
            {
                Id = "link-1",
                SourceNodeId = "node-1",
                SourcePortId = "out-0",
                TargetNodeId = "node-2",
                TargetPortId = "in-0"
            }
        ]
    };

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(99)]
    public void PresetValidator_SchemaVersionMismatch_FailsValidation(int version)
    {
        var preset = CreateBasePreset() with { SchemaVersion = version };
        var result = _validator.Validate(preset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyPath == "schemaVersion");
    }

    [Fact]
    public void PresetValidator_DuplicateNodeId_FailsValidation()
    {
        var preset = CreateBasePreset();
        preset.Nodes.Add(new NodePresetDto { Id = "node-1", Name = "Duplicate Node" });

        var result = _validator.Validate(preset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("Duplicate node id"));
    }

    [Fact]
    public void PresetValidator_DuplicateLinkId_FailsValidation()
    {
        var preset = CreateBasePreset();
        preset.Links.Add(new LinkPresetDto
        {
            Id = "link-1",
            SourceNodeId = "node-1",
            SourcePortId = "out-0",
            TargetNodeId = "node-2",
            TargetPortId = "in-0"
        });

        var result = _validator.Validate(preset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("Duplicate link id"));
    }

    [Fact]
    public void PresetValidator_LinkReferencingNonExistentNode_FailsValidation()
    {
        var preset = CreateBasePreset();
        preset.Links.Add(new LinkPresetDto
        {
            Id = "link-ghost",
            SourceNodeId = "ghost-node",
            SourcePortId = "out-0",
            TargetNodeId = "node-2",
            TargetPortId = "in-0"
        });

        var result = _validator.Validate(preset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyPath.Contains("sourceNodeId"));
    }

    [Fact]
    public void PresetValidator_PortDirectionMismatch_FailsValidation()
    {
        var preset = CreateBasePreset();
        // Add an input port to node-1
        preset.Nodes[0].Ports.Add(new PortDto { Id = "in-alt", Direction = PortDirectionDto.Input, Channels = 2 });
        // Connect Input port to Input port (node-1:in-alt -> node-2:in-0)
        preset.Links[0] = preset.Links[0] with { SourceNodeId = "node-1", SourcePortId = "in-alt", TargetNodeId = "node-2", TargetPortId = "in-0" };

        var result = _validator.Validate(preset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("direction must be Output"));
    }

    [Fact]
    public void PresetValidator_CycleDetection_KahnAlgorithm_FailsValidation()
    {
        var preset = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "cycle-test",
            Name = "Cyclic Preset",
            EngineSettings = new EngineSettingsDto(),
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "a",
                    Name = "A",
                    Type = NodeTypeDto.Mixer,
                    Ports =
                    [
                        new PortDto { Id = "in", Direction = PortDirectionDto.Input },
                        new PortDto { Id = "out", Direction = PortDirectionDto.Output }
                    ]
                },
                new NodePresetDto
                {
                    Id = "b",
                    Name = "B",
                    Type = NodeTypeDto.Mixer,
                    Ports =
                    [
                        new PortDto { Id = "in", Direction = PortDirectionDto.Input },
                        new PortDto { Id = "out", Direction = PortDirectionDto.Output }
                    ]
                }
            ],
            Links =
            [
                new LinkPresetDto { Id = "l1", SourceNodeId = "a", SourcePortId = "out", TargetNodeId = "b", TargetPortId = "in" },
                new LinkPresetDto { Id = "l2", SourceNodeId = "b", SourcePortId = "out", TargetNodeId = "a", TargetPortId = "in" }
            ]
        };

        var result = _validator.Validate(preset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("Cycle detected in routing graph"));
    }

    [Fact]
    public void PresetValidator_ExtremeVolumeAndBufferSize_BoundaryChecks()
    {
        var preset = CreateBasePreset();
        preset.Nodes[0] = preset.Nodes[0] with { Volume = 2.5f, BufferSize = 10 }; // invalid volume and buffer size

        var result = _validator.Validate(preset);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyPath.Contains("volume"));
        Assert.Contains(result.Errors, e => e.PropertyPath.Contains("bufferSize"));
    }

    [Fact]
    public void PresetSerializer_MalformedJson_ThrowsJsonException()
    {
        string malformed = "{\"schemaVersion\": 1, \"nodes\": [";
        Assert.ThrowsAny<JsonException>(() => PresetSerializer.Deserialize(malformed));
    }
}
