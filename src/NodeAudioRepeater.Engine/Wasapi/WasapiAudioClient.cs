using System;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Engine.Wasapi;

/// <summary>
/// Low-level WASAPI audio client wrapper handling Exclusive & Shared mode initialization,
/// AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED retry protocol, IAudioClient3 integration,
/// large-buffer (1024/2048) Shared Mode allocation, actual negotiated period reporting, and native MixFormat fallback.
/// </summary>
public sealed class WasapiAudioClient : IDisposable
{
    public const int AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED = unchecked((int)0x88890019);
    public const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
    public const int AUDCLNT_E_RESOURCES_INVALIDATED = unchecked((int)0x88890026);
    public const int AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED = unchecked((int)0x8889000E);
    public const int AUDCLNT_E_DEVICE_IN_USE = unchecked((int)0x8889000A);
    public const int AUDCLNT_E_UNSUPPORTED_FORMAT = unchecked((int)0x88890008);

    private readonly MMDevice _mmDevice;
    private AudioClient? _client;
    private WaveFormat? _negotiatedWaveFormat;
    private int _actualPeriodFrames;
    private bool _isExclusive;
    private bool _disposed;

    public AudioClient Client => _client ?? throw new InvalidOperationException("Audio client is not initialized.");
    public WaveFormat? NegotiatedWaveFormat => _negotiatedWaveFormat;
    public int ActualPeriodFrames => _actualPeriodFrames > 0 ? _actualPeriodFrames : (_client?.BufferSize ?? 0);
    public bool IsInitialized => _client != null;
    public bool IsExclusive => _isExclusive;
    public int BufferSize => Client.BufferSize;
    public int CurrentPadding => Client.CurrentPadding;

    public AudioCaptureClient AudioCaptureClient => Client.AudioCaptureClient;
    public AudioRenderClient AudioRenderClient => Client.AudioRenderClient;

    public WasapiAudioClient(MMDevice mmDevice)
    {
        _mmDevice = mmDevice ?? throw new ArgumentNullException(nameof(mmDevice));
    }

    public void Initialize(AudioStreamConfig config, IntPtr eventHandle, WaveFormat waveFormat)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(waveFormat);

        if (config.ExclusiveMode)
        {
            try
            {
                InitializeExclusive(config, eventHandle, waveFormat);
                _isExclusive = true;
                _negotiatedWaveFormat = waveFormat;
                return;
            }
            catch (COMException ex) when (config.AutoFallbackToShared &&
                                          (ex.HResult == AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED ||
                                           ex.HResult == AUDCLNT_E_DEVICE_IN_USE ||
                                           ex.HResult == AUDCLNT_E_UNSUPPORTED_FORMAT))
            {
                DisposeClient();
            }
        }

        InitializeShared(config, eventHandle, waveFormat);
        _isExclusive = false;
    }

    private void InitializeExclusive(AudioStreamConfig config, IntPtr eventHandle, WaveFormat waveFormat)
    {
        int sampleRate = waveFormat.SampleRate;
        int requestedFrames = config.BufferFrameSize;
        long durationHns = ComputeHnsDuration(requestedFrames, sampleRate);

        _client = _mmDevice.CreateAudioClient();

        try
        {
            _client.Initialize(
                AudioClientShareMode.Exclusive,
                AudioClientStreamFlags.EventCallback,
                durationHns,
                durationHns,
                waveFormat,
                Guid.Empty);
        }
        catch (COMException ex) when (ex.HResult == AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED)
        {
            int alignedFrames = _client.BufferSize;
            long alignedHns = ComputeHnsDuration(alignedFrames, sampleRate);

            DisposeClient();

            _client = _mmDevice.CreateAudioClient();
            _client.Initialize(
                AudioClientShareMode.Exclusive,
                AudioClientStreamFlags.EventCallback,
                alignedHns,
                alignedHns,
                waveFormat,
                Guid.Empty);
        }

        _actualPeriodFrames = _client.BufferSize;
        _client.SetEventHandle(eventHandle);
    }

    private void InitializeShared(AudioStreamConfig config, IntPtr eventHandle, WaveFormat waveFormat)
    {
        _client = _mmDevice.CreateAudioClient();
        bool initialized = false;

        var nativeMixFormat = _client.MixFormat;
        var preferredSharedFormat = (nativeMixFormat != null &&
                                     nativeMixFormat.SampleRate == waveFormat.SampleRate &&
                                     nativeMixFormat.Channels == waveFormat.Channels)
            ? nativeMixFormat
            : waveFormat;

        if (_client.SupportsAudioClient3)
        {
            try
            {
                AudioClientPeriodInfo periodInfo = _client.GetSharedModeEnginePeriod(preferredSharedFormat);
                bool wantsLargerThanMaxPeriod = config.BufferFrameSize > (periodInfo.MaxPeriodInFrames * 1.25);

                if (!wantsLargerThanMaxPeriod)
                {
                    uint periodFrames = periodInfo.MinPeriodInFrames;

                    if (config.BufferFrameSize > 0)
                    {
                        uint requested = (uint)config.BufferFrameSize;
                        periodFrames = Math.Clamp(requested, periodInfo.MinPeriodInFrames, periodInfo.MaxPeriodInFrames);

                        if (periodInfo.FundamentalPeriodInFrames > 0)
                        {
                            uint rem = periodFrames % periodInfo.FundamentalPeriodInFrames;
                            if (rem != 0)
                            {
                                uint roundedUp = periodFrames + (periodInfo.FundamentalPeriodInFrames - rem);
                                uint roundedDown = periodFrames - rem;
                                periodFrames = (roundedUp <= periodInfo.MaxPeriodInFrames)
                                    ? roundedUp
                                    : Math.Max(periodInfo.MinPeriodInFrames, roundedDown);
                            }
                        }

                        periodFrames = Math.Clamp(periodFrames, periodInfo.MinPeriodInFrames, periodInfo.MaxPeriodInFrames);
                    }

                    _client.InitializeSharedAudioStream(
                        AudioClientStreamFlags.EventCallback,
                        periodFrames,
                        preferredSharedFormat,
                        Guid.Empty);

                    _negotiatedWaveFormat = preferredSharedFormat;
                    _actualPeriodFrames = (int)periodFrames;
                    initialized = true;
                }
            }
            catch (COMException)
            {
                DisposeClient();
                _client = _mmDevice.CreateAudioClient();
                initialized = false;
            }
        }

        if (!initialized)
        {
            try
            {
                long defaultPeriodHns = _client.DefaultDevicePeriod;
                long requestedHns = ComputeHnsDuration(Math.Max(config.BufferFrameSize, 128), preferredSharedFormat.SampleRate);
                long bufferDurationHns = Math.Max(defaultPeriodHns * 2, requestedHns * 2);
                var flags = ReferenceEquals(preferredSharedFormat, nativeMixFormat)
                    ? AudioClientStreamFlags.EventCallback
                    : (AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality);

                _client.Initialize(
                    AudioClientShareMode.Shared,
                    flags,
                    bufferDurationHns,
                    0,
                    preferredSharedFormat,
                    Guid.Empty);

                _negotiatedWaveFormat = preferredSharedFormat;
                _actualPeriodFrames = Math.Max(16, ComputeFrameCountFromHns(defaultPeriodHns, preferredSharedFormat.SampleRate));
                initialized = true;
            }
            catch (COMException)
            {
                DisposeClient();
                _client = _mmDevice.CreateAudioClient();
                initialized = false;
            }
        }

        if (!initialized)
        {
            try
            {
                var mixFormat = _client.MixFormat;
                var rateMatchedFormat = WaveFormat.CreateIeeeFloatWaveFormat(waveFormat.SampleRate, mixFormat.Channels);
                long defaultPeriodHns = _client.DefaultDevicePeriod;
                long requestedHns = ComputeHnsDuration(Math.Max(config.BufferFrameSize, 128), rateMatchedFormat.SampleRate);
                long bufferDurationHns = Math.Max(defaultPeriodHns * 2, requestedHns * 2);

                _client.Initialize(
                    AudioClientShareMode.Shared,
                    AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                    bufferDurationHns,
                    0,
                    rateMatchedFormat,
                    Guid.Empty);

                _negotiatedWaveFormat = rateMatchedFormat;
                _actualPeriodFrames = Math.Max(16, ComputeFrameCountFromHns(defaultPeriodHns, rateMatchedFormat.SampleRate));
                initialized = true;
            }
            catch (COMException)
            {
                DisposeClient();
                _client = _mmDevice.CreateAudioClient();
                initialized = false;
            }
        }

        if (!initialized)
        {
            var mixFormat = _client.MixFormat;
            long defaultPeriodHns = _client.DefaultDevicePeriod;
            long requestedHns = ComputeHnsDuration(Math.Max(config.BufferFrameSize, 128), mixFormat.SampleRate);
            long bufferDurationHns = Math.Max(defaultPeriodHns * 2, requestedHns * 2);

            _client.Initialize(
                AudioClientShareMode.Shared,
                AudioClientStreamFlags.EventCallback,
                bufferDurationHns,
                0,
                mixFormat,
                Guid.Empty);

            _negotiatedWaveFormat = mixFormat;
            _actualPeriodFrames = Math.Max(16, ComputeFrameCountFromHns(defaultPeriodHns, mixFormat.SampleRate));
        }

        _client.SetEventHandle(eventHandle);
    }

    public static long ComputeHnsDuration(int frameCount, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
        return ((long)frameCount * 10_000_000L + (sampleRate / 2)) / sampleRate;
    }

    public static int ComputeFrameCountFromHns(long hnsDuration, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
        return (int)((hnsDuration * sampleRate + 5_000_000L) / 10_000_000L);
    }

    public static bool IsDeviceInvalidated(int hResult) =>
        hResult == AUDCLNT_E_DEVICE_INVALIDATED || hResult == AUDCLNT_E_RESOURCES_INVALIDATED;

    public void Start() => Client.Start();
    public void Stop() => Client.Stop();
    public void Reset() => Client.Reset();

    private void DisposeClient()
    {
        if (_client != null)
        {
            try { _client.Dispose(); } catch { }
            _client = null;
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            DisposeClient();
            _disposed = true;
        }
    }
}