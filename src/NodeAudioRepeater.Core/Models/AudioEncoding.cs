using System;

namespace NodeAudioRepeater.Core.Models;

public enum AudioEncoding : ushort
{
    Pcm = 1,
    IeeeFloat = 3,
    Extensible = 0xFFFE
}

public static class AudioSubFormats
{
    public static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");
    public static readonly Guid IeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");
}