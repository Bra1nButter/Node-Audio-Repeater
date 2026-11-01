using System;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// High-performance zero-allocation M:N channel matrix router implementing ITU-R BS.775
/// standard downmixing/upmixing and arbitrary user-defined routing matrices.
/// </summary>
public sealed partial class ChannelMatrix : IChannelRouter
{
    private const float SqrtHalf = 0.7071067812f; // -3.0103 dB

    private readonly int _inputChannels;
    private readonly int _outputChannels;
    private readonly float[] _weights; // Row-major: [outputChannel * _inputChannels + inputChannel]
    private readonly bool _isIdentity;
    private readonly MatrixPresetType _presetType;

    public int InputChannels => _inputChannels;
    public int OutputChannels => _outputChannels;
    public bool IsIdentity => _isIdentity;

    private enum MatrixPresetType
    {
        Generic,
        Identity,
        StereoToMono,
        MonoToStereo,
        Surround51ToStereo,
        Surround71ToStereo,
        Surround71To51
    }

    public ChannelMatrix(int inputChannels, int outputChannels, ReadOnlySpan<float> weights)
    {
        if (inputChannels <= 0)
            throw new ArgumentOutOfRangeException(nameof(inputChannels), inputChannels, "Input channels must be positive.");
        if (outputChannels <= 0)
            throw new ArgumentOutOfRangeException(nameof(outputChannels), outputChannels, "Output channels must be positive.");
        if (weights.Length < inputChannels * outputChannels)
            throw new ArgumentException("Weights span must contain at least inputChannels * outputChannels elements.", nameof(weights));

        _inputChannels = inputChannels;
        _outputChannels = outputChannels;
        _weights = weights.Slice(0, inputChannels * outputChannels).ToArray();
        _presetType = DeterminePresetType();
        _isIdentity = _presetType == MatrixPresetType.Identity;
    }

    public ReadOnlySpan<float> GetMatrix() => _weights;

    public float GetWeight(int outputChannel, int inputChannel)
    {
        if (outputChannel < 0 || outputChannel >= _outputChannels)
            throw new ArgumentOutOfRangeException(nameof(outputChannel));
        if (inputChannel < 0 || inputChannel >= _inputChannels)
            throw new ArgumentOutOfRangeException(nameof(inputChannel));
        return _weights[outputChannel * _inputChannels + inputChannel];
    }

    /// <summary>
    /// Core zero-allocation frame processing method.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Process(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        if (frameCount <= 0) return;

        int requiredIn = frameCount * _inputChannels;
        int requiredOut = frameCount * _outputChannels;
        if (input.Length < requiredIn)
            throw new ArgumentException("Input buffer too small.", nameof(input));
        if (output.Length < requiredOut)
            throw new ArgumentException("Output buffer too small.", nameof(output));

        switch (_presetType)
        {
            case MatrixPresetType.Identity:
                input.Slice(0, requiredIn).CopyTo(output);
                return;

            case MatrixPresetType.StereoToMono:
                ProcessStereoToMono(input, output, frameCount);
                return;

            case MatrixPresetType.MonoToStereo:
                ProcessMonoToStereo(input, output, frameCount);
                return;

            case MatrixPresetType.Surround51ToStereo:
                Process51ToStereo(input, output, frameCount);
                return;

            case MatrixPresetType.Surround71ToStereo:
                Process71ToStereo(input, output, frameCount);
                return;

            case MatrixPresetType.Surround71To51:
                Process71To51(input, output, frameCount);
                return;

            default:
                ProcessGeneric(input, output, frameCount);
                return;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ProcessStereoToMono(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        float w0 = _weights[0];
        float w1 = _weights[1];
        int inIdx = 0;
        for (int f = 0; f < frameCount; f++)
        {
            output[f] = input[inIdx] * w0 + input[inIdx + 1] * w1;
            inIdx += 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ProcessMonoToStereo(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        float w0 = _weights[0];
        float w1 = _weights[1];
        int outIdx = 0;
        for (int f = 0; f < frameCount; f++)
        {
            float m = input[f];
            output[outIdx] = m * w0;
            output[outIdx + 1] = m * w1;
            outIdx += 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Process51ToStereo(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        float w00 = _weights[0], w01 = _weights[1], w02 = _weights[2], w03 = _weights[3], w04 = _weights[4], w05 = _weights[5];
        float w10 = _weights[6], w11 = _weights[7], w12 = _weights[8], w13 = _weights[9], w14 = _weights[10], w15 = _weights[11];

        int inIdx = 0;
        int outIdx = 0;
        for (int f = 0; f < frameCount; f++)
        {
            float l = input[inIdx];
            float r = input[inIdx + 1];
            float c = input[inIdx + 2];
            float lfe = input[inIdx + 3];
            float ls = input[inIdx + 4];
            float rs = input[inIdx + 5];

            output[outIdx] = l * w00 + r * w01 + c * w02 + lfe * w03 + ls * w04 + rs * w05;
            output[outIdx + 1] = l * w10 + r * w11 + c * w12 + lfe * w13 + ls * w14 + rs * w15;

            inIdx += 6;
            outIdx += 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Process71ToStereo(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        int inIdx = 0;
        int outIdx = 0;
        for (int f = 0; f < frameCount; f++)
        {
            float outL = 0.0f;
            float outR = 0.0f;
            for (int i = 0; i < 8; i++)
            {
                float sample = input[inIdx + i];
                outL += sample * _weights[i];
                outR += sample * _weights[8 + i];
            }
            output[outIdx] = outL;
            output[outIdx + 1] = outR;

            inIdx += 8;
            outIdx += 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Process71To51(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        int inIdx = 0;
        int outIdx = 0;
        for (int f = 0; f < frameCount; f++)
        {
            for (int r = 0; r < 6; r++)
            {
                float sum = 0f;
                int rowOffset = r * 8;
                for (int c = 0; c < 8; c++)
                {
                    sum += input[inIdx + c] * _weights[rowOffset + c];
                }
                output[outIdx + r] = sum;
            }
            inIdx += 8;
            outIdx += 6;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ProcessGeneric(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        int inChannels = _inputChannels;
        int outChannels = _outputChannels;
        int inIdx = 0;
        int outIdx = 0;

        for (int f = 0; f < frameCount; f++)
        {
            for (int outCh = 0; outCh < outChannels; outCh++)
            {
                float sum = 0.0f;
                int weightOffset = outCh * inChannels;
                for (int inCh = 0; inCh < inChannels; inCh++)
                {
                    sum += input[inIdx + inCh] * _weights[weightOffset + inCh];
                }
                output[outIdx + outCh] = sum;
            }
            inIdx += inChannels;
            outIdx += outChannels;
        }
    }

    private MatrixPresetType DeterminePresetType()
    {
        if (_inputChannels == _outputChannels)
        {
            bool identity = true;
            for (int r = 0; r < _outputChannels; r++)
            {
                for (int c = 0; c < _inputChannels; c++)
                {
                    float expected = (r == c) ? 1.0f : 0.0f;
                    if (Math.Abs(_weights[r * _inputChannels + c] - expected) > 1e-6f)
                    {
                        identity = false;
                        break;
                    }
                }
                if (!identity) break;
            }
            if (identity) return MatrixPresetType.Identity;
        }

        if (_inputChannels == 2 && _outputChannels == 1) return MatrixPresetType.StereoToMono;
        if (_inputChannels == 1 && _outputChannels == 2) return MatrixPresetType.MonoToStereo;
        if (_inputChannels == 6 && _outputChannels == 2) return MatrixPresetType.Surround51ToStereo;
        if (_inputChannels == 8 && _outputChannels == 2) return MatrixPresetType.Surround71ToStereo;
        if (_inputChannels == 8 && _outputChannels == 6) return MatrixPresetType.Surround71To51;

        return MatrixPresetType.Generic;
    }
}