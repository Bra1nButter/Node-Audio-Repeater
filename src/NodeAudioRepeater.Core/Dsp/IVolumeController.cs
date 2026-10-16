using System;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Per-route real-time audio volume controller providing anti-click linear interpolation
/// and smooth raised-cosine mute/unmute envelopes.
/// </summary>
public interface IVolumeController
{
    /// <summary>
    /// Target fader gain in linear amplitude [0.0, 2.0] (+6.02 dB max).
    /// </summary>
    float Gain { get; set; }

    /// <summary>
    /// Target fader gain in decibels [-96.0 dB to +6.02 dB].
    /// </summary>
    float GainDecibels { get; set; }

    /// <summary>
    /// Current instantaneous fader gain applied to the latest audio frame.
    /// </summary>
    float CurrentGain { get; }

    /// <summary>
    /// Gets or sets whether the route is muted.
    /// </summary>
    bool IsMuted { get; set; }

    /// <summary>
    /// True if the mute envelope has completely decayed to silence.
    /// </summary>
    bool IsFullyMuted { get; }

    /// <summary>
    /// Stream sample rate in Hertz (e.g. 44100, 48000, 96000).
    /// </summary>
    int SampleRate { get; set; }

    /// <summary>
    /// Duration of the smooth mute/unmute raised-cosine transition in milliseconds (default: 5.0ms).
    /// </summary>
    float MuteEnvelopeDurationMs { get; set; }

    /// <summary>
    /// Processes an interleaved multi-channel Float32 buffer in-place with anti-click gain smoothing.
    /// </summary>
    void Process(Span<float> buffer, int frameCount, int channelCount);

    /// <summary>
    /// Resets instantaneous state without audio ramping.
    /// </summary>
    void Reset(float initialGain = 1.0f, bool muted = false);
}
