using System;

namespace NodeAudioRepeater.Core.Graph;

public sealed class RouteLink
{
    private float _volume = 1.0f;

    public string Id { get; }
    public string SourceNodeId { get; }
    public string SourcePortId { get; }
    public string TargetNodeId { get; }
    public string TargetPortId { get; }

    public string? Label { get; set; }
    public bool IsMuted { get; set; }

    public float Volume
    {
        get => _volume;
        set
        {
            if (float.IsNaN(value) || value < 0.0f || value > 2.0f)
                throw new ArgumentOutOfRangeException(nameof(value), value, "Route link volume fader must be within [0.0, 2.0] (+6.02 dB max).");
            _volume = value;
        }
    }

    public float VolumeDecibels => _volume > 0.00001f ? 20.0f * MathF.Log10(_volume) : -96.0f;

    public RouteConversionMetadata? ConversionMetadata { get; set; }

    public RouteLink(
        string id,
        string sourceNodeId,
        string sourcePortId,
        string targetNodeId,
        string targetPortId,
        float volume = 1.0f,
        bool isMuted = false,
        string? label = null)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        SourceNodeId = sourceNodeId ?? throw new ArgumentNullException(nameof(sourceNodeId));
        SourcePortId = sourcePortId ?? throw new ArgumentNullException(nameof(sourcePortId));
        TargetNodeId = targetNodeId ?? throw new ArgumentNullException(nameof(targetNodeId));
        TargetPortId = targetPortId ?? throw new ArgumentNullException(nameof(targetPortId));
        Volume = volume;
        IsMuted = isMuted;
        Label = label;
    }

    public override string ToString() => $"{SourceNodeId}:{SourcePortId} -> {TargetNodeId}:{TargetPortId} (Vol: {_volume:F2})";
}