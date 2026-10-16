using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Deterministic format negotiator resolving Manual, AutoWorstSource, and AutoBestSource configurations.
/// </summary>
public sealed class QualityModeResolver : IQualityModeResolver
{
    private static readonly AudioFormat DefaultFallback = AudioFormat.Canonical(48000, 2);

    public AudioFormat Resolve(
        QualityMode mode,
        IReadOnlyList<AudioFormat> sourceFormats,
        AudioFormat? manualFormat = null)
    {
        return mode switch
        {
            QualityMode.Manual => manualFormat ?? DefaultFallback,
            QualityMode.AutoWorstSource => ResolveWorst(sourceFormats, manualFormat),
            QualityMode.AutoBestSource => ResolveBest(sourceFormats, manualFormat),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported QualityMode.")
        };
    }

    private static AudioFormat ResolveWorst(IReadOnlyList<AudioFormat> sources, AudioFormat? fallback)
    {
        if (sources == null || sources.Count == 0)
            return fallback ?? DefaultFallback;

        int minSampleRate = int.MaxValue;
        int minBitDepth = int.MaxValue;
        int minChannels = int.MaxValue;

        for (int i = 0; i < sources.Count; i++)
        {
            var src = sources[i];
            if (src.SampleRate < minSampleRate) minSampleRate = src.SampleRate;
            if (src.BitDepth < minBitDepth) minBitDepth = src.BitDepth;
            if (src.Channels < minChannels) minChannels = src.Channels;
        }

        var encoding = minBitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
        var subFormat = minBitDepth == 32 ? AudioSubFormats.IeeeFloat : AudioSubFormats.Pcm;

        return new AudioFormat(minSampleRate, minBitDepth, minChannels, encoding, subFormat);
    }

    private static AudioFormat ResolveBest(IReadOnlyList<AudioFormat> sources, AudioFormat? fallback)
    {
        if (sources == null || sources.Count == 0)
            return fallback ?? DefaultFallback;

        int maxSampleRate = int.MinValue;
        int maxBitDepth = int.MinValue;
        int maxChannels = int.MinValue;

        for (int i = 0; i < sources.Count; i++)
        {
            var src = sources[i];
            if (src.SampleRate > maxSampleRate) maxSampleRate = src.SampleRate;
            if (src.BitDepth > maxBitDepth) maxBitDepth = src.BitDepth;
            if (src.Channels > maxChannels) maxChannels = src.Channels;
        }

        var encoding = maxBitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
        var subFormat = maxBitDepth == 32 ? AudioSubFormats.IeeeFloat : AudioSubFormats.Pcm;

        return new AudioFormat(maxSampleRate, maxBitDepth, maxChannels, encoding, subFormat);
    }
}
