using System;

namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Configuration for an audio stream endpoint.
/// </summary>
public sealed record AudioStreamConfig
{
    public int BufferFrameSize { get; init; }
    public bool ExclusiveMode { get; init; }
    public int TargetSampleRate { get; init; }
    public int TargetBitDepth { get; init; }
    public int TargetChannels { get; init; }
    public bool EnableMmcss { get; init; } = true;
    public bool AutoFallbackToShared { get; init; } = true;

    public double LatencyMilliseconds => (double)BufferFrameSize / TargetSampleRate * 1000.0;

    public AudioFormat TargetFormat => new(
        TargetSampleRate,
        TargetBitDepth,
        TargetChannels,
        TargetBitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm);

    public AudioStreamConfig(
        int bufferFrameSize,
        bool exclusiveMode,
        int targetSampleRate,
        int targetBitDepth,
        int targetChannels,
        bool enableMmcss = true,
        bool autoFallbackToShared = true)
    {
        BufferFrameSize = bufferFrameSize;
        ExclusiveMode = exclusiveMode;
        TargetSampleRate = targetSampleRate;
        TargetBitDepth = targetBitDepth;
        TargetChannels = targetChannels;
        EnableMmcss = enableMmcss;
        AutoFallbackToShared = autoFallbackToShared;

        Validate();
    }

    public void Validate()
    {
        if (BufferFrameSize < 16 || BufferFrameSize > 8192)
            throw new ArgumentOutOfRangeException(nameof(BufferFrameSize), BufferFrameSize, "BufferFrameSize must be between 16 and 8192 frames.");
        if (TargetSampleRate < 8000 || TargetSampleRate > 384000)
            throw new ArgumentOutOfRangeException(nameof(TargetSampleRate), TargetSampleRate, "TargetSampleRate must be between 8000 and 384000 Hz.");
        if (TargetBitDepth != 16 && TargetBitDepth != 24 && TargetBitDepth != 32)
            throw new ArgumentOutOfRangeException(nameof(TargetBitDepth), TargetBitDepth, "TargetBitDepth must be 16, 24, or 32.");
        if (TargetChannels < 1 || TargetChannels > 32)
            throw new ArgumentOutOfRangeException(nameof(TargetChannels), TargetChannels, "TargetChannels must be between 1 and 32.");
    }

    public static AudioStreamConfig UltraLowLatency(int sampleRate = 48000, int channels = 2, int bufferFrames = 64) =>
        new(bufferFrames, exclusiveMode: true, sampleRate, 32, channels);

    public static AudioStreamConfig Standard(int sampleRate = 48000, int channels = 2, int bufferFrames = 256) =>
        new(bufferFrames, exclusiveMode: false, sampleRate, 32, channels);
}
