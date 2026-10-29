using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.ViewModels;

public sealed class NodeViewModel : ViewModelBase
{
    private string _id;
    private string _name;
    private AudioNodeType _nodeType;
    private double _x;
    private double _y;
    private float _volume = 1.0f;
    private bool _isMuted;
    private int _sampleRate = 48000;
    private int _bitDepth = 32;
    private int _channels = 2;
    private int _bufferFrameSize = 128;
    private QualityMode _qualityMode = QualityMode.Manual;
    private bool _enableLimiter;
    private string _deviceId = string.Empty;
    private string _deviceDisplayName = string.Empty;
    private AudioDeviceInfo? _selectedDevice;
    private float _peakLevel;
    private bool _isSelected;
    private bool _isSyncingDevices;

    public Action? OnChanged { get; set; }

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
                OnChanged?.Invoke();
        }
    }

    public AudioNodeType NodeType
    {
        get => _nodeType;
        set
        {
            if (SetProperty(ref _nodeType, value))
            {
                OnPropertyChanged(nameof(IsDeviceNode));
                OnPropertyChanged(nameof(IsInputDevice));
                OnPropertyChanged(nameof(IsOutputDevice));
                OnPropertyChanged(nameof(IsMixerNode));
                SyncRoleDevicesFromSpecificLists();
            }
        }
    }

    public bool IsDeviceNode => _nodeType == AudioNodeType.InputDevice || _nodeType == AudioNodeType.OutputDevice;
    public bool IsInputDevice => _nodeType == AudioNodeType.InputDevice;
    public bool IsOutputDevice => _nodeType == AudioNodeType.OutputDevice;
    public bool IsMixerNode => _nodeType == AudioNodeType.Mixer;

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
            if (value == null)
            {
                _selectedDevice = null;
                if (!string.IsNullOrEmpty(_deviceId))
                {
                    _deviceId = string.Empty;
                    OnPropertyChanged(nameof(DeviceId));
                    OnPropertyChanged(nameof(SelectedDevice));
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
            OnChanged?.Invoke();
        }
    }

    public double X
    {
        get => _x;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return;
            if (SetProperty(ref _x, value))
            {
                UpdatePinPositions();
                OnChanged?.Invoke();
            }
        }
    }

    public double Y
    {
        get => _y;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return;
            if (SetProperty(ref _y, value))
            {
                UpdatePinPositions();
                OnChanged?.Invoke();
            }
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            float safeValue = float.IsNaN(value) ? 0.0f : (float.IsPositiveInfinity(value) ? 2.0f : (float.IsNegativeInfinity(value) ? 0.0f : value));
            float clamped = Math.Clamp(safeValue, 0.0f, 2.0f);
            if (SetProperty(ref _volume, clamped))
            {
                OnPropertyChanged(nameof(VolumePercentText));
                OnPropertyChanged(nameof(VolumeDecibelsText));
                OnChanged?.Invoke();
            }
        }
    }

    public string VolumePercentText => $"{(int)Math.Round(_volume * 100)}%";
    public string VolumeDecibelsText => _volume <= 0.0001f ? "-∞ dB" : $"{20.0 * Math.Log10(_volume):+0.0;-0.0;0.0} dB";

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (SetProperty(ref _isMuted, value))
                OnChanged?.Invoke();
        }
    }

    public int SampleRate
    {
        get => _sampleRate;
        set
        {
            if (SetProperty(ref _sampleRate, value))
            {
                OnPropertyChanged(nameof(LatencyMsText));
                OnChanged?.Invoke();
            }
        }
    }

    public int BitDepth
    {
        get => _bitDepth;
        set
        {
            if (SetProperty(ref _bitDepth, value))
                OnChanged?.Invoke();
        }
    }

    public int Channels
    {
        get => _channels;
        set
        {
            if (SetProperty(ref _channels, value))
            {
                OnPropertyChanged(nameof(ChannelsText));
                OnChanged?.Invoke();
            }
        }
    }

    public string ChannelsText => _channels switch
    {
        1 => "Mono (1ch)",
        2 => "Stereo (2ch)",
        6 => "5.1 Surround (6ch)",
        8 => "7.1 Surround (8ch)",
        _ => $"{_channels}ch"
    };

    public int BufferFrameSize
    {
        get => _bufferFrameSize;
        set
        {
            if (SetProperty(ref _bufferFrameSize, value))
            {
                OnPropertyChanged(nameof(LatencyMsText));
                OnChanged?.Invoke();
            }
        }
    }

    public string LatencyMsText => _sampleRate > 0 ? $"{((double)_bufferFrameSize / _sampleRate * 1000.0):0.0} ms" : "2.7 ms";

    public QualityMode QualityMode
    {
        get => _qualityMode;
        set
        {
            if (SetProperty(ref _qualityMode, value))
                OnChanged?.Invoke();
        }
    }

    public bool EnableLimiter
    {
        get => _enableLimiter;
        set
        {
            if (SetProperty(ref _enableLimiter, value))
                OnChanged?.Invoke();
        }
    }

    public string DeviceId
    {
        get => _deviceId;
        set
        {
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
                OnChanged?.Invoke();
            }
        }
    }

    public string DeviceDisplayName
    {
        get => _deviceDisplayName;
        set => SetProperty(ref _deviceDisplayName, value ?? string.Empty);
    }

    public const double PeakMeterTrackWidth = 240.0;

    public float PeakLevel
    {
        get => _peakLevel;
        set
        {
            float safeValue = (float.IsNaN(value) || float.IsNegativeInfinity(value) || value < 0f)
                ? 0f
                : (float.IsPositiveInfinity(value) ? 1.5f : value);

            if (SetProperty(ref _peakLevel, safeValue))
            {
                OnPropertyChanged(nameof(PeakLevelWidth));
                OnPropertyChanged(nameof(PeakLevelWidthPercent));
            }
        }
    }

    /// <summary>
    /// Real width of the peak indicator bar in DIP (0.0 to 240.0).
    /// At max signal (>= 1.0) fills 100% of the available track width.
    /// </summary>
    public double PeakLevelWidth
    {
        get
        {
            double level = (double.IsNaN(_peakLevel) || double.IsInfinity(_peakLevel))
                ? 0.0
                : Math.Clamp((double)_peakLevel, 0.0, 1.0);
            return level * PeakMeterTrackWidth;
        }
    }

    /// <summary>
    /// Peak level in percent [0.0, 100.0].
    /// </summary>
    public double PeakLevelWidthPercent
    {
        get
        {
            double level = (double.IsNaN(_peakLevel) || double.IsInfinity(_peakLevel))
                ? 0.0
                : Math.Clamp((double)_peakLevel, 0.0, 1.0);
            return level * 100.0;
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public ObservableCollection<NodePinViewModel> InputPins { get; } = [];
    public ObservableCollection<NodePinViewModel> OutputPins { get; } = [];

    public NodeViewModel(string id, string name, AudioNodeType nodeType, double x = 100, double y = 100)
    {
        _id = id;
        _name = name;
        _nodeType = nodeType;
        _x = double.IsNaN(x) || double.IsInfinity(x) ? 100 : x;
        _y = double.IsNaN(y) || double.IsInfinity(y) ? 100 : y;

        AvailableDevices.CollectionChanged += OnAvailableDevicesCollectionChanged;
        AvailableCaptureDevices.CollectionChanged += OnAvailableCaptureDevicesCollectionChanged;
        AvailableRenderDevices.CollectionChanged += OnAvailableRenderDevicesCollectionChanged;

        InitializePins();
        UpdatePinPositions();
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

    private void InitializePins()
    {
        InputPins.Clear();
        OutputPins.Clear();

        switch (_nodeType)
        {
            case AudioNodeType.InputDevice:
                OutputPins.Add(new NodePinViewModel(this, "out-main", "Out", isInput: false));
                break;

            case AudioNodeType.OutputDevice:
                InputPins.Add(new NodePinViewModel(this, "in-main", "In", isInput: true));
                break;

            case AudioNodeType.Mixer:
            default:
                InputPins.Add(new NodePinViewModel(this, "in-1", "In A", isInput: true));
                InputPins.Add(new NodePinViewModel(this, "in-2", "In B", isInput: true));
                OutputPins.Add(new NodePinViewModel(this, "out-1", "Out A", isInput: false));
                OutputPins.Add(new NodePinViewModel(this, "out-2", "Out B", isInput: false));
                break;
        }
    }

    public void UpdatePinPositions()
    {
        const double nodeWidth = 260.0;
        const double headerHeight = 44.0;
        const double pinRowHeight = 24.0;

        for (int i = 0; i < InputPins.Count; i++)
        {
            InputPins[i].X = _x;
            InputPins[i].Y = _y + headerHeight + (i * pinRowHeight) + 12;
        }

        for (int i = 0; i < OutputPins.Count; i++)
        {
            OutputPins[i].X = _x + nodeWidth;
            OutputPins[i].Y = _y + headerHeight + (i * pinRowHeight) + 12;
        }
    }
}