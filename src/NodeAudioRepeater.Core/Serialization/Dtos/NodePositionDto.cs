namespace NodeAudioRepeater.Core.Serialization.Dtos;

public sealed record NodePositionDto
{
    public double X { get; init; }
    public double Y { get; init; }

    public NodePositionDto() { }

    public NodePositionDto(double x, double y)
    {
        X = x;
        Y = y;
    }
}
