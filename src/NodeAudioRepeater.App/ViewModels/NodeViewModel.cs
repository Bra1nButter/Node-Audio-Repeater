using System;
using System.Collections.ObjectModel;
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
/// ViewModel for a single audio node card / table row.
/// Split across:
/// - NodeViewModel.cs (Core properties, format controls, pins & layout)
/// - NodeViewModel.Devices.cs (Hardware device selection & list synchronization)
/// - NodeViewModel.Diagnostics.cs (Echo alert state machine, errors & 5s XRun decay timer)
/// </summary>
public sealed partial class NodeViewModel : ViewModelBase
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
    private float _peakLevel;
    private bool _isSelected;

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