using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

/// <summary>
/// ViewModel projecting a single AudioNode from the Central State Store onto the Canvas and Table views.
/// Supports dynamic X+1 pins, up to 400% gain on repeaters, and per-node buffer policies (Global / Auto / Manual 64..2048)
/// with live runtime highlight when AutoBufferSupervisor adjusts or relaxes the node.
/// </summary>
public sealed partial class NodeViewModel : ViewModelBase
{
    public const double NodeCardWidth = 292.0;
    public const double PeakMeterTrackWidth = 268.0;
    public const double MinMeterDb = -48.0;
    public const double MinimapScale = 0.08;
    public const double XrunWarningDurationSeconds = 5.0;
    public const double PeakHoldDurationSeconds = 5.0;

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
    private int _manualBufferFrameSize = 128;
    private int _activeHardwareBufferFrames;
    private NodeBufferMode _bufferMode = NodeBufferMode.Global;
    private BufferOptionItem _selectedBufferOption = BufferOptionItem.GlobalOption;
    private bool _isGlobalAutoBufferActive;
    private bool _isAutoBufferAdjusted;
    private int _autoAdjustedExtraCushionMs;
    private string? _autoBufferAdjustmentTooltip;
    private bool _exclusiveMode;
    private QualityMode _qualityMode = QualityMode.AutoBestSource;
    private bool _enableLimiter = true;
    private bool _enableKeepAlive;
    private bool _isSelected;
    private bool _isUpdatingFromStore;
    private bool _isApplyingResolvedBuffer;

    public static int[] AvailableSampleRates => [44100, 48000, 96000, 192000];
    public static int[] AvailableBitDepths => [16, 24, 32];
    public static int[] AvailableChannels => [1, 2, 6, 8];
    public static int[] AvailableBufferSizes => [64, 128, 256, 512, 1024, 2048];
    public static IReadOnlyList<BufferOptionItem> NodeBufferOptions => BufferOptionItem.NodeOptions;
    public static QualityMode[] AvailableQualityModes => [QualityMode.Manual, QualityMode.AutoWorstSource, QualityMode.AutoBestSource];

    public Action? OnChanged { get; set; }
    public Action<NodeViewModel>? OnDuplicateRequested { get; set; }
    public Action<NodeViewModel>? OnDisconnectAllRequested { get; set; }
    public Action<NodeViewModel>? OnDeleteRequested { get; set; }
    public Action<NodeViewModel>? OnRestartRequested { get; set; }
    public Action<NodeViewModel>? OnResetAutoBufferRequested { get; set; }

    public RelayCommand ToggleMuteCommand { get; }
    public RelayCommand ToggleKeepAliveCommand { get; }
    public RelayCommand ResetVolumeCommand { get; }
    public RelayCommand DuplicateNodeCommand { get; }
    public RelayCommand DisconnectNodeCommand { get; }
    public RelayCommand DeleteNodeCommand { get; }
    public RelayCommand RestartNodeCommand { get; }
    public RelayCommand ResetAutoBufferCommand { get; }

    public double VisualHeight { get; set; } = 260.0;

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
            if (SetProperty(ref _name, value) && !_isUpdatingFromStore)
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
                OnPropertyChanged(nameof(IsManualQualityMode));
                OnPropertyChanged(nameof(IsAutoQualityMode));
                OnPropertyChanged(nameof(IsReadOnlyFormatNode));
                OnPropertyChanged(nameof(IsEffectiveAutoBuffer));
                OnPropertyChanged(nameof(MaxVolume));
                OnPropertyChanged(nameof(NodeTypeDisplayText));
                OnPropertyChanged(nameof(LatencyMsText));
                SyncRoleDevicesFromSpecificLists();
            }
        }
    }

    public bool IsDeviceNode => _nodeType == AudioNodeType.InputDevice || _nodeType == AudioNodeType.OutputDevice;
    public bool IsInputDevice => _nodeType == AudioNodeType.InputDevice;
    public bool IsOutputDevice => _nodeType == AudioNodeType.OutputDevice;
    public bool IsMixerNode => _nodeType == AudioNodeType.Mixer;
    public bool IsManualQualityMode => IsMixerNode && _qualityMode == QualityMode.Manual;
    public bool IsAutoQualityMode => IsMixerNode && _qualityMode != QualityMode.Manual;
    public bool IsReadOnlyFormatNode => !IsManualQualityMode;
    public double MaxVolume => IsMixerNode ? 4.0 : 2.0;

    public string NodeTypeDisplayText => _nodeType switch
    {
        AudioNodeType.InputDevice => "Вход (Capture)",
        AudioNodeType.OutputDevice => "Выход (Render)",
        AudioNodeType.Mixer => "Повторитель / Микшер",
        _ => "Узел"
    };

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
                if (!_isUpdatingFromStore)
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
                if (!_isUpdatingFromStore)
                    OnChanged?.Invoke();
            }
        }
    }

    public double MinimapX => _x * MinimapScale;
    public double MinimapY => _y * MinimapScale;
    public double MinimapWidth => NodeCardWidth * MinimapScale;
    public double MinimapHeight => 185.0 * MinimapScale;

    public float Volume
    {
        get => _volume;
        set
        {
            float maxVol = (float)MaxVolume;
            float safeValue = float.IsNaN(value) ? 0.0f : (float.IsPositiveInfinity(value) ? maxVol : (float.IsNegativeInfinity(value) ? 0.0f : value));
            float clamped = Math.Clamp(safeValue, 0.0f, maxVol);
            if (SetProperty(ref _volume, clamped))
            {
                OnPropertyChanged(nameof(VolumePercentText));
                OnPropertyChanged(nameof(VolumeDecibelsText));
                if (!_isUpdatingFromStore)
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
                if (!_isUpdatingFromStore)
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
            if (_hasError && !_isUpdatingFromStore) ClearError();
            int valid = value > 0 ? value : 48000;
            if (SetProperty(ref _sampleRate, valid))
            {
                OnPropertyChanged(nameof(LatencyMsText));
                OnPropertyChanged(nameof(FormatSummaryText));
                OnPropertyChanged(nameof(CompactFormatSummaryText));
                if (!_isUpdatingFromStore)
                    OnChanged?.Invoke();
            }
        }
    }

    public int BitDepth
    {
        get => _bitDepth;
        set
        {
            if (_hasError && !_isUpdatingFromStore) ClearError();
            int valid = (value is 16 or 24 or 32) ? value : 32;
            if (SetProperty(ref _bitDepth, valid))
            {
                OnPropertyChanged(nameof(FormatSummaryText));
                OnPropertyChanged(nameof(CompactFormatSummaryText));
                if (!_isUpdatingFromStore)
                    OnChanged?.Invoke();
            }
        }
    }

    public int Channels
    {
        get => _channels;
        set
        {
            if (_hasError && !_isUpdatingFromStore) ClearError();
            int valid = Math.Clamp(value, 1, 32);
            if (SetProperty(ref _channels, valid))
            {
                OnPropertyChanged(nameof(ChannelsText));
                OnPropertyChanged(nameof(FormatSummaryText));
                OnPropertyChanged(nameof(CompactFormatSummaryText));
                if (!_isUpdatingFromStore)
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

    public string CompactFormatSummaryText => $"{_sampleRate / 1000.0:0.#}кГц • {_bitDepth}б • {_channels}ch";

    public NodeBufferMode BufferMode
    {
        get => _bufferMode;
        set
        {
            if (!IsDeviceNode) return;
            if (SetProperty(ref _bufferMode, value))
            {
                if (value != NodeBufferMode.Auto && !(value == NodeBufferMode.Global && _isGlobalAutoBufferActive))
                {
                    ClearAutoBufferAdjustment();
                }

                SyncSelectedBufferOptionInternal();
                OnPropertyChanged(nameof(IsEffectiveAutoBuffer));
                OnPropertyChanged(nameof(LatencyMsText));
                OnPropertyChanged(nameof(BufferToolTipText));
                if (!_isUpdatingFromStore && !_isApplyingResolvedBuffer)
                    OnChanged?.Invoke();
            }
        }
    }

    public int ManualBufferFrameSize
    {
        get => _manualBufferFrameSize;
        set
        {
            int valid = Math.Clamp(value, 16, 8192);
            SetProperty(ref _manualBufferFrameSize, valid);
        }
    }

    public BufferOptionItem SelectedBufferOption
    {
        get => _selectedBufferOption;
        set
        {
            if (value == null || !IsDeviceNode) return;
            if (SetProperty(ref _selectedBufferOption, value))
            {
                if (_isUpdatingFromStore || _isApplyingResolvedBuffer)
                    return;

                if (_hasError) ClearError();

                _bufferMode = value.Mode;
                OnPropertyChanged(nameof(BufferMode));
                OnPropertyChanged(nameof(IsEffectiveAutoBuffer));

                if (value.Mode == NodeBufferMode.Manual && value.FrameSize.HasValue)
                {
                    ClearAutoBufferAdjustment();
                    _manualBufferFrameSize = value.FrameSize.Value;
                    _bufferFrameSize = value.FrameSize.Value;
                    OnPropertyChanged(nameof(ManualBufferFrameSize));
                    OnPropertyChanged(nameof(BufferFrameSize));
                }
                else if (value.Mode == NodeBufferMode.Auto)
                {
                    ClearAutoBufferAdjustment();
                    int resolved = ResolveAutoInitialBufferFrames();
                    _bufferFrameSize = resolved;
                    OnPropertyChanged(nameof(BufferFrameSize));
                }
                else
                {
                    ClearAutoBufferAdjustment();
                }

                OnPropertyChanged(nameof(LatencyMsText));
                OnPropertyChanged(nameof(BufferToolTipText));
                OnChanged?.Invoke();
            }
        }
    }

    public bool IsEffectiveAutoBuffer =>
        IsDeviceNode && (_bufferMode == NodeBufferMode.Auto || (_bufferMode == NodeBufferMode.Global && _isGlobalAutoBufferActive));

    public bool IsAutoBufferAdjusted
    {
        get => _isAutoBufferAdjusted;
        private set
        {
            if (SetProperty(ref _isAutoBufferAdjusted, value))
            {
                OnPropertyChanged(nameof(LatencyMsText));
                OnPropertyChanged(nameof(BufferToolTipText));
            }
        }
    }

    public int AutoAdjustedExtraCushionMs => _autoAdjustedExtraCushionMs;

    public string BufferToolTipText
    {
        get
        {
            if (_isAutoBufferAdjusted && !string.IsNullOrWhiteSpace(_autoBufferAdjustmentTooltip))
                return _autoBufferAdjustmentTooltip;

            if (IsEffectiveAutoBuffer)
                return $"Автоподбор буфера активен (текущий: {DisplayBufferFrames} сэмплов). При сбоях буфер/подушка подстраиваются автоматически; при стабильной работе подушка плавно уменьшается обратно.";

            return _bufferMode == NodeBufferMode.Global
                ? $"Наследует общий буфер верхней панели ({DisplayBufferFrames} сэмплов)."
                : $"Индивидуальный размер буфера этой ноды ({DisplayBufferFrames} сэмплов).";
        }
    }

    public int ActiveHardwareBufferFrames
    {
        get => _activeHardwareBufferFrames;
        set
        {
            int safe = Math.Max(0, value);
            if (SetProperty(ref _activeHardwareBufferFrames, safe))
            {
                OnPropertyChanged(nameof(DisplayBufferFrames));
                OnPropertyChanged(nameof(LatencyMsText));
                OnPropertyChanged(nameof(BufferToolTipText));
            }
        }
    }

    public int DisplayBufferFrames => _activeHardwareBufferFrames > 0 ? Math.Max(_activeHardwareBufferFrames, _bufferFrameSize) : _bufferFrameSize;

    public int BufferFrameSize
    {
        get => _bufferFrameSize;
        set
        {
            if (_hasError && !_isUpdatingFromStore) ClearError();
            int valid = Math.Clamp(value, 16, 8192);
            if (SetProperty(ref _bufferFrameSize, valid))
            {
                if (!_isUpdatingFromStore && !_isApplyingResolvedBuffer && IsDeviceNode)
                {
                    _bufferMode = NodeBufferMode.Manual;
                    _manualBufferFrameSize = valid;
                    ClearAutoBufferAdjustment();
                    OnPropertyChanged(nameof(BufferMode));
                    OnPropertyChanged(nameof(ManualBufferFrameSize));
                    OnPropertyChanged(nameof(IsEffectiveAutoBuffer));
                    SyncSelectedBufferOptionInternal();
                }

                OnPropertyChanged(nameof(DisplayBufferFrames));
                OnPropertyChanged(nameof(LatencyMsText));
                OnPropertyChanged(nameof(BufferToolTipText));
                if (!_isUpdatingFromStore && !_isApplyingResolvedBuffer)
                    OnChanged?.Invoke();
            }
        }
    }

    public bool ExclusiveMode
    {
        get => _exclusiveMode;
        set
        {
            if (_hasError && !_isUpdatingFromStore) ClearError();
            if (SetProperty(ref _exclusiveMode, value) && !_isUpdatingFromStore)
                OnChanged?.Invoke();
        }
    }

    public string LatencyMsText
    {
        get
        {
            int frames = DisplayBufferFrames;
            double ms = _sampleRate > 0 ? ((double)frames / _sampleRate * 1000.0) : 2.7;

            if (!IsDeviceNode)
            {
                return $"{ms:0.0} мс";
            }

            if (_isAutoBufferAdjusted)
            {
                string cushionSuffix = _autoAdjustedExtraCushionMs > 0 ? $" (+{_autoAdjustedExtraCushionMs}мс)" : string.Empty;
                return $"Авто ↑{frames}f • {ms:0.0}мс{cushionSuffix}";
            }

            if (IsEffectiveAutoBuffer)
            {
                return $"Авто {frames}f • {ms:0.0}мс";
            }

            return $"{frames}f • {ms:0.0} мс";
        }
    }

    public QualityMode QualityMode
    {
        get => _qualityMode;
        set
        {
            if (!IsMixerNode) return;
            if (SetProperty(ref _qualityMode, value))
            {
                if (value == QualityMode.Manual && !_isUpdatingFromStore)
                {
                    EnsureValidManualFormatValues();
                }

                OnPropertyChanged(nameof(IsManualQualityMode));
                OnPropertyChanged(nameof(IsAutoQualityMode));
                OnPropertyChanged(nameof(IsReadOnlyFormatNode));

                if (!_isUpdatingFromStore)
                    OnChanged?.Invoke();
            }
        }
    }

    private void EnsureValidManualFormatValues()
    {
        if (!AvailableSampleRates.Contains(_sampleRate))
        {
            int closestRate = AvailableSampleRates.OrderBy(r => Math.Abs(r - _sampleRate)).First();
            SetProperty(ref _sampleRate, closestRate, nameof(SampleRate));
            OnPropertyChanged(nameof(LatencyMsText));
            OnPropertyChanged(nameof(FormatSummaryText));
            OnPropertyChanged(nameof(CompactFormatSummaryText));
        }

        if (!AvailableBitDepths.Contains(_bitDepth))
        {
            SetProperty(ref _bitDepth, 32, nameof(BitDepth));
            OnPropertyChanged(nameof(FormatSummaryText));
            OnPropertyChanged(nameof(CompactFormatSummaryText));
        }

        if (!AvailableChannels.Contains(_channels))
        {
            int closestCh = AvailableChannels.OrderBy(c => Math.Abs(c - _channels)).First();
            SetProperty(ref _channels, closestCh, nameof(Channels));
            OnPropertyChanged(nameof(ChannelsText));
            OnPropertyChanged(nameof(FormatSummaryText));
            OnPropertyChanged(nameof(CompactFormatSummaryText));
        }
    }

    public bool EnableLimiter
    {
        get => _enableLimiter;
        set
        {
            if (SetProperty(ref _enableLimiter, value) && !_isUpdatingFromStore)
                OnChanged?.Invoke();
        }
    }

    public bool EnableKeepAlive
    {
        get => _enableKeepAlive;
        set
        {
            if (!IsMixerNode) return;
            if (SetProperty(ref _enableKeepAlive, value) && !_isUpdatingFromStore)
                OnChanged?.Invoke();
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

        ToggleMuteCommand = new RelayCommand(() => IsMuted = !IsMuted);
        ToggleKeepAliveCommand = new RelayCommand(() => { if (IsMixerNode) EnableKeepAlive = !EnableKeepAlive; });
        ResetVolumeCommand = new RelayCommand(() => Volume = 1.0f);
        DuplicateNodeCommand = new RelayCommand(() => OnDuplicateRequested?.Invoke(this));
        DisconnectNodeCommand = new RelayCommand(() => OnDisconnectAllRequested?.Invoke(this));
        DeleteNodeCommand = new RelayCommand(() => OnDeleteRequested?.Invoke(this));
        RestartNodeCommand = new RelayCommand(() => OnRestartRequested?.Invoke(this));
        ResetAutoBufferCommand = new RelayCommand(() => OnResetAutoBufferRequested?.Invoke(this));

        AvailableDevices.CollectionChanged += OnAvailableDevicesCollectionChanged;
        AvailableCaptureDevices.CollectionChanged += OnAvailableCaptureDevicesCollectionChanged;
        AvailableRenderDevices.CollectionChanged += OnAvailableRenderDevicesCollectionChanged;

        InitializeDefaultPins();
        UpdatePinPositions();
    }

    public int ResolveAutoInitialBufferFrames()
    {
        var dev = SelectedDevice;
        return AutoBufferPolicy.ResolveInitialAutoBuffer(_sampleRate, dev?.PeriodCapabilities, _exclusiveMode);
    }

    public void ApplyResolvedBufferFromContext(int resolvedFrames, bool isGlobalAutoBuffer)
    {
        _isApplyingResolvedBuffer = true;
        try
        {
            bool globalAutoChanged = _isGlobalAutoBufferActive != isGlobalAutoBuffer;
            _isGlobalAutoBufferActive = isGlobalAutoBuffer;
            if (globalAutoChanged)
            {
                OnPropertyChanged(nameof(IsEffectiveAutoBuffer));
                if (!IsEffectiveAutoBuffer)
                {
                    ClearAutoBufferAdjustment();
                }
            }

            int safe = Math.Clamp(resolvedFrames, 16, 8192);
            if (_bufferFrameSize != safe)
            {
                _bufferFrameSize = safe;
                OnPropertyChanged(nameof(BufferFrameSize));
                OnPropertyChanged(nameof(DisplayBufferFrames));
            }
            OnPropertyChanged(nameof(LatencyMsText));
            OnPropertyChanged(nameof(BufferToolTipText));
        }
        finally
        {
            _isApplyingResolvedBuffer = false;
        }
    }

    public void MarkAutoBufferAdjusted(int newBufferFrames, int extraCushionMs, string reason)
    {
        _isApplyingResolvedBuffer = true;
        try
        {
            int safe = Math.Clamp(newBufferFrames, 16, 8192);
            if (_bufferFrameSize != safe)
            {
                _bufferFrameSize = safe;
                OnPropertyChanged(nameof(BufferFrameSize));
                OnPropertyChanged(nameof(DisplayBufferFrames));
            }

            _autoAdjustedExtraCushionMs = Math.Max(0, extraCushionMs);
            _autoBufferAdjustmentTooltip = $"{reason}. ПКМ → «Сбросить авто-буфер» или Стоп/Старт для возврата к базовому.";
            IsAutoBufferAdjusted = true;
            OnPropertyChanged(nameof(AutoAdjustedExtraCushionMs));
            OnPropertyChanged(nameof(LatencyMsText));
            OnPropertyChanged(nameof(BufferToolTipText));
        }
        finally
        {
            _isApplyingResolvedBuffer = false;
        }
    }

    public void ApplyAutoCushionRelaxed(int configuredFrames, int initialBaselineFrames, int extraCushionMs, string reason)
    {
        bool stillHardwareEscalated = configuredFrames > initialBaselineFrames;
        if (extraCushionMs <= 0 && !stillHardwareEscalated)
        {
            ClearAutoBufferAdjustment();
            return;
        }

        MarkAutoBufferAdjusted(configuredFrames, extraCushionMs, reason);
    }

    public void ClearAutoBufferAdjustment()
    {
        _autoAdjustedExtraCushionMs = 0;
        _autoBufferAdjustmentTooltip = null;
        if (_isAutoBufferAdjusted)
        {
            IsAutoBufferAdjusted = false;
        }
        else
        {
            OnPropertyChanged(nameof(LatencyMsText));
            OnPropertyChanged(nameof(BufferToolTipText));
        }
    }

    private void SyncSelectedBufferOptionInternal()
    {
        var option = BufferOptionItem.ForNode(_bufferMode, _manualBufferFrameSize);
        if (!Equals(_selectedBufferOption, option))
        {
            _selectedBufferOption = option;
            OnPropertyChanged(nameof(SelectedBufferOption));
        }
    }

    public void SyncFromDomain(
        AudioNode domainNode,
        IReadOnlyList<RouteLink> incomingLinks,
        IReadOnlyList<RouteLink> outgoingLinks,
        bool isGlobalAutoBuffer = false)
    {
        ArgumentNullException.ThrowIfNull(domainNode);

        _isUpdatingFromStore = true;
        try
        {
            _isGlobalAutoBufferActive = isGlobalAutoBuffer;
            Name = domainNode.Name;
            X = domainNode.PositionX;
            Y = domainNode.PositionY;
            Volume = domainNode.Volume;
            IsMuted = domainNode.IsMuted;

            switch (domainNode)
            {
                case InputDeviceNode inNode:
                    DeviceId = inNode.DeviceId;
                    if (!string.IsNullOrWhiteSpace(inNode.AdapterName))
                        DeviceDisplayName = inNode.AdapterName;
                    SampleRate = inNode.DeviceFormat.SampleRate;
                    BitDepth = inNode.DeviceFormat.BitDepth;
                    Channels = inNode.DeviceFormat.Channels;
                    _bufferMode = inNode.BufferMode;
                    _manualBufferFrameSize = inNode.ManualBufferFrameSize > 0 ? inNode.ManualBufferFrameSize : inNode.StreamConfig.BufferFrameSize;
                    BufferFrameSize = inNode.StreamConfig.BufferFrameSize;
                    ExclusiveMode = inNode.StreamConfig.ExclusiveMode;
                    OnPropertyChanged(nameof(BufferMode));
                    OnPropertyChanged(nameof(ManualBufferFrameSize));
                    SyncSelectedBufferOptionInternal();
                    break;

                case OutputDeviceNode outNode:
                    DeviceId = outNode.DeviceId;
                    if (!string.IsNullOrWhiteSpace(outNode.AdapterName))
                        DeviceDisplayName = outNode.AdapterName;
                    SampleRate = outNode.DeviceFormat.SampleRate;
                    BitDepth = outNode.DeviceFormat.BitDepth;
                    Channels = outNode.DeviceFormat.Channels;
                    _bufferMode = outNode.BufferMode;
                    _manualBufferFrameSize = outNode.ManualBufferFrameSize > 0 ? outNode.ManualBufferFrameSize : outNode.StreamConfig.BufferFrameSize;
                    BufferFrameSize = outNode.StreamConfig.BufferFrameSize;
                    ExclusiveMode = outNode.StreamConfig.ExclusiveMode;
                    OnPropertyChanged(nameof(BufferMode));
                    OnPropertyChanged(nameof(ManualBufferFrameSize));
                    SyncSelectedBufferOptionInternal();
                    break;

                case AudioMixerNode mixerNode:
                    var fmt = mixerNode.BusFormat ?? AudioFormat.StandardStereo48k;
                    SampleRate = fmt.SampleRate;
                    BitDepth = fmt.BitDepth;
                    Channels = fmt.Channels;
                    QualityMode = mixerNode.QualityMode;
                    EnableLimiter = mixerNode.EnableSafetyLimiter;
                    EnableKeepAlive = mixerNode.EnableKeepAlive;
                    break;
            }

            OnPropertyChanged(nameof(IsManualQualityMode));
            OnPropertyChanged(nameof(IsAutoQualityMode));
            OnPropertyChanged(nameof(IsReadOnlyFormatNode));
            OnPropertyChanged(nameof(IsEffectiveAutoBuffer));
            OnPropertyChanged(nameof(LatencyMsText));
            OnPropertyChanged(nameof(BufferToolTipText));
            OnPropertyChanged(nameof(CompactFormatSummaryText));

            ReconcilePins(InputPins, domainNode.InputPins, isInput: true, incomingLinks.Select(l => l.TargetPortId));
            ReconcilePins(OutputPins, domainNode.OutputPins, isInput: false, outgoingLinks.Select(l => l.SourcePortId));
            UpdatePinPositions();
        }
        finally
        {
            _isUpdatingFromStore = false;
        }
    }

    private void ReconcilePins(
        ObservableCollection<NodePinViewModel> targetCollection,
        IReadOnlyList<AudioPin> domainPins,
        bool isInput,
        IEnumerable<string> connectedPinIds)
    {
        var connectedSet = new HashSet<string>(connectedPinIds, StringComparer.OrdinalIgnoreCase);
        var domainIds = new HashSet<string>(domainPins.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);

        for (int i = targetCollection.Count - 1; i >= 0; i--)
        {
            if (!domainIds.Contains(targetCollection[i].PinId))
            {
                targetCollection.RemoveAt(i);
            }
        }

        for (int i = 0; i < domainPins.Count; i++)
        {
            var dp = domainPins[i];
            var existing = targetCollection.FirstOrDefault(p => string.Equals(p.PinId, dp.Id, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                existing = new NodePinViewModel(this, dp.Id, dp.Name, isInput)
                {
                    IsConnected = connectedSet.Contains(dp.Id)
                };
                if (i <= targetCollection.Count)
                    targetCollection.Insert(i, existing);
                else
                    targetCollection.Add(existing);
            }
            else
            {
                existing.Name = dp.Name;
                existing.IsConnected = connectedSet.Contains(dp.Id);
                int currentIdx = targetCollection.IndexOf(existing);
                if (currentIdx != i && i < targetCollection.Count)
                {
                    targetCollection.Move(currentIdx, i);
                }
            }
        }
    }

    private void InitializeDefaultPins()
    {
        InputPins.Clear();
        OutputPins.Clear();

        switch (_nodeType)
        {
            case AudioNodeType.InputDevice:
                OutputPins.Add(new NodePinViewModel(this, "out-1", "Выход 1", isInput: false));
                break;

            case AudioNodeType.OutputDevice:
                InputPins.Add(new NodePinViewModel(this, "in-1", "Вход 1", isInput: true));
                break;

            case AudioNodeType.Mixer:
            default:
                InputPins.Add(new NodePinViewModel(this, "in-1", "Вход 1", isInput: true));
                OutputPins.Add(new NodePinViewModel(this, "out-1", "Выход 1", isInput: false));
                break;
        }
    }

    public void UpdatePinPositions()
    {
        const double fallbackPinsStartTop = 114.0;
        const double pinRowHeight = 24.0;
        const double leftPinCenterOffset = 18.0;
        const double rightPinCenterOffset = NodeCardWidth - 18.0;

        for (int i = 0; i < InputPins.Count; i++)
        {
            InputPins[i].SetFallbackRelativeOffset(leftPinCenterOffset, fallbackPinsStartTop + (i * pinRowHeight));
        }

        for (int i = 0; i < OutputPins.Count; i++)
        {
            OutputPins[i].SetFallbackRelativeOffset(rightPinCenterOffset, fallbackPinsStartTop + (i * pinRowHeight));
        }
    }
}