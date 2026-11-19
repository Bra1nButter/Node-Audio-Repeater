using System;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Interop;

namespace NodeAudioRepeater.Engine.Wasapi;

/// <summary>
/// Production implementation of IAudioStreamClient managing real-time WASAPI capture and render,
/// dedicated MMCSS Pro Audio threading, event-driven loops, actual hardware period exposure,
/// hardware glitch telemetry (DataDiscontinuity / buffer starvation), and transparent hardware format/rate adaptation.
/// </summary>
public sealed partial class WasapiStreamClient : IAudioStreamClient
{
    private readonly MMDevice _mmDevice;
    private readonly AudioDeviceInfo _device;
    private readonly AudioStreamConfig _config;
    private readonly AudioFormat _streamFormat;
    private readonly object _lifecycleLock = new();

    private WasapiAudioClient? _audioClient;
    private AudioFormat _hardwareFormat;
    private SincResampler? _hwRateAdapter;
    private Thread? _workerThread;
    private AudioCallback? _callback;
    private TimerResolutionScope? _timerScope;

    private readonly AutoResetEvent _bufferReadyEvent = new(false);
    private readonly ManualResetEvent _stopEvent = new(false);
    private readonly WaitHandle[] _waitHandles;

    private float[]? _conversionBuffer;
    private float[]? _channelAdaptBuffer;
    private float[]? _rateAdaptBuffer;
    private double _renderRateRemainder;
    private long _hardwareDiscontinuityCount;
    private volatile float _pageTouchSink;
    private volatile bool _isRunning;
    private bool _disposed;

    public AudioDeviceInfo Device => _device;
    public AudioStreamConfig Config => _config;
    public AudioFormat HardwareFormat => _hardwareFormat;
    public bool IsRunning => _isRunning;
    public int ActualBufferFrameSize => _audioClient?.BufferSize ?? _config.BufferFrameSize;
    public int ActualPeriodFrames => _audioClient?.ActualPeriodFrames ?? _config.BufferFrameSize;
    public double ActualLatencyMilliseconds => (double)ActualBufferFrameSize / _streamFormat.SampleRate * 1000.0;
    public long HardwareDiscontinuityCount => Interlocked.Read(ref _hardwareDiscontinuityCount);

    public event EventHandler<Exception>? StreamErrorOccurred;
    public event EventHandler? DeviceInvalidated;

    public WasapiStreamClient(MMDevice mmDevice, AudioDeviceInfo device, AudioStreamConfig config)
    {
        _mmDevice = mmDevice ?? throw new ArgumentNullException(nameof(mmDevice));
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _streamFormat = config.TargetFormat;
        _hardwareFormat = _streamFormat;

        _waitHandles = new WaitHandle[] { _bufferReadyEvent, _stopEvent };
    }

    public void ResetHardwareDiscontinuityCount() =>
        Interlocked.Exchange(ref _hardwareDiscontinuityCount, 0);

    /// <summary>
    /// Touches one float per 4 KB OS page of active WASAPI conversion/adaptation buffers
    /// so background Working Set trimming does not cause page faults on real-time audio threads.
    /// </summary>
    public void TouchHotPages()
    {
        float acc = 0f;
        acc += TouchBuffer(_conversionBuffer);
        acc += TouchBuffer(_channelAdaptBuffer);
        acc += TouchBuffer(_rateAdaptBuffer);
        _pageTouchSink = acc;
    }

    private static float TouchBuffer(float[]? buf)
    {
        if (buf == null) return 0f;
        float acc = 0f;
        for (int i = 0; i < buf.Length; i += 1024)
        {
            acc += buf[i];
        }
        return acc;
    }

    public void Start(AudioCallback callback)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(callback);

        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_isRunning)
                throw new InvalidOperationException("Audio stream is already running.");

            TeardownAudioClientUnderLock();

            _callback = callback;
            _stopEvent.Reset();
            _bufferReadyEvent.Reset();
            _renderRateRemainder = 0.0;
            Interlocked.Exchange(ref _hardwareDiscontinuityCount, 0);

            WaveFormat waveFormat = ConvertToWaveFormat(_streamFormat, _config.ExclusiveMode);
            _audioClient = new WasapiAudioClient(_mmDevice);
            try
            {
                _audioClient.Initialize(_config, _bufferReadyEvent.SafeWaitHandle.DangerousGetHandle(), waveFormat);
            }
            catch
            {
                TeardownAudioClientUnderLock();
                throw;
            }

            var negotiated = _audioClient.NegotiatedWaveFormat ?? waveFormat;
            var hwEncoding = (negotiated.Encoding == WaveFormatEncoding.IeeeFloat ||
                              (negotiated is WaveFormatExtensible wfe && wfe.SubFormat == AudioSubFormats.IeeeFloat))
                ? AudioEncoding.IeeeFloat
                : AudioEncoding.Pcm;
            int hwBitDepth = negotiated.BitsPerSample is 16 or 24 or 32 ? negotiated.BitsPerSample : 32;
            _hardwareFormat = new AudioFormat(negotiated.SampleRate, hwBitDepth, negotiated.Channels, hwEncoding);

            if (_hardwareFormat.SampleRate != _streamFormat.SampleRate)
            {
                int srcRate = _device.IsCapture ? _hardwareFormat.SampleRate : _streamFormat.SampleRate;
                int dstRate = _device.IsCapture ? _streamFormat.SampleRate : _hardwareFormat.SampleRate;
                int ch = _streamFormat.Channels;
                _hwRateAdapter = new SincResampler(new ResamplerConfig(srcRate, dstRate, ch));

                int warmupFrames = Math.Max(32, (int)Math.Ceiling(20.0 * Math.Max(1.0, _hwRateAdapter.NominalRatio)));
                float[] warmupIn = new float[warmupFrames * ch];
                float[] warmupOut = new float[ch];
                _hwRateAdapter.ProcessInterleaved(warmupIn, warmupOut, out _, out _);
            }

            double rateRatio = Math.Max(1.0,
                Math.Max((double)_streamFormat.SampleRate / _hardwareFormat.SampleRate,
                         (double)_hardwareFormat.SampleRate / _streamFormat.SampleRate));
            int maxFrames = Math.Max((int)Math.Ceiling(Math.Max(_audioClient.BufferSize, _config.BufferFrameSize) * 2 * rateRatio), 8192);
            int maxCh = Math.Max(_streamFormat.Channels, _hardwareFormat.Channels);
            _conversionBuffer = new float[maxFrames * maxCh];
            _channelAdaptBuffer = new float[maxFrames * maxCh];
            _rateAdaptBuffer = _hwRateAdapter != null ? new float[maxFrames * maxCh] : null;

            _timerScope?.Dispose();
            _timerScope = TimerResolutionScope.Acquire();

            _isRunning = true;
            string threadName = $"WASAPI-{(_device.IsCapture ? "Cap" : "Rnd")}-{_device.Name}";
            _workerThread = new Thread(_device.IsCapture ? RunCaptureLoop : RunRenderLoop)
            {
                Name = threadName,
                IsBackground = true,
                Priority = ThreadPriority.Highest
            };
            _workerThread.SetApartmentState(ApartmentState.MTA);
            _workerThread.Start();
        }
    }

    public void Stop()
    {
        Thread? workerToJoin = null;

        lock (_lifecycleLock)
        {
            if (!_isRunning && _audioClient == null && _workerThread == null)
                return;

            _isRunning = false;

            try
            {
                if (!_disposed)
                {
                    _stopEvent.Set();
                }
            }
            catch (ObjectDisposedException) { }

            if (_workerThread != null && _workerThread != Thread.CurrentThread && _workerThread.IsAlive)
            {
                workerToJoin = _workerThread;
            }
            _workerThread = null;

            TeardownAudioClientUnderLock();

            _timerScope?.Dispose();
            _timerScope = null;
        }

        if (workerToJoin != null)
        {
            workerToJoin.Join(1500);
        }
    }

    private void TeardownAudioClientUnderLock()
    {
        if (_hwRateAdapter != null)
        {
            try { _hwRateAdapter.Dispose(); } catch { }
            _hwRateAdapter = null;
        }

        if (_audioClient != null)
        {
            try { _audioClient.Stop(); } catch { }
            try { _audioClient.Dispose(); } catch { }
            _audioClient = null;
        }
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;

            _disposed = true;
        }

        Stop();

        lock (_lifecycleLock)
        {
            try { _bufferReadyEvent.Dispose(); } catch { }
            try { _stopEvent.Dispose(); } catch { }
            try { _mmDevice.Dispose(); } catch { }
        }
    }
}