namespace NodeAudioRepeater.Core.Dsp;

public enum WatermarkRole
{
    ResamplerProducesIntoBuffer,
    ResamplerConsumesFromBuffer
}

public sealed record WatermarkConfig(
    int BufferCapacityFrames,
    double NominalRatio,
    float TargetFillRatio = 0.5f,
    float Kp = 2.5e-5f,
    float Ki = 2.5e-6f,
    float MaxAdjustmentPpm = 50.0f,
    float FilterTimeConstantSeconds = 0.5f,
    WatermarkRole Role = WatermarkRole.ResamplerProducesIntoBuffer);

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

public interface IWatermarkController
{
    float TargetFillRatio { get; }
    float CurrentFillRatio { get; }
    float FilteredFillRatio { get; }
    float RatioAdjustmentPpm { get; }
    double EffectiveRatio { get; }

    double Update(int currentFrames, float deltaSeconds);
    void Reset();
    WatermarkMetrics GetMetrics();
}