using System;
using NodeAudioRepeater.Core.Dsp;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Resamples audio frames from source sample rate to destination sample rate via ISincResampler.
/// Pre-warms freshly created resamplers proportionally to NominalRatio and bounds fractional remainders
/// so staging lookahead remains stable across all rate ratios (44.1 / 48 / 96 / 192 kHz).
/// </summary>
public sealed class ResampleStep : IGraphExecutionStep
{
    private readonly ISincResampler _resampler;
    private readonly IWatermarkController? _watermarkController;
    private readonly int _inputSlot;
    private readonly int _outputSlot;
    private readonly int _channels;
    private readonly int _targetSampleRate;
    private readonly int _masterSampleRate;
    private readonly float[] _lastOutputSample;
    private double _outFrameRemainder;

    public string StepName { get; }

    public ResampleStep(
        string linkName,
        ISincResampler resampler,
        IWatermarkController? watermarkController,
        int inputSlot,
        int outputSlot,
        int channels,
        int targetSampleRate = 48000,
        int masterSampleRate = 48000,
        bool isFreshResampler = true)
    {
        StepName = $"Resample:{linkName}";
        _resampler = resampler ?? throw new ArgumentNullException(nameof(resampler));
        _watermarkController = watermarkController;
        _inputSlot = inputSlot;
        _outputSlot = outputSlot;
        _channels = Math.Max(1, channels);
        _targetSampleRate = targetSampleRate > 0 ? targetSampleRate : resampler.TargetSampleRate;
        _masterSampleRate = masterSampleRate > 0 ? masterSampleRate : _targetSampleRate;
        _lastOutputSample = new float[_channels];

        if (isFreshResampler)
        {
            int warmupFrames = Math.Max(32, (int)Math.Ceiling(20.0 * Math.Max(1.0, resampler.NominalRatio)));
            float[] warmupIn = new float[warmupFrames * _channels];
            float[] warmupOut = new float[_channels];
            _resampler.ProcessInterleaved(warmupIn, warmupOut, out _, out _);
        }
    }

    public void Execute(GraphExecutionContext context)
    {
        int inFrames = context.GetSlotFrames(_inputSlot);

        int outFrames;
        if (_targetSampleRate == _masterSampleRate)
        {
            outFrames = context.FrameCount;
        }
        else
        {
            double exactOut = context.FrameCount * ((double)_targetSampleRate / _masterSampleRate) + _outFrameRemainder;
            outFrames = Math.Max(1, (int)Math.Round(exactOut));
            _outFrameRemainder = Math.Clamp(exactOut - outFrames, -1.0, 1.0);
        }

        int maxSlotFrames = context.Pool.SlotCapacityFloats / _channels;
        if (inFrames > maxSlotFrames) inFrames = maxSlotFrames;
        if (outFrames > maxSlotFrames) outFrames = maxSlotFrames;

        Span<float> input = context.Pool.GetSlot(_inputSlot, inFrames * _channels);
        Span<float> output = context.Pool.GetSlot(_outputSlot, outFrames * _channels);

        if (_watermarkController != null)
        {
            _resampler.CurrentRatio = _watermarkController.Update(inFrames, context.DeltaTimeSeconds);
        }
        else
        {
            _resampler.CurrentRatio = _resampler.NominalRatio;
        }

        _resampler.ProcessInterleaved(input, output, out _, out int producedFrames);

        if (producedFrames > 0)
        {
            int lastBase = (producedFrames - 1) * _channels;
            for (int ch = 0; ch < _channels; ch++)
            {
                _lastOutputSample[ch] = output[lastBase + ch];
            }
        }

        if (producedFrames < outFrames)
        {
            for (int f = producedFrames; f < outFrames; f++)
            {
                int baseIdx = f * _channels;
                for (int ch = 0; ch < _channels; ch++)
                {
                    output[baseIdx + ch] = _lastOutputSample[ch];
                    _lastOutputSample[ch] *= 0.98f;
                }
            }
        }

        context.SetSlotFrames(_outputSlot, outFrames);
    }
}