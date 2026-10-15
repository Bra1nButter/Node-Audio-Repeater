using System;

namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Audio sample encoding format.
/// </summary>
public enum AudioEncoding : ushort
{
    Pcm = 1,
    IeeeFloat = 3,
    Extensible = 0xFFFE
}

/// <summary>
/// Standard GUID identifiers for extensible audio formats.
/// </summary>
public static class AudioSubFormats
{
    public static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");
    public static readonly Guid IeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");
}
