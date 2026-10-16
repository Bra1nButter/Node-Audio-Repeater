using System;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Closed-loop PI watermark regulator tracking buffer fill level with low-pass filtering,
/// anti-windup clamping, and +-50 ppm adaptive ratio fine-tuning.
/// </summary>
public sealed class WatermarkController : IWatermarkController
{
    private readonly WatermarkConfig _config;
    private readonly float _maxAdjustmentRatio; // e.g. 50e-6
    private float _filteredFrames;
    private float _integrator;
    private float _lastPpm;
    private double _effectiveRatio;
    private long _underruns;
    private long _overruns;

    public float TargetFillRatio => _config.TargetFillRatio;
    public float CurrentFillRatio { get; private set; }
    public float FilteredFillRatio => _filteredFrames / _config.BufferCapacityFrames;
    public float RatioAdjustmentPpm => _lastPpm;
    public double EffectiveRatio => _effectiveRatio;

    public WatermarkController(WatermarkConfig config)
    {
        if (config.BufferCapacityFrames <= 0)
            throw new ArgumentOutOfRangeException(nameof(config.BufferCapacityFrames), "Buffer capacity must be positive.");
        if (config.NominalRatio <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(config.NominalRatio), "Nominal ratio must be positive.");
        if (config.TargetFillRatio <= 0.0f || config.TargetFillRatio >= 1.0f)
            throw new ArgumentOutOfRangeException(nameof(config.TargetFillRatio), "Target fill ratio must be in (0.0, 1.0).");

        _config = config;
        _maxAdjustmentRatio = config.MaxAdjustmentPpm * 1e-6f;
        Reset();
    }

    public void Reset()
    {
        _filteredFrames = _config.BufferCapacityFrames * _config.TargetFillRatio;
        CurrentFillRatio = _config.TargetFillRatio;
        _integrator = 0f;
        _lastPpm = 0f;
        _effectiveRatio = _config.NominalRatio;
        _underruns = 0;
        _overruns = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public double Update(int currentFrames, float deltaSeconds)
    {
        if (currentFrames <= 0) _underruns++;
        if (currentFrames >= _config.BufferCapacityFrames) _overruns++;

        CurrentFillRatio = (float)currentFrames / _config.BufferCapacityFrames;

        if (deltaSeconds <= 0f)
            return _effectiveRatio;

        // Exponential smoothing of buffer level
        float alpha = deltaSeconds / (_config.FilterTimeConstantSeconds + deltaSeconds);
        _filteredFrames = (1f - alpha) * _filteredFrames + alpha * currentFrames;

        float targetFrames = _config.BufferCapacityFrames * _config.TargetFillRatio;
        float error = (_filteredFrames - targetFrames) / targetFrames; // normalized error [-1, 1]

        // Direction adjustment based on role:
        // When ResamplerProducesIntoBuffer: e > 0 (too full) -> increase ratio (produce fewer frames) -> positive
        // When ResamplerConsumesFromBuffer: e > 0 (too full) -> increase ratio (consume more frames) -> positive
        // Both roles with ratio = Fin/Fout increase ratio to drain buffer
        float dir = _config.Role == WatermarkRole.ResamplerProducesIntoBuffer ? 1f : 1f;
        float signedError = error * dir;

        // Proportional term
        float pTerm = _config.Kp * signedError;

        // Integral term with anti-windup clamping:
        // Allow integration if adjustment is within bounds, or if error is driving it out of saturation
        float candidateIntegrator = _integrator + signedError * deltaSeconds;
        float candidateAdjustment = pTerm + _config.Ki * candidateIntegrator;

        bool saturatedHigh = candidateAdjustment >= _maxAdjustmentRatio;
        bool saturatedLow = candidateAdjustment <= -_maxAdjustmentRatio;

        if ((!saturatedHigh && !saturatedLow) ||
            (saturatedHigh && signedError < 0f) ||
            (saturatedLow && signedError > 0f))
        {
            _integrator = candidateIntegrator;
        }

        // Clamp adjustment strictly to [-MaxAdjustment, +MaxAdjustment]
        float deltaRatio = Math.Clamp(pTerm + _config.Ki * _integrator, -_maxAdjustmentRatio, _maxAdjustmentRatio);

        _lastPpm = deltaRatio * 1e6f;
        _effectiveRatio = _config.NominalRatio * (1.0 + deltaRatio);
        return _effectiveRatio;
    }

    public WatermarkMetrics GetMetrics()
    {
        float targetFrames = _config.BufferCapacityFrames * _config.TargetFillRatio;
        float error = targetFrames > 0f ? (_filteredFrames - targetFrames) / targetFrames : 0f;
        return new WatermarkMetrics(
            _config.BufferCapacityFrames,
            (int)_filteredFrames,
            FilteredFillRatio,
            TargetFillRatio,
            error,
            _lastPpm,
            _effectiveRatio,
            _underruns,
            _overruns);
    }
}
