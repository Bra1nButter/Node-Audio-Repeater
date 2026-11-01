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
/// dedicated MMCSS Pro Audio threading, event-driven loops, and transparent hardware format adaptation.
/// </summary>
public sealed class WasapiStreamClient : IAudioStreamClient
{
    private readonly MMDevice _mmDevice;
    private readonly AudioDeviceInfo _device;
    private readonly AudioStreamConfig _config;
    private readonly AudioFormat _streamFormat;
    private readonly object _lifecycleLock = new();

    private WasapiAudioClient? _audioClient;
    private AudioFormat _hardwareFormat;
    private Thread? _workerThread;
    private AudioCallback? _callback;
    private TimerResolutionScope? _timerScope;

    private readonly AutoResetEvent _bufferReadyEvent = new(false);
    private readonly ManualResetEvent _stopEvent = new(false);
    private readonly WaitHandle[] _waitHandles;

    private float[]? _conversionBuffer;
    private float[]? _channelAdaptBuffer;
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
        _hardwareFormat = _streamFormat;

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
            var hwEncoding = (negotiated.Encoding == WaveFormatEncoding.IeeeFloat || negotiated.BitsPerSample == 32)
                ? AudioEncoding.IeeeFloat
                : AudioEncoding.Pcm;
            _hardwareFormat = new AudioFormat(negotiated.SampleRate, negotiated.BitsPerSample, negotiated.Channels, hwEncoding);

            int maxFrames = Math.Max(Math.Max(_audioClient.BufferSize, _config.BufferFrameSize) * 2, 8192);
            int maxCh = Math.Max(_streamFormat.Channels, _hardwareFormat.Channels);
            _conversionBuffer = new float[maxFrames * maxCh];
            _channelAdaptBuffer = new float[maxFrames * maxCh];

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

                if (waitResult == 1) break;
                if (waitResult == WaitHandle.WaitTimeout) continue;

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
                        int hwChannels = _hardwareFormat.Channels;
                        int targetChannels = _streamFormat.Channels;
                        int hwFloats = numFramesRead * hwChannels;

                        if (_conversionBuffer == null || _conversionBuffer.Length < hwFloats)
                        {
                            _conversionBuffer = new float[hwFloats * 2];
                        }
                        Span<float> hwSpan = _conversionBuffer.AsSpan(0, hwFloats);

                        if (isSilent)
                        {
                            hwSpan.Clear();
                        }
                        else
                        {
                            BufferConverter.ConvertToFloat32(
                                pData,
                                hwSpan,
                                numFramesRead,
                                hwChannels,
                                _hardwareFormat.BitDepth,
                                _hardwareFormat.Encoding);
                        }

                        if (hwChannels == targetChannels)
                        {
                            _callback?.Invoke(hwSpan, numFramesRead, targetChannels);
                        }
                        else
                        {
                            int targetFloats = numFramesRead * targetChannels;
                            if (_channelAdaptBuffer == null || _channelAdaptBuffer.Length < targetFloats)
                            {
                                _channelAdaptBuffer = new float[targetFloats * 2];
                            }
                            Span<float> outSpan = _channelAdaptBuffer.AsSpan(0, targetFloats);
                            AdaptChannels(hwSpan, outSpan, numFramesRead, hwChannels, targetChannels);
                            _callback?.Invoke(outSpan, numFramesRead, targetChannels);
                        }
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
            int hwChannels = _hardwareFormat.Channels;
            int streamChannels = _streamFormat.Channels;
            bool isExclusive = audioClient.IsExclusive;

            int prefillFrames = isExclusive ? totalBufferFrames : Math.Min(_config.BufferFrameSize, totalBufferFrames);
            if (prefillFrames > 0)
            {
                IntPtr initialBuffer = renderClient.GetBuffer(prefillFrames);
                if (initialBuffer != IntPtr.Zero)
                {
                    unsafe
                    {
                        int byteCount = prefillFrames * _hardwareFormat.BytesPerFrame;
                        new Span<byte>((void*)initialBuffer, byteCount).Clear();
                    }
                }
                renderClient.ReleaseBuffer(prefillFrames, AudioClientBufferFlags.Silent);
            }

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

                if (waitResult == 1) break;
                if (waitResult == WaitHandle.WaitTimeout) continue;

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
                    int streamFloats = framesToWrite * streamChannels;
                    if (_conversionBuffer == null || _conversionBuffer.Length < streamFloats)
                    {
                        _conversionBuffer = new float[streamFloats * 2];
                    }
                    Span<float> streamSpan = _conversionBuffer.AsSpan(0, streamFloats);
                    streamSpan.Clear();

                    _callback?.Invoke(streamSpan, framesToWrite, streamChannels);

                    if (streamChannels == hwChannels)
                    {
                        BufferConverter.ConvertFromFloat32(
                            streamSpan,
                            pDst,
                            framesToWrite,
                            hwChannels,
                            _hardwareFormat.BitDepth,
                            _hardwareFormat.Encoding);
                    }
                    else
                    {
                        int hwFloats = framesToWrite * hwChannels;
                        if (_channelAdaptBuffer == null || _channelAdaptBuffer.Length < hwFloats)
                        {
                            _channelAdaptBuffer = new float[hwFloats * 2];
                        }
                        Span<float> hwSpan = _channelAdaptBuffer.AsSpan(0, hwFloats);
                        AdaptChannels(streamSpan, hwSpan, framesToWrite, streamChannels, hwChannels);

                        BufferConverter.ConvertFromFloat32(
                            hwSpan,
                            pDst,
                            framesToWrite,
                            hwChannels,
                            _hardwareFormat.BitDepth,
                            _hardwareFormat.Encoding);
                    }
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

    private static void AdaptChannels(ReadOnlySpan<float> src, Span<float> dst, int frames, int inCh, int outCh)
    {
        if (inCh == 1 && outCh >= 2)
        {
            for (int f = 0; f < frames; f++)
            {
                float mono = src[f];
                int baseOut = f * outCh;
                dst[baseOut] = mono;
                dst[baseOut + 1] = mono;
                for (int c = 2; c < outCh; c++) dst[baseOut + c] = 0f;
            }
            return;
        }

        if (inCh >= 2 && outCh == 1)
        {
            for (int f = 0; f < frames; f++)
            {
                int baseIn = f * inCh;
                dst[f] = 0.5f * (src[baseIn] + src[baseIn + 1]);
            }
            return;
        }

        int minCh = Math.Min(inCh, outCh);
        for (int f = 0; f < frames; f++)
        {
            int baseIn = f * inCh;
            int baseOut = f * outCh;
            for (int c = 0; c < minCh; c++)
            {
                dst[baseOut + c] = src[baseIn + c];
            }
            for (int c = minCh; c < outCh; c++)
            {
                dst[baseOut + c] = 0f;
            }
        }
    }

    private static WaveFormat ConvertToWaveFormat(AudioFormat format, bool exclusiveMode)
    {
        if (!exclusiveMode || format.IsFloat)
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