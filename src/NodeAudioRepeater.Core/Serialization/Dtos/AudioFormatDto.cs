using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Serialization.Dtos;

public sealed record AudioFormatDto
{
    public int SampleRate { get; init; } = 48000;
    public int BitDepth { get; init; } = 32;
    public int Channels { get; init; } = 2;
    public AudioEncodingDto Encoding { get; init; } = AudioEncodingDto.IeeeFloat;
    public uint ChannelMask { get; init; }

    public AudioFormat ToAudioFormat() => new(
        SampleRate,
        BitDepth,
        Channels,
        Encoding switch
        {
            AudioEncodingDto.Pcm => AudioEncoding.Pcm,
            AudioEncodingDto.IeeeFloat => AudioEncoding.IeeeFloat,
            AudioEncodingDto.Extensible => AudioEncoding.Extensible,
            _ => AudioEncoding.IeeeFloat
        },
        channelMask: ChannelMask
    );

    public static AudioFormatDto FromAudioFormat(AudioFormat format) => new()
    {
        SampleRate = format.SampleRate,
        BitDepth = format.BitDepth,
        Channels = format.Channels,
        Encoding = format.Encoding switch
        {
            AudioEncoding.Pcm => AudioEncodingDto.Pcm,
            AudioEncoding.IeeeFloat => AudioEncodingDto.IeeeFloat,
            AudioEncoding.Extensible => AudioEncodingDto.Extensible,
            _ => AudioEncodingDto.IeeeFloat
        },
        ChannelMask = format.ChannelMask
    };
}
