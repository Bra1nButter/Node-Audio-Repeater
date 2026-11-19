using System.Collections.Generic;

namespace NodeAudioRepeater.Core.Serialization.Dtos;

public sealed record NodePresetDto
{
    public string Id { get; init; } = string.Empty;
    public NodeTypeDto Type { get; init; } = NodeTypeDto.Mixer;
    public string Name { get; init; } = string.Empty;
    public string? AdapterName { get; init; }
    public NodePositionDto Position { get; init; } = new(0, 0);
    public string? DeviceId { get; init; }
    public string? DeviceRole { get; init; }
    public AudioFormatDto Format { get; init; } = new();
    public int BufferSize { get; init; } = 128;
    public NodeBufferModeDto? BufferMode { get; init; }
    public bool ExclusiveMode { get; init; }
    public QualityModeDto QualityMode { get; init; } = QualityModeDto.Manual;
    public bool EnableLimiter { get; init; } = true;
    public bool EnableKeepAlive { get; init; }
    public float Volume { get; init; } = 1.0f;
    public bool IsMuted { get; init; }
    public List<PortDto> Ports { get; init; } = [];
}