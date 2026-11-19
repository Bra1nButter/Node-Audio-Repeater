namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Hardware/driver period boundaries reported by Windows Core Audio (IAudioClient / IAudioClient3).
/// </summary>
public sealed record AudioDevicePeriodCapabilities(
    int MinPeriodFrames,
    int MaxPeriodFrames,
    int FundamentalPeriodFrames,
    int DefaultPeriodFrames,
    bool SupportsAudioClient3);