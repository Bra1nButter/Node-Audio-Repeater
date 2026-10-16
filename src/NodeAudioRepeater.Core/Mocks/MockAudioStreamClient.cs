using System;
using System.Threading;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Mocks;

/// <summary>
/// Deterministic mock audio streaming client for automated unit and scenario tests.
/// Thread-safe under concurrent Start/Stop/SimulateBufferCycle invocations.
/// </summary>
public sealed class MockAudioStreamClient : IAudioStreamClient
{
    private readonly AudioDeviceInfo _device;
    private readonly AudioStreamConfig _config;
    private readonly int _actualBufferFrameSize;
    private readonly float[] _buffer;
    private readonly object _syncLock = new();

    private AudioCallback? _callback;
    private volatile bool _isRunning;
    private bool _disposed;
    private long _totalFramesProcessed;
    private int _callbackCount;
    private double _phase;

    public AudioDeviceInfo Device => _device;
    public AudioStreamConfig Config => _config;
    public bool IsRunning => _isRunning;
    public int ActualBufferFrameSize => _actualBufferFrameSize;
    public double ActualLatencyMilliseconds => (double)_actualBufferFrameSize / _config.TargetSampleRate * 1000.0;
    public long TotalFramesProcessed => _totalFramesProcessed;
    public int CallbackCount => _callbackCount;

    public event EventHandler<Exception>? StreamErrorOccurred;
    public event EventHandler? DeviceInvalidated;

    public MockAudioStreamClient(
        AudioDeviceInfo device,
        AudioStreamConfig config,
        int? simulatedAlignedBufferSize = null)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _actualBufferFrameSize = simulatedAlignedBufferSize ?? config.BufferFrameSize;
        _buffer = new float[_actualBufferFrameSize * config.TargetChannels];
    }

    public void Start(AudioCallback callback)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(callback);

        lock (_syncLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_isRunning)
                throw new InvalidOperationException("Stream is already running.");

            _callback = callback;
            _isRunning = true;
        }
    }

    public void Stop()
    {
        lock (_syncLock)
        {
            _isRunning = false;
            _callback = null;
        }
    }

    /// <summary>
    /// Manually simulates a single buffer pump cycle for deterministic testing.
    /// Thread-safe against concurrent calls to Stop() and Start().
    /// </summary>
    public void SimulateBufferCycle(float frequency = 440.0f)
    {
        lock (_syncLock)
        {
            var cb = _callback;
            if (!_isRunning || cb == null)
                throw new InvalidOperationException("Stream is not running.");

            int channels = _config.TargetChannels;
            int frameCount = _actualBufferFrameSize;
            Span<float> span = _buffer.AsSpan(0, frameCount * channels);

            if (_device.IsCapture)
            {
                // Synthesize deterministic sine wave
                double phaseIncrement = 2.0 * Math.PI * frequency / _config.TargetSampleRate;
                int idx = 0;
                for (int f = 0; f < frameCount; f++)
                {
                    float sample = (float)Math.Sin(_phase);
                    _phase += phaseIncrement;
                    if (_phase > 2.0 * Math.PI) _phase -= 2.0 * Math.PI;

                    for (int c = 0; c < channels; c++)
                    {
                        span[idx++] = sample;
                    }
                }
            }
            else
            {
                span.Clear();
            }

            if (cb != null)
            {
                cb.Invoke(span, frameCount, channels);
            }

            Interlocked.Add(ref _totalFramesProcessed, frameCount);
            Interlocked.Increment(ref _callbackCount);
        }
    }

    /// <summary>
    /// Simulates hardware invalidation (e.g. unplug event or driver reset).
    /// </summary>
    public void SimulateDeviceInvalidation()
    {
        lock (_syncLock)
        {
            _isRunning = false;
            _callback = null;
        }
        DeviceInvalidated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Simulates an unhandled hardware or streaming error.
    /// </summary>
    public void SimulateStreamError(Exception ex)
    {
        lock (_syncLock)
        {
            _isRunning = false;
            _callback = null;
        }
        StreamErrorOccurred?.Invoke(this, ex);
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (!_disposed)
            {
                Stop();
                _disposed = true;
            }
        }
    }
}
