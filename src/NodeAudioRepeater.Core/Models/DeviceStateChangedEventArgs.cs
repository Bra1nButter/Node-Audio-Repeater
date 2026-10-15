using System;

namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Operational role of an audio device.
/// </summary>
public enum AudioDeviceRole
{
    Console,
    Multimedia,
    Communications
}

/// <summary>
/// Types of device state changes.
/// </summary>
public enum DeviceStateChangeType
{
    Added,
    Removed,
    StateChanged,
    DefaultChanged,
    Invalidated
}

/// <summary>
/// Event arguments for device state modifications.
/// </summary>
public sealed class DeviceStateChangedEventArgs : EventArgs
{
    public string DeviceId { get; }
    public DeviceStateChangeType ChangeType { get; }
    public AudioDeviceInfo? DeviceInfo { get; }

    public DeviceStateChangedEventArgs(string deviceId, DeviceStateChangeType changeType, AudioDeviceInfo? deviceInfo = null)
    {
        DeviceId = deviceId;
        ChangeType = changeType;
        DeviceInfo = deviceInfo;
    }
}

/// <summary>
/// Event arguments for device connection or removal.
/// </summary>
public sealed class DeviceHotplugEventArgs : EventArgs
{
    public string DeviceId { get; }
    public bool IsAdded { get; }

    public DeviceHotplugEventArgs(string deviceId, bool isAdded)
    {
        DeviceId = deviceId;
        IsAdded = isAdded;
    }
}

/// <summary>
/// Event arguments when the system default audio endpoint changes.
/// </summary>
public sealed class DefaultDeviceChangedEventArgs : EventArgs
{
    public bool IsCapture { get; }
    public AudioDeviceRole Role { get; }
    public string DefaultDeviceId { get; }

    public DefaultDeviceChangedEventArgs(bool isCapture, AudioDeviceRole role, string defaultDeviceId)
    {
        IsCapture = isCapture;
        Role = role;
        DefaultDeviceId = defaultDeviceId;
    }
}
