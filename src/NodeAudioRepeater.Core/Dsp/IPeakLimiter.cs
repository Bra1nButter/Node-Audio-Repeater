using System;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Real-time zero-latency soft-knee peak limiter and dynamic range protection stage.
/// </summary>
public interface IPeakLimiter
{
    float Threshold { get; set; }
    float ThresholdDecibels { get; set; }
    bool IsStereoLinked { get; set; }
    bool HasClipped { get; }

    void ResetClip();
    void Process(Span<float> buffer, int frameCount, int channelCount);
}