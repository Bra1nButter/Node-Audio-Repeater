using System;

namespace NodeAudioRepeater.Core.Models;

public enum AudioDeviceRole
{
    Console,
    Multimedia,
    Communications
}

public enum DeviceStateChangeType
{
    Added,
    Removed,
    StateChanged,
    DefaultChanged,
    Invalidated
}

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