using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Mocks;

/// <summary>
/// In-memory mock audio device enumerator for headless CI and unit testing.
/// </summary>
public sealed class MockAudioDeviceEnumerator : IAudioDeviceEnumerator
{
    private readonly ConcurrentDictionary<string, AudioDeviceInfo> _devices = new();
    private string? _defaultCaptureId;
    private string? _defaultRenderId;
    private bool _disposed;

    public event EventHandler<DeviceStateChangedEventArgs>? DeviceStateChanged;
    public event EventHandler<DeviceHotplugEventArgs>? DeviceAdded;
    public event EventHandler<DeviceHotplugEventArgs>? DeviceRemoved;
    public event EventHandler<DefaultDeviceChangedEventArgs>? DefaultDeviceChanged;

    public MockAudioDeviceEnumerator()
    {
    }

    /// <summary>
    /// Creates a mock enumerator pre-populated with standard virtual test devices.
    /// </summary>
    public static MockAudioDeviceEnumerator CreateWithDefaultTestDevices()
    {
        var enumerator = new MockAudioDeviceEnumerator();

        var captureDev = new AudioDeviceInfo(
            "mock-capture-default",
            "Mock Default Capture",
            "Mock Audio Adapter",
            AudioDeviceFlow.Capture,
            AudioFormat.Canonical(48000, 2),
            supportsExclusive: true);

        var renderDev = new AudioDeviceInfo(
            "mock-render-default",
            "Mock Default Render",
            "Mock Audio Adapter",
            AudioDeviceFlow.Render,
            AudioFormat.Canonical(48000, 2),
            supportsExclusive: true);

        var altRenderDev = new AudioDeviceInfo(
            "mock-render-secondary",
            "Mock Secondary Render",
            "Mock Audio Adapter",
            AudioDeviceFlow.Render,
            AudioFormat.Canonical(96000, 2),
            supportsExclusive: false);

        enumerator.RegisterDevice(captureDev, isDefault: true);
        enumerator.RegisterDevice(renderDev, isDefault: true);
        enumerator.RegisterDevice(altRenderDev, isDefault: false);

        return enumerator;
    }

    public void RegisterDevice(AudioDeviceInfo device, bool isDefault = false)
    {
        _devices[device.Id] = device;

        if (isDefault)
        {
            if (device.IsCapture)
                _defaultCaptureId = device.Id;
            else
                _defaultRenderId = device.Id;
        }

        DeviceAdded?.Invoke(this, new DeviceHotplugEventArgs(device.Id, isAdded: true));
        DeviceStateChanged?.Invoke(this, new DeviceStateChangedEventArgs(device.Id, DeviceStateChangeType.Added, device));
    }

    public bool UnregisterDevice(string deviceId)
    {
        if (_devices.TryRemove(deviceId, out var device))
        {
            if (_defaultCaptureId == deviceId) _defaultCaptureId = null;
            if (_defaultRenderId == deviceId) _defaultRenderId = null;

            DeviceRemoved?.Invoke(this, new DeviceHotplugEventArgs(deviceId, isAdded: false));
            DeviceStateChanged?.Invoke(this, new DeviceStateChangedEventArgs(deviceId, DeviceStateChangeType.Removed, device));
            return true;
        }
        return false;
    }

    public void TriggerStateChanged(string deviceId, DeviceStateChangeType changeType)
    {
        _devices.TryGetValue(deviceId, out var device);
        DeviceStateChanged?.Invoke(this, new DeviceStateChangedEventArgs(deviceId, changeType, device));
    }

    public void SetDefaultDevice(bool capture, string deviceId)
    {
        if (!_devices.ContainsKey(deviceId))
            throw new ArgumentException($"Device '{deviceId}' is not registered.", nameof(deviceId));

        if (capture)
            _defaultCaptureId = deviceId;
        else
            _defaultRenderId = deviceId;

        DefaultDeviceChanged?.Invoke(this, new DefaultDeviceChangedEventArgs(capture, AudioDeviceRole.Multimedia, deviceId));
    }

    public IReadOnlyList<AudioDeviceInfo> GetActiveDevices(bool capture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _devices.Values
            .Where(d => d.IsCapture == capture)
            .ToList();
    }

    public AudioDeviceInfo? GetDefaultDevice(bool capture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var targetId = capture ? _defaultCaptureId : _defaultRenderId;
        if (targetId != null && _devices.TryGetValue(targetId, out var device))
            return device;

        return _devices.Values.FirstOrDefault(d => d.IsCapture == capture);
    }

    public AudioDeviceInfo? GetDeviceById(string id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _devices.TryGetValue(id, out var device);
        return device;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _devices.Clear();
            _disposed = true;
        }
    }
}
