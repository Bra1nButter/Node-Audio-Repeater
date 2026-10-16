using NodeAudioRepeater.Core.Dsp;

namespace NodeAudioRepeater.Core.Graph;

public sealed record RouteParameters(
    float Volume = 1.0f,
    bool IsMuted = false,
    ChannelMatrix? CustomChannelMatrix = null,
    string? Label = null);
