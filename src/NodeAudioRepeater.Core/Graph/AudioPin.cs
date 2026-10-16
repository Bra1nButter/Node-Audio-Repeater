using System;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Graph;

public sealed class AudioPin
{
    public string Id { get; }
    public string NodeId { get; }
    public string Name { get; set; }
    public PortDirection Direction { get; }
    public int Channels { get; set; }
    public AudioFormat? Format { get; set; }
    public bool AllowMultipleConnections { get; }

    public bool IsInput => Direction == PortDirection.Input;
    public bool IsOutput => Direction == PortDirection.Output;

    public AudioPin(
        string id,
        string nodeId,
        string name,
        PortDirection direction,
        int channels = 2,
        AudioFormat? format = null,
        bool allowMultipleConnections = true)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Direction = direction;
        Channels = channels > 0 ? channels : throw new ArgumentOutOfRangeException(nameof(channels));
        Format = format;
        AllowMultipleConnections = allowMultipleConnections;
    }

    public override string ToString() => $"{NodeId}:{Id} ({Direction}, {Channels}ch)";
}
