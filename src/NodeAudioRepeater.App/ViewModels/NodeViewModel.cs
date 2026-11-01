using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.ViewModels;

public enum NodeAlertState
{
    None = 0,
    XrunWarning = 1,
    Error = 2
}

public sealed class NodeViewModel : ViewModelBase
{
    public const double PeakMeterTrackWidth = 240.0;
    public const double MinimapScale = 0.08;
    public const double XrunWarningDurationSeconds = 5.0;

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
    private bool _exclusiveMode;
    private QualityMode _qualityMode = QualityMode.Manual;
    private bool _enableLimiter;
    private string _deviceId = string.Empty;
    private string _deviceDisplayName = string.Empty;
    private AudioDeviceInfo? _selectedDevice;
    private float _peakLevel;
    private bool _isSelected;
    private bool _isSyncingDevices;

    // Диагностика, ошибки и счетчики XRun
    private bool _hasError;
    private string? _errorMessage;
    private bool _hasXrunWarning;
    private long _nodeUnderruns;
    private long _nodeOverruns;
    private long _lastObservedTotalXruns;

    public static int[] AvailableSampleRates => [44100, 48000, 96000, 192000];
    public static int[] AvailableBitDepths => [16, 24, 32];
    public static int[] AvailableChannels => [1, 2, 6, 8];
    public static int[] AvailableBufferSizes => [64, 128, 256, 512, 1024];
    public static QualityMode[] AvailableQualityModes => [QualityMode.Manual, QualityMode.AutoWorstSource, QualityMode.AutoBestSource];

    public Action? OnChanged { get; set; }
    public Action<NodeViewModel>? OnDuplicateRequested { get; set; }
    public Action<NodeViewModel>? OnDisconnectAllRequested { get; set; }
    public Action<NodeViewModel>? OnDeleteRequested { get; set; }
    public Action<NodeViewModel>? OnRestartRequested { get; set; }

    public RelayCommand ToggleMuteCommand { get; }
    public RelayCommand ResetVolumeCommand { get; }
    public RelayCommand DuplicateNodeCommand { get; }
    public RelayCommand DisconnectNodeCommand { get; }
    public RelayCommand DeleteNodeCommand { get; }
    public RelayCommand RestartNodeCommand { get; }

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
                OnPropertyChanged(nameof(NodeTypeDisplayText));
                SyncRoleDevicesFromSpecificLists();
            }
        }
    }

    public bool IsDeviceNode => _nodeType == AudioNodeType.InputDevice || _nodeType == AudioNodeType.OutputDevice;
    public bool IsInputDevice => _nodeType == AudioNodeType.InputDevice;
    public bool IsOutputDevice => _nodeType == AudioNodeType.OutputDevice;
    public bool IsMixerNode => _nodeType == AudioNodeType.Mixer;

    public string NodeTypeDisplayText => _nodeType switch
    {
        AudioNodeType.InputDevice => "Вход (Capture)",
        AudioNodeType.OutputDevice => "Выход (Render)",
        AudioNodeType.Mixer => "Повторитель / Микшер",
        _ => "Узел"
    };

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
            if (_hasError) ClearError();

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
                OnPropertyChanged(nameof(MinimapX));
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
                OnPropertyChanged(nameof(MinimapY));
                OnChanged?.Invoke();
            }
        }
    }

    public double MinimapX => _x * MinimapScale;
    public double MinimapY => _y * MinimapScale;
    public double MinimapWidth => 260.0 * MinimapScale;
    public double MinimapHeight => 170.0 * MinimapScale;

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
            {
                OnPropertyChanged(nameof(MuteButtonText));
                OnChanged?.Invoke();
            }
        }
    }

    public string MuteButtonText => _isMuted ? "🔇 MUTE" : "🔊 ON";

    public int SampleRate
    {
        get => _sampleRate;
        set
        {
            if (_hasError) ClearError();
            int valid = value > 0 ? value : 48000;
            if (SetProperty(ref _sampleRate, valid))
            {
                OnPropertyChanged(nameof(LatencyMsText));
                OnPropertyChanged(nameof(FormatSummaryText));
                OnChanged?.Invoke();
            }
        }
    }

    public int BitDepth
    {
        get => _bitDepth;
        set
        {
            if (_hasError) ClearError();
            int valid = (value is 16 or 24 or 32) ? value : 32;
            if (SetProperty(ref _bitDepth, valid))
            {
                OnPropertyChanged(nameof(FormatSummaryText));
                OnChanged?.Invoke();
            }
        }
    }

    public int Channels
    {
        get => _channels;
        set
        {
            if (_hasError) ClearError();
            int valid = Math.Clamp(value, 1, 32);
            if (SetProperty(ref _channels, valid))
            {
                OnPropertyChanged(nameof(ChannelsText));
                OnPropertyChanged(nameof(FormatSummaryText));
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

    public string FormatSummaryText => $"{_sampleRate} Гц | {_bitDepth} бит | {ChannelsText}";

    public int BufferFrameSize
    {
        get => _bufferFrameSize;
        set
        {
            if (_hasError) ClearError();
            int valid = Math.Clamp(value, 16, 8192);
            if (SetProperty(ref _bufferFrameSize, valid))
            {
                OnPropertyChanged(nameof(LatencyMsText));
                OnChanged?.Invoke();
            }
        }
    }

    public bool ExclusiveMode
    {
        get => _exclusiveMode;
        set
        {
            if (_hasError) ClearError();
            if (SetProperty(ref _exclusiveMode, value))
                OnChanged?.Invoke();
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
            if (_hasError) ClearError();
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

    // Состояния тревоги, ошибок и XRun
    public bool HasError => _hasError;
    public string? ErrorMessage => _errorMessage;
    public bool HasXrunWarning => _hasXrunWarning;
    public long NodeUnderruns => _nodeUnderruns;
    public long NodeOverruns => _nodeOverruns;
    public DateTimeOffset? LastXrunTimestamp { get; private set; }

    public NodeAlertState AlertState => _hasError
        ? NodeAlertState.Error
        : (_hasXrunWarning ? NodeAlertState.XrunWarning : NodeAlertState.None);

    public bool HasAnyAlert => AlertState != NodeAlertState.None;

    public string? AlertBannerText
    {
        get
        {
            if (_hasError)
                return _errorMessage ?? "Ошибка аудиоузла";
            if (_hasXrunWarning)
                return $"XRun: опуст. {_nodeUnderruns} / переполн. {_nodeOverruns}";
            return null;
        }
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

        ToggleMuteCommand = new RelayCommand(() => IsMuted = !IsMuted);
        ResetVolumeCommand = new RelayCommand(() => Volume = 1.0f);
        DuplicateNodeCommand = new RelayCommand(() => OnDuplicateRequested?.Invoke(this));
        DisconnectNodeCommand = new RelayCommand(() => OnDisconnectAllRequested?.Invoke(this));
        DeleteNodeCommand = new RelayCommand(() => OnDeleteRequested?.Invoke(this));
        RestartNodeCommand = new RelayCommand(() => OnRestartRequested?.Invoke(this));

        AvailableDevices.CollectionChanged += OnAvailableDevicesCollectionChanged;
        AvailableCaptureDevices.CollectionChanged += OnAvailableCaptureDevicesCollectionChanged;
        AvailableRenderDevices.CollectionChanged += OnAvailableRenderDevicesCollectionChanged;

        InitializePins();
        UpdatePinPositions();
    }

    public void SetError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            ClearError();
            return;
        }

        bool errChanged = SetProperty(ref _errorMessage, message, nameof(ErrorMessage));
        bool flagChanged = SetProperty(ref _hasError, true, nameof(HasError));
        if (errChanged || flagChanged)
        {
            NotifyAlertStateChanged();
        }
    }

    public void ClearError()
    {
        bool errChanged = SetProperty(ref _errorMessage, null, nameof(ErrorMessage));
        bool flagChanged = SetProperty(ref _hasError, false, nameof(HasError));
        if (errChanged || flagChanged)
        {
            NotifyAlertStateChanged();
        }
    }

    public void UpdateXrunState(long underruns, long overruns, DateTimeOffset now)
    {
        long safeUnderruns = Math.Max(0, underruns);
        long safeOverruns = Math.Max(0, overruns);
        long total = safeUnderruns + safeOverruns;

        SetProperty(ref _nodeUnderruns, safeUnderruns, nameof(NodeUnderruns));
        SetProperty(ref _nodeOverruns, safeOverruns, nameof(NodeOverruns));

        if (total > _lastObservedTotalXruns)
        {
            _lastObservedTotalXruns = total;
            LastXrunTimestamp = now;
            if (SetProperty(ref _hasXrunWarning, true, nameof(HasXrunWarning)))
            {
                NotifyAlertStateChanged();
            }
            else
            {
                OnPropertyChanged(nameof(AlertBannerText));
            }
        }
        else if (total < _lastObservedTotalXruns)
        {
            _lastObservedTotalXruns = total;
            if (total == 0)
            {
                ClearXrunWarning();
            }
        }
        else if (_hasXrunWarning && LastXrunTimestamp.HasValue)
        {
            if ((now - LastXrunTimestamp.Value).TotalSeconds >= XrunWarningDurationSeconds)
            {
                ClearXrunWarning();
            }
        }
    }

    public void ClearXrunWarning()
    {
        LastXrunTimestamp = null;
        if (SetProperty(ref _hasXrunWarning, false, nameof(HasXrunWarning)))
        {
            NotifyAlertStateChanged();
        }
    }

    public void ResetDiagnostics()
    {
        _lastObservedTotalXruns = 0;
        SetProperty(ref _nodeUnderruns, 0, nameof(NodeUnderruns));
        SetProperty(ref _nodeOverruns, 0, nameof(NodeOverruns));
        ClearXrunWarning();
        ClearError();
    }

    private void NotifyAlertStateChanged()
    {
        OnPropertyChanged(nameof(AlertState));
        OnPropertyChanged(nameof(HasAnyAlert));
        OnPropertyChanged(nameof(AlertBannerText));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasXrunWarning));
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