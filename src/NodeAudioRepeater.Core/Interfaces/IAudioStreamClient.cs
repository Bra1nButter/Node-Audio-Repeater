using System;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Interfaces;

/// <summary>
/// Real-time audio callback.
/// For Capture: buffer contains input audio frames ready to be read.
/// For Render: buffer is the destination slice ready to be filled.
/// Zero GC allocations: buffer is a pre-allocated stack/pinned span.
/// </summary>
public delegate void AudioCallback(Span<float> buffer, int frameCount, int channelCount);

/// <summary>
/// Low-latency real-time streaming client interface for an audio endpoint.
/// </summary>
public interface IAudioStreamClient : IDisposable
{
    /// <summary>
    /// Target hardware endpoint device information.
    /// </summary>
    AudioDeviceInfo Device { get; }

    /// <summary>
    /// Stream configuration (buffer size, mode, format, MMCSS).
    /// </summary>
    AudioStreamConfig Config { get; }

    /// <summary>
    /// Indicates whether the audio pump is actively running.
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// Actual negotiated buffer size in frames (may differ due to hardware alignment).
    /// </summary>
    int ActualBufferFrameSize { get; }

    /// <summary>
    /// Actual hardware latency in milliseconds based on actual buffer frame size and sample rate.
    /// </summary>
    double ActualLatencyMilliseconds { get; }

    /// <summary>
    /// Starts the real-time audio pump delivering/receiving samples via callback.
    /// </summary>
    void Start(AudioCallback callback);

    /// <summary>
    /// Stops the real-time audio pump.
    /// </summary>
    void Stop();

    /// <summary>
    /// Fired when an unhandled stream error occurs on the audio worker thread.
    /// </summary>
    event EventHandler<Exception>? StreamErrorOccurred;

    /// <summary>
    /// Fired when the underlying audio endpoint is invalidated (e.g., unplugged or reconfigured).
    /// </summary>
    event EventHandler? DeviceInvalidated;
}
