using System;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Interfaces;

public delegate void AudioCallback(Span<float> buffer, int frameCount, int channelCount);

public interface IAudioStreamClient : IDisposable
{
    AudioDeviceInfo Device { get; }
    AudioStreamConfig Config { get; }
    bool IsRunning { get; }
    int ActualBufferFrameSize { get; }
    double ActualLatencyMilliseconds { get; }

    void Start(AudioCallback callback);
    void Stop();

    event EventHandler<Exception>? StreamErrorOccurred;
    event EventHandler? DeviceInvalidated;
}