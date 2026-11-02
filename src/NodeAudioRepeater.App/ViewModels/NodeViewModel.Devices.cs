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

            if (_selectedDevice != null &&
                string.Equals(_selectedDevice.Id, _deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return _selectedDevice;
            }

            return null;
        }
        set
        {
            if (_isSyncingDevices)
                return;

            // Ignore null assignments triggered by WPF ComboBox when ItemsSource is refreshed or re-bound
            if (value == null)
                return;

            if (_hasError && !_isUpdatingFromStore) ClearError();

            _selectedDevice = value;
            bool idChanged = !string.Equals(_deviceId, value.Id, StringComparison.Ordinal);
            _deviceId = value.Id;
            DeviceDisplayName = value.Name;

            // Apply authentic Windows system format of the selected hardware endpoint
            if (IsDeviceNode && value.DefaultFormat != null)
            {
                _sampleRate = value.DefaultFormat.SampleRate;
                _bitDepth = value.DefaultFormat.BitDepth;
                _channels = value.DefaultFormat.Channels;
                OnPropertyChanged(nameof(SampleRate));
                OnPropertyChanged(nameof(BitDepth));
                OnPropertyChanged(nameof(Channels));
                OnPropertyChanged(nameof(ChannelsText));
                OnPropertyChanged(nameof(FormatSummaryText));
                OnPropertyChanged(nameof(LatencyMsText));
            }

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
                    if (IsDeviceNode && match.DefaultFormat != null && !_isUpdatingFromStore)
                    {
                        _sampleRate = match.DefaultFormat.SampleRate;
                        _bitDepth = match.DefaultFormat.BitDepth;
                        _channels = match.DefaultFormat.Channels;
                        OnPropertyChanged(nameof(SampleRate));
                        OnPropertyChanged(nameof(BitDepth));
                        OnPropertyChanged(nameof(Channels));
                        OnPropertyChanged(nameof(ChannelsText));
                        OnPropertyChanged(nameof(FormatSummaryText));
                        OnPropertyChanged(nameof(LatencyMsText));
                    }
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
            ReplaceCollectionItemsDifferential(AvailableCaptureDevices, captureDevices);
            ReplaceCollectionItemsDifferential(AvailableRenderDevices, renderDevices);

            if (IsInputDevice)
            {
                ReplaceCollectionItemsDifferential(AvailableDevices, AvailableCaptureDevices);
            }
            else if (IsOutputDevice)
            {
                ReplaceCollectionItemsDifferential(AvailableDevices, AvailableRenderDevices);
            }
            else
            {
                AvailableDevices.Clear();
            }

            var match = FindMatchingDevice(_deviceId);
            if (match != null)
            {
                _selectedDevice = match;
                if (string.IsNullOrWhiteSpace(_deviceDisplayName))
                {
                    DeviceDisplayName = match.Name;
                }
                if (IsDeviceNode && match.DefaultFormat != null)
                {
                    _sampleRate = match.DefaultFormat.SampleRate;
                    _bitDepth = match.DefaultFormat.BitDepth;
                    _channels = match.DefaultFormat.Channels;
                    OnPropertyChanged(nameof(SampleRate));
                    OnPropertyChanged(nameof(BitDepth));
                    OnPropertyChanged(nameof(Channels));
                    OnPropertyChanged(nameof(ChannelsText));
                    OnPropertyChanged(nameof(FormatSummaryText));
                    OnPropertyChanged(nameof(LatencyMsText));
                }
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
                ReplaceCollectionItemsDifferential(AvailableCaptureDevices, AvailableDevices);
            }
            else if (IsOutputDevice)
            {
                ReplaceCollectionItemsDifferential(AvailableRenderDevices, AvailableDevices);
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
                ReplaceCollectionItemsDifferential(AvailableDevices, AvailableCaptureDevices);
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
                ReplaceCollectionItemsDifferential(AvailableDevices, AvailableRenderDevices);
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
                ReplaceCollectionItemsDifferential(AvailableDevices, AvailableCaptureDevices);
            else if (IsOutputDevice)
                ReplaceCollectionItemsDifferential(AvailableDevices, AvailableRenderDevices);
            else
                AvailableDevices.Clear();

            OnPropertyChanged(nameof(SelectedDevice));
        }
        finally
        {
            _isSyncingDevices = false;
        }
    }

    /// <summary>
    /// Updates target collection without calling Clear() so WPF ComboBox never loses its SelectedItem.
    /// </summary>
    private static void ReplaceCollectionItemsDifferential(
        ObservableCollection<AudioDeviceInfo> target,
        IEnumerable<AudioDeviceInfo> source)
    {
        var list = source?.ToList() ?? [];
        var sourceIds = new HashSet<string>(list.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);

        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!sourceIds.Contains(target[i].Id))
            {
                target.RemoveAt(i);
            }
        }

        for (int i = 0; i < list.Count; i++)
        {
            var item = list[i];
            var existingIdx = -1;
            for (int j = 0; j < target.Count; j++)
            {
                if (string.Equals(target[j].Id, item.Id, StringComparison.OrdinalIgnoreCase))
                {
                    existingIdx = j;
                    break;
                }
            }

            if (existingIdx < 0)
            {
                if (i <= target.Count)
                    target.Insert(i, item);
                else
                    target.Add(item);
            }
            else if (!Equals(target[existingIdx], item))
            {
                target[existingIdx] = item;
            }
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