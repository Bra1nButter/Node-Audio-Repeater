using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class NodeViewModel
{
    private string _deviceId = string.Empty;
    private string _deviceDisplayName = string.Empty;
    private AudioDeviceInfo? _selectedDevice;
    private bool _isSyncingDevices;

    public ObservableCollection<AudioDeviceInfo> AvailableDevices { get; } = [];
    public ObservableCollection<AudioDeviceInfo> AvailableCaptureDevices { get; } = [];
    public ObservableCollection<AudioDeviceInfo> AvailableRenderDevices { get; } = [];

    public AudioDeviceInfo? SelectedDevice
    {
        get
        {
            if (string.IsNullOrEmpty(_deviceId))
                return null;

            var match = FindMatchingDevice(_deviceId);
            if (match != null)
                return match;

            if (AvailableDevices.Count == 0 &&
                AvailableCaptureDevices.Count == 0 &&
                AvailableRenderDevices.Count == 0 &&
                _selectedDevice != null &&
                string.Equals(_selectedDevice.Id, _deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return _selectedDevice;
            }

            return null;
        }
        set
        {
            if (_hasError && !_isUpdatingFromStore) ClearError();

            if (value == null)
            {
                _selectedDevice = null;
                if (!string.IsNullOrEmpty(_deviceId))
                {
                    _deviceId = string.Empty;
                    OnPropertyChanged(nameof(DeviceId));
                    OnPropertyChanged(nameof(SelectedDevice));
                    if (!_isUpdatingFromStore)
                        OnChanged?.Invoke();
                }
                return;
            }

            _selectedDevice = value;
            bool idChanged = !string.Equals(_deviceId, value.Id, StringComparison.Ordinal);
            _deviceId = value.Id;
            DeviceDisplayName = value.Name;
            if (idChanged)
            {
                OnPropertyChanged(nameof(DeviceId));
            }
            OnPropertyChanged(nameof(SelectedDevice));
            if (!_isUpdatingFromStore)
                OnChanged?.Invoke();
        }
    }

    public string DeviceId
    {
        get => _deviceId;
        set
        {
            if (_hasError && !_isUpdatingFromStore) ClearError();
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _deviceId, normalized))
            {
                var match = FindMatchingDevice(normalized);
                _selectedDevice = match;
                if (match != null)
                {
                    DeviceDisplayName = match.Name;
                }
                OnPropertyChanged(nameof(SelectedDevice));
                if (!_isUpdatingFromStore)
                    OnChanged?.Invoke();
            }
        }
    }

    public string DeviceDisplayName
    {
        get => _deviceDisplayName;
        set => SetProperty(ref _deviceDisplayName, value ?? string.Empty);
    }

    public void SyncAvailableDevices(
        IEnumerable<AudioDeviceInfo> captureDevices,
        IEnumerable<AudioDeviceInfo> renderDevices)
    {
        if (_isSyncingDevices) return;
        _isSyncingDevices = true;
        try
        {
            ReplaceCollectionItems(AvailableCaptureDevices, captureDevices);
            ReplaceCollectionItems(AvailableRenderDevices, renderDevices);

            if (IsInputDevice)
            {
                ReplaceCollectionItems(AvailableDevices, AvailableCaptureDevices);
            }
            else if (IsOutputDevice)
            {
                ReplaceCollectionItems(AvailableDevices, AvailableRenderDevices);
            }
            else
            {
                AvailableDevices.Clear();
            }

            var match = FindMatchingDevice(_deviceId);
            _selectedDevice = match;
            if (match != null && string.IsNullOrWhiteSpace(_deviceDisplayName))
            {
                DeviceDisplayName = match.Name;
            }
            OnPropertyChanged(nameof(SelectedDevice));
        }
        finally
        {
            _isSyncingDevices = false;
        }
    }

    private void OnAvailableDevicesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncingDevices) return;
        _isSyncingDevices = true;
        try
        {
            if (IsInputDevice)
            {
                ReplaceCollectionItems(AvailableCaptureDevices, AvailableDevices);
            }
            else if (IsOutputDevice)
            {
                ReplaceCollectionItems(AvailableRenderDevices, AvailableDevices);
            }

            var match = FindMatchingDevice(_deviceId);
            if (match != null)
            {
                _selectedDevice = match;
                if (string.IsNullOrWhiteSpace(_deviceDisplayName))
                    DeviceDisplayName = match.Name;
            }
            OnPropertyChanged(nameof(SelectedDevice));
        }
        finally
        {
            _isSyncingDevices = false;
        }
    }

    private void OnAvailableCaptureDevicesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncingDevices) return;
        _isSyncingDevices = true;
        try
        {
            if (IsInputDevice)
            {
                ReplaceCollectionItems(AvailableDevices, AvailableCaptureDevices);
                var match = FindMatchingDevice(_deviceId);
                if (match != null)
                {
                    _selectedDevice = match;
                    if (string.IsNullOrWhiteSpace(_deviceDisplayName))
                        DeviceDisplayName = match.Name;
                }
                OnPropertyChanged(nameof(SelectedDevice));
            }
        }
        finally
        {
            _isSyncingDevices = false;
        }
    }

    private void OnAvailableRenderDevicesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncingDevices) return;
        _isSyncingDevices = true;
        try
        {
            if (IsOutputDevice)
            {
                ReplaceCollectionItems(AvailableDevices, AvailableRenderDevices);
                var match = FindMatchingDevice(_deviceId);
                if (match != null)
                {
                    _selectedDevice = match;
                    if (string.IsNullOrWhiteSpace(_deviceDisplayName))
                        DeviceDisplayName = match.Name;
                }
                OnPropertyChanged(nameof(SelectedDevice));
            }
        }
        finally
        {
            _isSyncingDevices = false;
        }
    }

    private void SyncRoleDevicesFromSpecificLists()
    {
        if (_isSyncingDevices) return;
        _isSyncingDevices = true;
        try
        {
            if (IsInputDevice)
                ReplaceCollectionItems(AvailableDevices, AvailableCaptureDevices);
            else if (IsOutputDevice)
                ReplaceCollectionItems(AvailableDevices, AvailableRenderDevices);
            else
                AvailableDevices.Clear();

            OnPropertyChanged(nameof(SelectedDevice));
        }
        finally
        {
            _isSyncingDevices = false;
        }
    }

    private static void ReplaceCollectionItems(
        ObservableCollection<AudioDeviceInfo> target,
        IEnumerable<AudioDeviceInfo> source)
    {
        var list = source?.ToList() ?? [];
        target.Clear();
        foreach (var item in list)
        {
            target.Add(item);
        }
    }

    private AudioDeviceInfo? FindMatchingDevice(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        if (IsInputDevice)
        {
            return AvailableCaptureDevices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
                ?? AvailableDevices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        if (IsOutputDevice)
        {
            return AvailableRenderDevices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
                ?? AvailableDevices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        return AvailableDevices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? AvailableCaptureDevices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? AvailableRenderDevices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
    }
}