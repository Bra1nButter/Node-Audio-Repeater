using System;
using NodeAudioRepeater.Core.Serialization.Dtos;
using NodeAudioRepeater.Core.Serialization.Json;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier3_Pairwise;

public class PresetRoundtripFidelityTests
{
    [Fact]
    public void PresetRoundtripFidelity_ComplexBroadcastPreset_SemanticIdentity()
    {
        var original = new GraphPresetDto
        {
            SchemaVersion = 1,
            Id = "broadcast-pro-setup",
            Name = "Pro Broadcast Live Setup",
            Description = "3 inputs mixed into Stream and Monitor outputs",
            CreatedAt = new DateTimeOffset(2026, 10, 16, 12, 0, 0, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2026, 10, 16, 12, 30, 0, TimeSpan.Zero),
            EngineSettings = new EngineSettingsDto
            {
                MasterVolume = 1.0f,
                DefaultLatency = 64,
                IsEngineRunning = true,
                MasterSampleRate = 48000,
                EnableMmcss = true
            },
            Nodes =
            [
                new NodePresetDto
                {
                    Id = "in-mic",
                    Name = "Shure SM7B",
                    Type = NodeTypeDto.InputDevice,
                    DeviceId = "dev-mic-guid",
                    Position = new NodePositionDto(120.456, 80.789),
                    Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 24, Channels = 1, Encoding = AudioEncodingDto.Pcm },
                    BufferSize = 64,
                    ExclusiveMode = true,
                    QualityMode = QualityModeDto.AutoBestSource,
                    Volume = 1.25f,
                    Ports = [new PortDto { Id = "out-0", Name = "Mic Out", Direction = PortDirectionDto.Output, Channels = 1 }]
                },
                new NodePresetDto
                {
                    Id = "in-game",
                    Name = "Game Sound",
                    Type = NodeTypeDto.InputDevice,
                    DeviceId = "dev-game-guid",
                    Position = new NodePositionDto(120.456, 240.123),
                    Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 32, Channels = 2, Encoding = AudioEncodingDto.IeeeFloat },
                    BufferSize = 64,
                    Volume = 0.85f,
                    Ports = [new PortDto { Id = "out-0", Name = "Game Out", Direction = PortDirectionDto.Output, Channels = 2 }]
                },
                new NodePresetDto
                {
                    Id = "in-discord",
                    Name = "Discord Chat",
                    Type = NodeTypeDto.InputDevice,
                    DeviceId = "dev-discord-guid",
                    Position = new NodePositionDto(120.456, 400.987),
                    Format = new AudioFormatDto { SampleRate = 44100, BitDepth = 16, Channels = 2, Encoding = AudioEncodingDto.Pcm },
                    BufferSize = 128,
                    Volume = 0.90f,
                    Ports = [new PortDto { Id = "out-0", Name = "Discord Out", Direction = PortDirectionDto.Output, Channels = 2 }]
                },
                new NodePresetDto
                {
                    Id = "mix-stream",
                    Name = "OBS Stream Bus",
                    Type = NodeTypeDto.Mixer,
                    Position = new NodePositionDto(450.0, 160.0),
                    Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 32, Channels = 2 },
                    Volume = 1.0f,
                    Ports =
                    [
                        new PortDto { Id = "in-0", Name = "In", Direction = PortDirectionDto.Input, Channels = 2 },
                        new PortDto { Id = "out-0", Name = "Out", Direction = PortDirectionDto.Output, Channels = 2 }
                    ]
                },
                new NodePresetDto
                {
                    Id = "mix-phones",
                    Name = "Headphones Monitor Bus",
                    Type = NodeTypeDto.Mixer,
                    Position = new NodePositionDto(450.0, 360.0),
                    Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 32, Channels = 2 },
                    Volume = 0.7071f,
                    Ports =
                    [
                        new PortDto { Id = "in-0", Name = "In", Direction = PortDirectionDto.Input, Channels = 2 },
                        new PortDto { Id = "out-0", Name = "Out", Direction = PortDirectionDto.Output, Channels = 2 }
                    ]
                },
                new NodePresetDto
                {
                    Id = "out-obs",
                    Name = "OBS Virtual Line",
                    Type = NodeTypeDto.OutputDevice,
                    DeviceId = "dev-obs-guid",
                    Position = new NodePositionDto(780.0, 160.0),
                    Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 32, Channels = 2 },
                    BufferSize = 64,
                    Ports = [new PortDto { Id = "in-0", Name = "Render In", Direction = PortDirectionDto.Input, Channels = 2 }]
                },
                new NodePresetDto
                {
                    Id = "out-phones",
                    Name = "DAC Headphones",
                    Type = NodeTypeDto.OutputDevice,
                    DeviceId = "dev-dac-guid",
                    Position = new NodePositionDto(780.0, 360.0),
                    Format = new AudioFormatDto { SampleRate = 48000, BitDepth = 24, Channels = 2, Encoding = AudioEncodingDto.Pcm },
                    BufferSize = 64,
                    ExclusiveMode = true,
                    Ports = [new PortDto { Id = "in-0", Name = "Render In", Direction = PortDirectionDto.Input, Channels = 2 }]
                }
            ],
            Links =
            [
                new LinkPresetDto { Id = "l1", SourceNodeId = "in-mic", SourcePortId = "out-0", TargetNodeId = "mix-stream", TargetPortId = "in-0", Volume = 1.0f },
                new LinkPresetDto { Id = "l2", SourceNodeId = "in-game", SourcePortId = "out-0", TargetNodeId = "mix-stream", TargetPortId = "in-0", Volume = 0.7f },
                new LinkPresetDto { Id = "l3", SourceNodeId = "in-discord", SourcePortId = "out-0", TargetNodeId = "mix-stream", TargetPortId = "in-0", Volume = 0.8f },
                new LinkPresetDto { Id = "l4", SourceNodeId = "in-mic", SourcePortId = "out-0", TargetNodeId = "mix-phones", TargetPortId = "in-0", Volume = 0.5f, IsMuted = true },
                new LinkPresetDto { Id = "l5", SourceNodeId = "in-game", SourcePortId = "out-0", TargetNodeId = "mix-phones", TargetPortId = "in-0", Volume = 0.9f },
                new LinkPresetDto { Id = "l6", SourceNodeId = "mix-stream", SourcePortId = "out-0", TargetNodeId = "out-obs", TargetPortId = "in-0", Volume = 1.0f },
                new LinkPresetDto { Id = "l7", SourceNodeId = "mix-phones", SourcePortId = "out-0", TargetNodeId = "out-phones", TargetPortId = "in-0", Volume = 1.0f }
            ]
        };

        // Roundtrip 1: DTO1 -> JSON1
        string json1 = PresetSerializer.Serialize(original);

        // Roundtrip 2: JSON1 -> DTO2
        var dto2 = PresetSerializer.Deserialize(json1);

        // Roundtrip 3: DTO2 -> JSON2
        string json2 = PresetSerializer.Serialize(dto2);

        // Assert idempotent roundtrip: JSON1 == JSON2
        Assert.Equal(json1, json2);

        // Assert sub-pixel coordinates preserved exactly
        Assert.Equal(120.456, dto2.Nodes[0].Position.X);
        Assert.Equal(80.789, dto2.Nodes[0].Position.Y);

        // Assert link volume and muted states preserved exactly
        Assert.Equal(0.5f, dto2.Links[3].Volume);
        Assert.True(dto2.Links[3].IsMuted);
    }
}
