namespace NodeAudioRepeater.Core.Serialization.Dtos;

public sealed record PortDto
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public PortDirectionDto Direction { get; init; } = PortDirectionDto.Output;
    public int Channels { get; init; } = 2;
}
