namespace NodeAudioRepeater.Core.Serialization.Dtos;

public sealed record LinkPresetDto
{
    public string Id { get; init; } = string.Empty;
    public string SourceNodeId { get; init; } = string.Empty;
    public string SourcePortId { get; init; } = string.Empty;
    public string TargetNodeId { get; init; } = string.Empty;
    public string TargetPortId { get; init; } = string.Empty;
    public float Volume { get; init; } = 1.0f;
    public bool IsMuted { get; init; }
    public float[][]? ChannelMatrix { get; init; }
}
