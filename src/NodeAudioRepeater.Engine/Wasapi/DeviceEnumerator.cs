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
/// </summary>
public sealed class DeviceEnumerator : IAudioDeviceEnumerator
{
    private const int AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED = unchecked((int)0x8889000E);
    private const int AUDCLNT_E_DEVICE_IN_USE = unchecked((int)0x8889000A);
    private const int E_NOTFOUND = unchecked((int)0x80070490);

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
        // Subscribe to unmanaged IMMNotificationClient via NAudio's public MMDeviceNotificationClient
        // useSynchronizationContext: false ensures notifications process immediately on COM MTA worker threads
        _notificationClient = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        WireNotifications();
    }

    private void WireNotifications()
    {
        _notificationClient.DeviceAdded += (_, e) =>
        {
            _deviceCache.TryRemove(e.DeviceId, out AudioDeviceInfo? _);
            DeviceAdded?.Invoke(this, new DeviceHotplugEventArgs(e.DeviceId, isAdded: true));
            DeviceStateChanged?.Invoke(this, new CoreDeviceStateChangedEventArgs(e.DeviceId, CoreDeviceStateChangeType.Added));
        };

        _notificationClient.DeviceRemoved += (_, e) =>
        {
            _deviceCache.TryRemove(e.DeviceId, out AudioDeviceInfo? _);
            DeviceRemoved?.Invoke(this, new DeviceHotplugEventArgs(e.DeviceId, isAdded: false));
            DeviceStateChanged?.Invoke(this, new CoreDeviceStateChangedEventArgs(e.DeviceId, CoreDeviceStateChangeType.Removed));
        };

        _notificationClient.DeviceStateChanged += (_, e) =>
        {
            _deviceCache.TryRemove(e.DeviceId, out AudioDeviceInfo? _);
            var changeType = e.NewState == DeviceState.Active ? CoreDeviceStateChangeType.Added : CoreDeviceStateChangeType.StateChanged;
            DeviceStateChanged?.Invoke(this, new CoreDeviceStateChangedEventArgs(e.DeviceId, changeType));
        };

        _notificationClient.DefaultDeviceChanged += (_, e) =>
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
                // Stale endpoint during enumeration race, continue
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

    /// <summary>
    /// Gets the underlying native MMDevice for streaming initialization.
    /// </summary>
    public MMDevice GetMMDevice(string deviceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _enumerator.GetDevice(deviceId);
    }

    private AudioDeviceInfo GetOrCreateDeviceInfo(MMDevice dev, bool isCapture)
    {
        return _deviceCache.GetOrAdd(dev.ID, _ =>
        {
            using var audioClient = dev.CreateAudioClient();
            var mixFormat = audioClient.MixFormat;
            var defaultFormat = ConvertWaveFormat(mixFormat);
            bool exclusiveSupported = DetermineExclusiveSupport(audioClient, mixFormat);

            return new AudioDeviceInfo(
                id: dev.ID,
                name: dev.FriendlyName,
                adapterName: dev.DeviceFriendlyName,
                isCapture: isCapture,
                defaultFormat: defaultFormat,
                supportsExclusive: exclusiveSupported
            );
        });
    }

    private static AudioFormat ConvertWaveFormat(WaveFormat wf)
    {
        var encoding = wf.Encoding == WaveFormatEncoding.IeeeFloat
            ? AudioEncoding.IeeeFloat
            : AudioEncoding.Pcm;

        return new AudioFormat(wf.SampleRate, wf.BitsPerSample, wf.Channels, encoding);
    }

    private static bool DetermineExclusiveSupport(AudioClient client, WaveFormat mixFormat)
    {
        // Probe 1: Check native MixFormat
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
            // Format not supported (AUDCLNT_E_UNSUPPORTED_FORMAT), continue to candidate standard formats
        }

        // Probe 2: Check standard audio hardware PCM and IEEE formats
        var candidateFormats = new[]
        {
            new WaveFormat(48000, 16, 2),
            new WaveFormat(48000, 24, 2),
            new WaveFormat(44100, 16, 2),
            new WaveFormat(44100, 24, 2),
            new WaveFormat(96000, 24, 2),
            WaveFormat.CreateIeeeFloatWaveFormat(48000, 2),
            WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)
        };

        foreach (var fmt in candidateFormats)
        {
            try
            {
                if (client.IsFormatSupported(AudioClientShareMode.Exclusive, fmt))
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
                // Continue probing next format
            }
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
