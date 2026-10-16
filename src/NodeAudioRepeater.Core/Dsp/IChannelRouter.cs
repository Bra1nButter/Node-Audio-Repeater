using System;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Contract for multi-channel audio matrix router and downmixer/upmixer.
/// </summary>
public interface IChannelRouter
{
    int InputChannels { get; }
    int OutputChannels { get; }
    ReadOnlySpan<float> GetMatrix();

    /// <summary>
    /// Processes interleaved audio frames through the channel matrix.
    /// </summary>
    void Process(ReadOnlySpan<float> input, Span<float> output, int frameCount);
}
