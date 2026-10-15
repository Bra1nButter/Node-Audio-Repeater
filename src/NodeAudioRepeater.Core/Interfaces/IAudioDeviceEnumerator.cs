using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Interfaces;

/// <summary>
/// Service interface for enumerating and monitoring audio endpoints.
/// </summary>
public interface IAudioDeviceEnumerator : IDisposable
{
    /// <summary>
    /// Gets all currently active capture or render devices.
    /// </summary>
    IReadOnlyList<AudioDeviceInfo> GetActiveDevices(bool capture);

    /// <summary>
    /// Gets the default audio endpoint for capture or render.
    /// </summary>
    AudioDeviceInfo? GetDefaultDevice(bool capture);

    /// <summary>
    /// Gets an audio endpoint by its unique identifier.
    /// </summary>
    AudioDeviceInfo? GetDeviceById(string id);

    /// <summary>
    /// Event triggered when an audio device changes state.
    /// </summary>
    event EventHandler<DeviceStateChangedEventArgs> DeviceStateChanged;

    /// <summary>
    /// Event triggered when an audio endpoint is attached/added.
    /// </summary>
    event EventHandler<DeviceHotplugEventArgs>? DeviceAdded;

    /// <summary>
    /// Event triggered when an audio endpoint is detached/removed.
    /// </summary>
    event EventHandler<DeviceHotplugEventArgs>? DeviceRemoved;

    /// <summary>
    /// Event triggered when the default system audio endpoint changes.
    /// </summary>
    event EventHandler<DefaultDeviceChangedEventArgs>? DefaultDeviceChanged;
}
