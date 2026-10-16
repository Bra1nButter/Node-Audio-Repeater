using System;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Configuration parameters for polyphase Kaiser-windowed sinc resampler.
/// </summary>
public sealed record ResamplerConfig(
    int SourceSampleRate,
    int TargetSampleRate,
    int Channels,
    int Phases = 64,
    int TapsPerPhase = 32,
    float KaiserBeta = 10.5f,
    float CutoffRatio = 0.92f,
    bool EnableInterPhaseInterpolation = true);

/// <summary>
/// High-fidelity polyphase Kaiser-windowed sinc resampler supporting arbitrary and dynamic ratios.
/// </summary>
public interface ISincResampler : IDisposable
{
    int SourceSampleRate { get; }
    int TargetSampleRate { get; }
    int Channels { get; }
    double NominalRatio { get; }
    double CurrentRatio { get; set; }

    /// <summary>
    /// Resamples interleaved multi-channel audio spans.
    /// </summary>
    /// <param name="input">Interleaved input audio frames.</param>
    /// <param name="output">Destination span for interleaved resampled output frames.</param>
    /// <param name="framesConsumed">Actual input frames consumed.</param>
    /// <param name="framesProduced">Actual output frames written.</param>
    void ProcessInterleaved(
        ReadOnlySpan<float> input,
        Span<float> output,
        out int framesConsumed,
        out int framesProduced);

    /// <summary>
    /// Resamples planar channel audio buffers.
    /// </summary>
    void ProcessPlanar(
        float[][] inputChannels,
        int inputOffset,
        int inputFrames,
        float[][] outputChannels,
        int outputOffset,
        int outputCapacity,
        out int framesConsumed,
        out int framesProduced);

    /// <summary>
    /// Resets internal history buffers and phase accumulator to initial state.
    /// </summary>
    void Reset();
}
