using System;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Engine.Wasapi;

/// <summary>
/// Low-level WASAPI audio client wrapper handling Exclusive & Shared mode initialization,
/// AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED retry protocol, IAudioClient3 integration, and event binding.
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
    private bool _isExclusive;
    private bool _disposed;

    public AudioClient Client => _client ?? throw new InvalidOperationException("Audio client is not initialized.");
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

    /// <summary>
    /// Initializes the audio stream in Exclusive or Shared mode based on the configuration.
    /// Handles buffer alignment retry and shared mode fallback automatically.
    /// </summary>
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
                return;
            }
            catch (COMException ex) when (config.AutoFallbackToShared &&
                                          (ex.HResult == AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED ||
                                           ex.HResult == AUDCLNT_E_DEVICE_IN_USE ||
                                           ex.HResult == AUDCLNT_E_UNSUPPORTED_FORMAT))
            {
                // Graceful fallback to Low-Latency Shared Mode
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
            // Query aligned buffer size in frames from the client
            int alignedFrames = _client.BufferSize;
            long alignedHns = ComputeHnsDuration(alignedFrames, sampleRate);

            DisposeClient();

            // Re-acquire client and re-initialize with hardware-aligned duration
            _client = _mmDevice.CreateAudioClient();
            _client.Initialize(
                AudioClientShareMode.Exclusive,
                AudioClientStreamFlags.EventCallback,
                alignedHns,
                alignedHns,
                waveFormat,
                Guid.Empty);
        }

        _client.SetEventHandle(eventHandle);
    }

    private void InitializeShared(AudioStreamConfig config, IntPtr eventHandle, WaveFormat waveFormat)
    {
        _client = _mmDevice.CreateAudioClient();
        bool initialized = false;

        // Attempt low-latency IAudioClient3 initialization first
        if (_client.SupportsAudioClient3)
        {
            try
            {
                AudioClientPeriodInfo periodInfo = _client.GetSharedModeEnginePeriod(waveFormat);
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
                            periodFrames += (periodInfo.FundamentalPeriodInFrames - rem);
                        }
                    }
                }

                _client.InitializeSharedAudioStream(
                    AudioClientStreamFlags.EventCallback,
                    periodFrames,
                    waveFormat,
                    Guid.Empty);

                initialized = true;
            }
            catch (COMException)
            {
                DisposeClient();
                _client = _mmDevice.CreateAudioClient();
                initialized = false;
            }
        }

        // Fallback to standard WASAPI Shared Mode
        if (!initialized)
        {
            long defaultPeriodHns = _client.DefaultDevicePeriod;
            _client.Initialize(
                AudioClientShareMode.Shared,
                AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                defaultPeriodHns,
                0,
                waveFormat,
                Guid.Empty);
        }

        _client.SetEventHandle(eventHandle);
    }

    public static long ComputeHnsDuration(int frameCount, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
        return (long)Math.Round((double)frameCount * 10_000_000.0 / sampleRate);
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
