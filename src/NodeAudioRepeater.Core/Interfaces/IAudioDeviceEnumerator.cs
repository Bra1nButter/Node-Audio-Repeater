using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Interfaces;

public interface IAudioDeviceEnumerator : IDisposable
{
    IReadOnlyList<AudioDeviceInfo> GetActiveDevices(bool capture);
    AudioDeviceInfo? GetDefaultDevice(bool capture);
    AudioDeviceInfo? GetDeviceById(string id);

    event EventHandler<DeviceStateChangedEventArgs> DeviceStateChanged;
    event EventHandler<DeviceHotplugEventArgs>? DeviceAdded;
    event EventHandler<DeviceHotplugEventArgs>? DeviceRemoved;
    event EventHandler<DefaultDeviceChangedEventArgs>? DefaultDeviceChanged;
}