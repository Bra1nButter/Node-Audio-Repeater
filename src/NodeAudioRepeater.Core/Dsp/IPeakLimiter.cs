using System;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Real-time zero-latency soft-knee peak limiter and dynamic range protection stage.
/// </summary>
public interface IPeakLimiter
{
    /// <summary>
    /// Linear knee threshold above which soft saturation begins (default: 0.8f / -1.94 dB).
    /// </summary>
    float Threshold { get; set; }

    /// <summary>
    /// Knee threshold in decibels [-20.0 dB to 0.0 dB].
    /// </summary>
    float ThresholdDecibels { get; set; }

    /// <summary>
    /// When true, applies identical gain attenuation across all channels to preserve stereo/surround imaging.
    /// </summary>
    bool IsStereoLinked { get; set; }

    /// <summary>
    /// Sticky flag indicating whether any sample exceeded the linear threshold since the last reset.
    /// </summary>
    bool HasClipped { get; }

    /// <summary>
    /// Clears the sticky clip flag.
    /// </summary>
    void ResetClip();

    /// <summary>
    /// Limits an interleaved multi-channel Float32 buffer in-place without heap allocations.
    /// </summary>
    void Process(Span<float> buffer, int frameCount, int channelCount);
}
