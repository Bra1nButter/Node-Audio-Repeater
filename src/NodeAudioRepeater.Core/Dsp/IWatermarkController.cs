using System;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Operational role of the regulated resampler relative to the monitored ring buffer.
/// </summary>
public enum WatermarkRole
{
    /// <summary>
    /// Resampler produces frames into the ring buffer.
    /// When buffer is too full, increasing ratio Fin/Fout decreases production rate to drain buffer.
    /// </summary>
    ResamplerProducesIntoBuffer,

    /// <summary>
    /// Resampler consumes frames from the ring buffer.
    /// When buffer is too full, decreasing ratio Fin/Fout slows down output consumption or drains buffer.
    /// </summary>
    ResamplerConsumesFromBuffer
}

/// <summary>
/// Configuration parameters for closed-loop PI watermark regulator.
/// </summary>
public sealed record WatermarkConfig(
    int BufferCapacityFrames,
    double NominalRatio,
    float TargetFillRatio = 0.5f,
    float Kp = 2.5e-5f,
    float Ki = 2.5e-6f,
    float MaxAdjustmentPpm = 50.0f,
    float FilterTimeConstantSeconds = 0.5f,
    WatermarkRole Role = WatermarkRole.ResamplerProducesIntoBuffer);

/// <summary>
/// Snapshot of watermark regulator metrics for monitoring and diagnostics.
/// </summary>
public readonly record struct WatermarkMetrics(
    int BufferCapacityFrames,
    int CurrentFillFrames,
    float FilteredFillRatio,
    float TargetFillRatio,
    float Error,
    float RatioAdjustmentPpm,
    double EffectiveRatio,
    long UnderrunCount,
    long OverrunCount);

/// <summary>
/// Closed-loop watermark controller regulating intermediate ring buffer levels via resampler micro-tuning.
/// </summary>
public interface IWatermarkController
{
    float TargetFillRatio { get; }
    float CurrentFillRatio { get; }
    float FilteredFillRatio { get; }
    float RatioAdjustmentPpm { get; }
    double EffectiveRatio { get; }

    /// <summary>
    /// Updates the watermark regulator with the observed buffer fill level.
    /// </summary>
    /// <param name="currentFrames">Current number of unread frames in the ring buffer.</param>
    /// <param name="deltaSeconds">Elapsed time since previous update.</param>
    /// <returns>The fine-tuned resampler ratio r(t).</returns>
    double Update(int currentFrames, float deltaSeconds);

    /// <summary>
    /// Resets integrator and filtered metrics.
    /// </summary>
    void Reset();

    /// <summary>
    /// Gets a diagnostic metrics snapshot.
    /// </summary>
    WatermarkMetrics GetMetrics();
}
