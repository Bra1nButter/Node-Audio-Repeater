using System;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Per-route real-time audio volume controller providing anti-click linear interpolation
/// and smooth raised-cosine mute/unmute envelopes.
/// </summary>
public interface IVolumeController
{
    float Gain { get; set; }
    float GainDecibels { get; set; }
    float CurrentGain { get; }
    bool IsMuted { get; set; }
    bool IsFullyMuted { get; }
    int SampleRate { get; set; }
    float MuteEnvelopeDurationMs { get; set; }

    void Process(Span<float> buffer, int frameCount, int channelCount);
    void Reset(float initialGain = 1.0f, bool muted = false);
}