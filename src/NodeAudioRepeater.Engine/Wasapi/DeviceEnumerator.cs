using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;
using CoreDeviceStateChangedEventArgs = NodeAudioRepeater.Core.Models.DeviceStateChangedEventArgs;
using CoreDefaultDeviceChangedEventArgs = NodeAudioRepeater.Core.Models.DefaultDeviceChangedEventArgs;
using CoreDeviceStateChangeType = NodeAudioRepeater.Core.Models.DeviceStateChangeType;
using CoreAudioDeviceRole = NodeAudioRepeater.Core.Models.AudioDeviceRole;

namespace NodeAudioRepeater.Engine.Wasapi;

/// <summary>
/// Hardware audio device enumerator and hotplug monitor utilizing Windows Core Audio (MMDevice API).
/// Reads authentic Windows system format and IAudioClient3 period capabilities for Auto buffer sizing.
/// </summary>
public sealed class DeviceEnumerator : IAudioDeviceEnumerator
{
    private const int AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED = unchecked((int)0x8889000E);
    private const int AUDCLNT_E_DEVICE_IN_USE = unchecked((int)0x8889000A);
    private const int E_NOTFOUND = unchecked((int)0x80070490);

    private static readonly PropertyKey PkeyAudioEngineDeviceFormat = new(new Guid(0xf19f064d, 0x082c, 0x4e27, 0xbc, 0x73, 0x68, 0x82, 0xa1, 0xbb, 0x8e, 0x4c), 0);
    private static readonly PropertyKey PkeyAudioEngineOemFormat = new(new Guid(0xe4870e26, 0x3cc5, 0x4cd2, 0xba, 0x46, 0xca, 0x0a, 0x9a, 0x70, 0xed, 0x04), 3);

    private readonly MMDeviceEnumerator _enumerator;
    private readonly MMDeviceNotificationClient _notificationClient;
    private readonly ConcurrentDictionary<string, AudioDeviceInfo> _deviceCache = new();
    private bool _disposed;

    public event EventHandler<CoreDeviceStateChangedEventArgs>? DeviceStateChanged;
    public event EventHandler<DeviceHotplugEventArgs>? DeviceAdded;
    public event EventHandler<DeviceHotplugEventArgs>? DeviceRemoved;
    public event EventHandler<CoreDefaultDeviceChangedEventArgs>? DefaultDeviceChanged;

    public DeviceEnumerator()
    {
        _enumerator = new MMDeviceEnumerator();
        _notificationClient = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        WireNotifications();
    }

    private void WireNotifications()
    {
        _notificationClient.DeviceAdded += (sender, e) =>
        {
            _deviceCache.TryRemove(e.DeviceId, out _);
            DeviceAdded?.Invoke(this, new DeviceHotplugEventArgs(e.DeviceId, isAdded: true));
            DeviceStateChanged?.Invoke(this, new CoreDeviceStateChangedEventArgs(e.DeviceId, CoreDeviceStateChangeType.Added));
        };

        _notificationClient.DeviceRemoved += (sender, e) =>
        {
            _deviceCache.TryRemove(e.DeviceId, out _);
            DeviceRemoved?.Invoke(this, new DeviceHotplugEventArgs(e.DeviceId, isAdded: false));
            DeviceStateChanged?.Invoke(this, new CoreDeviceStateChangedEventArgs(e.DeviceId, CoreDeviceStateChangeType.Removed));
        };

        _notificationClient.DeviceStateChanged += (sender, e) =>
        {
            _deviceCache.TryRemove(e.DeviceId, out _);
            var changeType = e.NewState == DeviceState.Active ? CoreDeviceStateChangeType.Added : CoreDeviceStateChangeType.StateChanged;
            DeviceStateChanged?.Invoke(this, new CoreDeviceStateChangedEventArgs(e.DeviceId, changeType));
        };

        _notificationClient.DefaultDeviceChanged += (sender, e) =>
        {
            var isCapture = e.Flow == DataFlow.Capture;
            var role = (CoreAudioDeviceRole)e.Role;
            DefaultDeviceChanged?.Invoke(this, new CoreDefaultDeviceChangedEventArgs(isCapture, role, e.DeviceId));
            DeviceStateChanged?.Invoke(this, new CoreDeviceStateChangedEventArgs(e.DeviceId, CoreDeviceStateChangeType.DefaultChanged));
        };
    }

    public IReadOnlyList<AudioDeviceInfo> GetActiveDevices(bool capture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var flow = capture ? DataFlow.Capture : DataFlow.Render;
        using var endpoints = _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);

        var list = new List<AudioDeviceInfo>();
        foreach (var dev in endpoints)
        {
            try
            {
                var info = GetOrCreateDeviceInfo(dev, capture);
                list.Add(info);
            }
            catch
            {
            }
            finally
            {
                dev.Dispose();
            }
        }
        return list;
    }

    public AudioDeviceInfo? GetDeviceById(string deviceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_deviceCache.TryGetValue(deviceId, out var cached))
            return cached;

        try
        {
            using var dev = _enumerator.GetDevice(deviceId);
            if (dev == null || dev.State != DeviceState.Active)
                return null;

            bool isCapture = dev.DataFlow == DataFlow.Capture;
            return GetOrCreateDeviceInfo(dev, isCapture);
        }
        catch (COMException ex) when (ex.HResult == E_NOTFOUND)
        {
            return null;
        }
    }

    public AudioDeviceInfo? GetDefaultDevice(bool capture)
    {
        return GetDefaultDevice(capture, CoreAudioDeviceRole.Multimedia);
    }

    public AudioDeviceInfo? GetDefaultDevice(bool capture, CoreAudioDeviceRole role)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var flow = capture ? DataFlow.Capture : DataFlow.Render;
        var naudioRole = (Role)role;

        if (!_enumerator.HasDefaultAudioEndpoint(flow, naudioRole))
            return null;

        if (_enumerator.TryGetDefaultAudioEndpoint(flow, naudioRole, out var dev))
        {
            using (dev)
            {
                return GetOrCreateDeviceInfo(dev, capture);
            }
        }
        return null;
    }

    public MMDevice GetMMDevice(string deviceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _enumerator.GetDevice(deviceId);
    }

    public void ClearCache() => _deviceCache.Clear();

    private AudioDeviceInfo GetOrCreateDeviceInfo(MMDevice dev, bool isCapture)
    {
        return _deviceCache.GetOrAdd(dev.ID, id =>
        {
            using var audioClient = dev.CreateAudioClient();
            var mixFormat = audioClient.MixFormat;
            var propFormat = TryReadSystemPropertyFormat(dev);

            AudioFormat systemFormat;
            if (propFormat != null)
            {
                if (mixFormat != null &&
                    (propFormat.SampleRate != mixFormat.SampleRate || propFormat.Channels != mixFormat.Channels))
                {
                    systemFormat = new AudioFormat(mixFormat.SampleRate, propFormat.BitDepth, mixFormat.Channels, propFormat.Encoding);
                }
                else
                {
                    systemFormat = propFormat;
                }
            }
            else
            {
                systemFormat = ConvertWaveFormat(mixFormat);
            }

            bool exclusiveSupported = DetermineExclusiveSupport(audioClient, mixFormat);
            var periodCaps = QueryPeriodCapabilities(audioClient, mixFormat, systemFormat.SampleRate);

            return new AudioDeviceInfo(
                id: dev.ID,
                name: dev.FriendlyName,
                adapterName: dev.DeviceFriendlyName,
                isCapture: isCapture,
                defaultFormat: systemFormat,
                supportsExclusive: exclusiveSupported
            )
            {
                PeriodCapabilities = periodCaps
            };
        });
    }

    private static AudioDevicePeriodCapabilities? QueryPeriodCapabilities(AudioClient client, WaveFormat? mixFormat, int sampleRate)
    {
        try
        {
            if (client.SupportsAudioClient3 && mixFormat != null)
            {
                AudioClientPeriodInfo info = client.GetSharedModeEnginePeriod(mixFormat);
                return new AudioDevicePeriodCapabilities(
                    MinPeriodFrames: Math.Max(16, (int)info.MinPeriodInFrames),
                    MaxPeriodFrames: Math.Max(16, (int)info.MaxPeriodInFrames),
                    FundamentalPeriodFrames: Math.Max(1, (int)info.FundamentalPeriodInFrames),
                    DefaultPeriodFrames: Math.Max(16, (int)info.DefaultPeriodInFrames),
                    SupportsAudioClient3: true);
            }
        }
        catch
        {
        }

        try
        {
            int defaultFrames = Math.Max(16, WasapiAudioClient.ComputeFrameCountFromHns(client.DefaultDevicePeriod, Math.Max(8000, sampleRate)));
            int minFrames = Math.Max(16, WasapiAudioClient.ComputeFrameCountFromHns(client.MinimumDevicePeriod, Math.Max(8000, sampleRate)));
            return new AudioDevicePeriodCapabilities(
                MinPeriodFrames: minFrames,
                MaxPeriodFrames: Math.Max(defaultFrames, minFrames),
                FundamentalPeriodFrames: Math.Max(1, minFrames),
                DefaultPeriodFrames: defaultFrames,
                SupportsAudioClient3: false);
        }
        catch
        {
            return null;
        }
    }

    private static AudioFormat? TryReadSystemPropertyFormat(MMDevice dev)
    {
        try
        {
            var store = dev.Properties;
            if (store == null) return null;

            if (store.Contains(PkeyAudioEngineDeviceFormat))
            {
                var prop = store[PkeyAudioEngineDeviceFormat];
                if (prop.Value is byte[] blob && TryParseWaveFormatBlob(blob, out var fmt))
                {
                    return fmt;
                }
            }

            if (store.Contains(PkeyAudioEngineOemFormat))
            {
                var prop = store[PkeyAudioEngineOemFormat];
                if (prop.Value is byte[] blob && TryParseWaveFormatBlob(blob, out var fmt))
                {
                    return fmt;
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private static bool TryParseWaveFormatBlob(byte[] blob, out AudioFormat format)
    {
        format = null!;
        if (blob == null || blob.Length < 16)
            return false;

        ushort formatTag = BitConverter.ToUInt16(blob, 0);
        int channels = BitConverter.ToUInt16(blob, 2);
        int sampleRate = BitConverter.ToInt32(blob, 4);
        int bitsPerSample = BitConverter.ToUInt16(blob, 14);
        int validBits = bitsPerSample;
        var encoding = AudioEncoding.Pcm;

        if (formatTag == 3)
        {
            encoding = AudioEncoding.IeeeFloat;
        }
        else if (formatTag == 0xFFFE && blob.Length >= 40)
        {
            int wValidBits = BitConverter.ToUInt16(blob, 18);
            if (wValidBits is 16 or 24 or 32)
            {
                validBits = wValidBits;
            }

            var subFormat = new Guid(blob.AsSpan(24, 16));
            if (subFormat == AudioSubFormats.IeeeFloat && validBits == 32)
            {
                encoding = AudioEncoding.IeeeFloat;
            }
            else
            {
                encoding = AudioEncoding.Pcm;
            }
        }

        if (validBits is not (16 or 24 or 32))
        {
            validBits = bitsPerSample is 16 or 24 or 32 ? bitsPerSample : 24;
        }

        if (sampleRate < 8000 || sampleRate > 384000 || channels < 1 || channels > 32)
            return false;

        format = new AudioFormat(sampleRate, validBits, channels, encoding);
        return true;
    }

    private static AudioFormat ConvertWaveFormat(WaveFormat wf)
    {
        int bitDepth = wf.BitsPerSample;
        var encoding = AudioEncoding.Pcm;

        if (wf is WaveFormatExtensible wfe)
        {
            if (wfe.SubFormat == AudioSubFormats.Pcm)
            {
                encoding = AudioEncoding.Pcm;
            }
            else if (wfe.SubFormat == AudioSubFormats.IeeeFloat)
            {
                encoding = AudioEncoding.IeeeFloat;
            }
        }
        else if (wf.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            encoding = AudioEncoding.IeeeFloat;
        }

        bitDepth = bitDepth is 16 or 24 or 32 ? bitDepth : 24;
        return new AudioFormat(wf.SampleRate, bitDepth, wf.Channels, encoding);
    }

    private static bool DetermineExclusiveSupport(AudioClient client, WaveFormat mixFormat)
    {
        try
        {
            if (client.IsFormatSupported(AudioClientShareMode.Exclusive, mixFormat))
                return true;
        }
        catch (COMException ex) when (ex.HResult == AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED)
        {
            return false;
        }
        catch (COMException ex) when (ex.HResult == AUDCLNT_E_DEVICE_IN_USE)
        {
            return true;
        }
        catch
        {
        }

        return false;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            try { _notificationClient.Dispose(); } catch { }
            try { _enumerator.Dispose(); } catch { }
            _deviceCache.Clear();
        }
    }
}