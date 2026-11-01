using System;

namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Immutable representation of an uncompressed digital audio stream format.
/// </summary>
public sealed record AudioFormat
{
    public int SampleRate { get; init; }
    public int BitDepth { get; init; }
    public int Channels { get; init; }
    public AudioEncoding Encoding { get; init; }
    public Guid? SubFormat { get; init; }
    public uint ChannelMask { get; init; }

    public int BytesPerSample => BitDepth / 8;
    public int BytesPerFrame => BytesPerSample * Channels;
    public int FrameSizeInBytes => BytesPerFrame;
    public int AverageBytesPerSecond => SampleRate * BytesPerFrame;
    public int BytesPerSecond => AverageBytesPerSecond;

    public bool IsFloat => Encoding == AudioEncoding.IeeeFloat ||
                           (Encoding == AudioEncoding.Extensible && SubFormat == AudioSubFormats.IeeeFloat) ||
                           (BitDepth == 32 && Encoding != AudioEncoding.Pcm && SubFormat != AudioSubFormats.Pcm);

    public AudioFormat(
        int sampleRate,
        int bitDepth,
        int channels,
        AudioEncoding encoding = AudioEncoding.IeeeFloat,
        Guid? subFormat = null,
        uint channelMask = 0)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
        if (channels <= 0)
            throw new ArgumentOutOfRangeException(nameof(channels), channels, "Channels must be greater than zero.");
        if (bitDepth != 16 && bitDepth != 24 && bitDepth != 32)
            throw new ArgumentOutOfRangeException(nameof(bitDepth), bitDepth, "Supported bit depths are 16, 24, or 32.");

        SampleRate = sampleRate;
        BitDepth = bitDepth;
        Channels = channels;
        Encoding = encoding;
        SubFormat = subFormat ?? (encoding == AudioEncoding.Pcm || bitDepth != 32 ? AudioSubFormats.Pcm : AudioSubFormats.IeeeFloat);
        ChannelMask = channelMask != 0 ? channelMask : GetDefaultChannelMask(channels);
    }

    private static uint GetDefaultChannelMask(int channels) => channels switch
    {
        1 => 0x4,        // SPEAKER_FRONT_CENTER
        2 => 0x3,        // SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT
        4 => 0x33,       // Front L/R + Back L/R
        6 => 0x3F,       // 5.1 Surround
        8 => 0x63F,      // 7.1 Surround
        _ => 0
    };

    public static AudioFormat Canonical(int sampleRate = 48000, int channels = 2) =>
        new(sampleRate, 32, channels, AudioEncoding.IeeeFloat, AudioSubFormats.IeeeFloat);

    public static AudioFormat Pcm16(int sampleRate = 48000, int channels = 2) =>
        new(sampleRate, 16, channels, AudioEncoding.Pcm, AudioSubFormats.Pcm);

    public static AudioFormat Pcm24(int sampleRate = 48000, int channels = 2) =>
        new(sampleRate, 24, channels, AudioEncoding.Pcm, AudioSubFormats.Pcm);

    public static AudioFormat Float32(int sampleRate = 48000, int channels = 2) =>
        new(sampleRate, 32, channels, AudioEncoding.IeeeFloat, AudioSubFormats.IeeeFloat);

    public static AudioFormat StandardStereo48k => Canonical(48000, 2);
    public static AudioFormat StandardStereo44k => Canonical(44100, 2);

    public override string ToString() =>
        $"{SampleRate} Hz, {BitDepth}-bit {(IsFloat ? "Float" : "PCM")}, {Channels} ch";
}