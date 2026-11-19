namespace NodeAudioRepeater.Core.Serialization.Dtos;

public sealed record EngineSettingsDto
{
    public float MasterVolume { get; init; } = 1.0f;
    public int DefaultLatency { get; init; } = 128;
    public bool AutoBufferMode { get; init; }
    public bool IsEngineRunning { get; init; } = true;
    public int MasterSampleRate { get; init; } = 48000;
    public bool EnableMmcss { get; init; } = true;
}