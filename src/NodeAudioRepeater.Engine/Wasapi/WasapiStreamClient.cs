using System;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Interop;

namespace NodeAudioRepeater.Engine.Wasapi;

/// <summary>
/// Production implementation of IAudioStreamClient managing real-time WASAPI capture and render,
/// dedicated MMCSS Pro Audio threading, event-driven loops, and automatic device invalidation recovery.
/// </summary>
public sealed class WasapiStreamClient : IAudioStreamClient
{
    private readonly MMDevice _mmDevice;
    private readonly AudioDeviceInfo _device;
    private readonly AudioStreamConfig _config;
    private readonly AudioFormat _streamFormat;
    private readonly object _lifecycleLock = new();

    private WasapiAudioClient? _audioClient;
    private Thread? _workerThread;
    private AudioCallback? _callback;
    private TimerResolutionScope? _timerScope;

    private readonly AutoResetEvent _bufferReadyEvent = new(false);
    private readonly ManualResetEvent _stopEvent = new(false);
    private readonly WaitHandle[] _waitHandles;

    private float[]? _conversionBuffer;
    private volatile bool _isRunning;
    private bool _disposed;

    public AudioDeviceInfo Device => _device;
    public AudioStreamConfig Config => _config;
    public bool IsRunning => _isRunning;
    public int ActualBufferFrameSize => _audioClient?.BufferSize ?? _config.BufferFrameSize;
    public double ActualLatencyMilliseconds => (double)ActualBufferFrameSize / _streamFormat.SampleRate * 1000.0;

    public event EventHandler<Exception>? StreamErrorOccurred;
    public event EventHandler? DeviceInvalidated;

    public WasapiStreamClient(MMDevice mmDevice, AudioDeviceInfo device, AudioStreamConfig config)
    {
        _mmDevice = mmDevice ?? throw new ArgumentNullException(nameof(mmDevice));
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _streamFormat = config.TargetFormat;

        _waitHandles = new WaitHandle[] { _bufferReadyEvent, _stopEvent };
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

            WaveFormat waveFormat = ConvertToWaveFormat(_streamFormat);
            _audioClient = new WasapiAudioClient(_mmDevice);
            _audioClient.Initialize(_config, _bufferReadyEvent.SafeWaitHandle.DangerousGetHandle(), waveFormat);

            // Pre-allocate conversion buffer for worst-case buffer frame count
            int maxFrames = Math.Max(_audioClient.BufferSize, _config.BufferFrameSize) * 2;
            _conversionBuffer = new float[maxFrames * _streamFormat.Channels];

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
        if (_audioClient != null)
        {
            try { _audioClient.Stop(); } catch { }
            try { _audioClient.Dispose(); } catch { }
            _audioClient = null;
        }
    }

    private void RunCaptureLoop()
    {
        IntPtr mmcssHandle = IntPtr.Zero;
        if (_config.EnableMmcss)
        {
            int taskIndex = 0;
            mmcssHandle = NativeMethods.AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvSetMmThreadPriority(mmcssHandle, AvrtPriority.High);
            }
        }

        try
        {
            var audioClient = _audioClient;
            if (audioClient == null) return;
            var captureClient = audioClient.AudioCaptureClient;
            audioClient.Start();

            while (_isRunning)
            {
                int waitResult;
                try
                {
                    waitResult = WaitHandle.WaitAny(_waitHandles, 500);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (waitResult == 1) break; // Stop signaled
                if (waitResult == WaitHandle.WaitTimeout) continue; // Timeout: protect against driver freeze

                while (_isRunning)
                {
                    int packetSize = captureClient.GetNextPacketSize();
                    if (packetSize <= 0) break;

                    IntPtr pData = captureClient.GetBuffer(
                        out int numFramesRead,
                        out AudioClientBufferFlags bufferFlags,
                        out _,
                        out _);

                    if (numFramesRead == 0) break;

                    try
                    {
                        bool isSilent = (bufferFlags & AudioClientBufferFlags.Silent) != 0;
                        Span<float> span = _conversionBuffer.AsSpan(0, numFramesRead * _streamFormat.Channels);

                        if (isSilent)
                        {
                            span.Clear();
                        }
                        else
                        {
                            BufferConverter.ConvertToFloat32(
                                pData,
                                span,
                                numFramesRead,
                                _streamFormat.Channels,
                                _streamFormat.BitDepth,
                                _streamFormat.Encoding);
                        }

                        _callback?.Invoke(span, numFramesRead, _streamFormat.Channels);
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(numFramesRead);
                    }
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // Clean exit if disposed during stream wait
        }
        catch (COMException ex) when (WasapiAudioClient.IsDeviceInvalidated(ex.HResult))
        {
            lock (_lifecycleLock)
            {
                _isRunning = false;
                TeardownAudioClientUnderLock();
                _timerScope?.Dispose();
                _timerScope = null;
            }
            DeviceInvalidated?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            lock (_lifecycleLock)
            {
                _isRunning = false;
                TeardownAudioClientUnderLock();
                _timerScope?.Dispose();
                _timerScope = null;
            }
            StreamErrorOccurred?.Invoke(this, ex);
        }
        finally
        {
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvRevertMmThreadCharacteristics(mmcssHandle);
            }
        }
    }

    private void RunRenderLoop()
    {
        IntPtr mmcssHandle = IntPtr.Zero;
        if (_config.EnableMmcss)
        {
            int taskIndex = 0;
            mmcssHandle = NativeMethods.AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvSetMmThreadPriority(mmcssHandle, AvrtPriority.High);
            }
        }

        try
        {
            var audioClient = _audioClient;
            if (audioClient == null) return;
            var renderClient = audioClient.AudioRenderClient;
            int totalBufferFrames = audioClient.BufferSize;
            int channels = _streamFormat.Channels;
            bool isExclusive = audioClient.IsExclusive;

            // Pre-fill initial silence before Start() to prevent immediate startup underrun in Exclusive Mode
            IntPtr initialBuffer = renderClient.GetBuffer(totalBufferFrames);
            unsafe
            {
                int byteCount = totalBufferFrames * _streamFormat.BytesPerFrame;
                new Span<byte>((void*)initialBuffer, byteCount).Clear();
            }
            renderClient.ReleaseBuffer(totalBufferFrames, AudioClientBufferFlags.Silent);

            audioClient.Start();

            while (_isRunning)
            {
                int waitResult;
                try
                {
                    waitResult = WaitHandle.WaitAny(_waitHandles, 500);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (waitResult == 1) break; // Stop signaled
                if (waitResult == WaitHandle.WaitTimeout) continue;

                // WASAPI Protocol: Distinguish Exclusive vs Shared Event-Driven mode
                // In Exclusive Event-Driven mode, the driver expects the entire allocated buffer (totalBufferFrames).
                // Querying CurrentPadding and requesting partial frames violates the contract and causes AUDCLNT_E_BUFFER_SIZE_ERROR (0x88890018).
                // In Shared Mode, available space is dynamic (totalBufferFrames - CurrentPadding).
                int framesToWrite;
                if (isExclusive)
                {
                    framesToWrite = totalBufferFrames;
                }
                else
                {
                    int padding = audioClient.CurrentPadding;
                    framesToWrite = totalBufferFrames - padding;
                }

                if (framesToWrite <= 0) continue;

                IntPtr pDst = renderClient.GetBuffer(framesToWrite);
                AudioClientBufferFlags flags = AudioClientBufferFlags.None;

                try
                {
                    Span<float> span = _conversionBuffer.AsSpan(0, framesToWrite * channels);
                    span.Clear();

                    _callback?.Invoke(span, framesToWrite, channels);

                    BufferConverter.ConvertFromFloat32(
                        span,
                        pDst,
                        framesToWrite,
                        channels,
                        _streamFormat.BitDepth,
                        _streamFormat.Encoding);
                }
                catch
                {
                    flags = AudioClientBufferFlags.Silent;
                    throw;
                }
                finally
                {
                    renderClient.ReleaseBuffer(framesToWrite, flags);
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // Clean exit if disposed during stream wait
        }
        catch (COMException ex) when (WasapiAudioClient.IsDeviceInvalidated(ex.HResult))
        {
            lock (_lifecycleLock)
            {
                _isRunning = false;
                TeardownAudioClientUnderLock();
                _timerScope?.Dispose();
                _timerScope = null;
            }
            DeviceInvalidated?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            lock (_lifecycleLock)
            {
                _isRunning = false;
                TeardownAudioClientUnderLock();
                _timerScope?.Dispose();
                _timerScope = null;
            }
            StreamErrorOccurred?.Invoke(this, ex);
        }
        finally
        {
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvRevertMmThreadCharacteristics(mmcssHandle);
            }
        }
    }

    private static WaveFormat ConvertToWaveFormat(AudioFormat format)
    {
        if (format.IsFloat)
        {
            return WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels);
        }

        return new WaveFormat(format.SampleRate, format.BitDepth, format.Channels);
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
