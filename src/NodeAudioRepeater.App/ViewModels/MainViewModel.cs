using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Threading;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization;
using NodeAudioRepeater.Core.Serialization.Devices;

namespace NodeAudioRepeater.App.ViewModels;

public enum AppViewMode
{
    NodeGraph,
    StringTable
}

/// <summary>
/// Primary ViewModel for Node Audio Repeater backed by AudioRoutingStateStore (Single Source of Truth).
/// Supports glitch-free Background Tray Mode and 30-step Undo/Redo history.
/// </summary>
public sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    public const int MaxUndoHistorySize = UndoRedoService.DefaultCapacity;
    public const double MinZoom = 0.5;
    public const double MaxZoom = 2.0;
    public const double DefaultZoom = 1.0;
    public const double ZoomStep = 0.1;
    public const double LogicalCanvasWidth = 2600.0;
    public const double LogicalCanvasHeight = 2000.0;
    public const double MinimapScale = 0.08;

    public const double InputColumnX = 60.0;
    public const double MixerColumnX = 480.0;
    public const double OutputColumnX = 900.0;
    public const double VerticalNodeSpacing = 330.0;

    private readonly AudioRoutingStateStore _stateStore = new();
    private readonly UndoRedoService _undoRedo = new(MaxUndoHistorySize);
    private readonly DesktopAudioService _audioService;
    private readonly bool _ownsAudioService;
    private readonly StringDslService _dslService;
    private readonly PresetManager _presetManager;
    private readonly AppSettingsService _settingsService;
    private readonly DispatcherTimer _meterTimer;

    private AppViewMode _currentViewMode = AppViewMode.NodeGraph;
    private bool _isRunning;
    private bool _isInBackgroundTrayMode;
    private int _masterBufferFrameSize = 64;
    private double _measuredLatencyMs = 1.33;
    private int _sampleRate = 48000;
    private long _underruns;
    private long _overruns;
    private string _dslText = string.Empty;
    private string _statusMessage = "Готов к работе. Минимальная задержка от 1.3 мс.";
    private string? _dslErrorMessage;
    private bool _isSyncing;
    private bool _isInteractiveDragging;
    private bool _isRestoringHistory;
    private bool _suppressUndoRecording;
    private string? _pendingUndoCoalesceKey;
    private bool _hasUnappliedDslEdits;
    private bool _disposed;
    private bool _isAllSystemDevicesShown;

    private double _canvasWidth = LogicalCanvasWidth;
    private double _canvasHeight = LogicalCanvasHeight;
    private double _canvasScale = DefaultZoom;
    private double _canvasTranslateX;
    private double _canvasTranslateY;
    private double _viewportWidth = 1200.0;
    private double _viewportHeight = 700.0;
    private bool _showMinimap = true;

    private bool _isSettingsOpen;
    private bool _autoStartWithWindows;
    private bool _autoStartEngineOnLaunch;
    private bool _startMinimized;
    private bool _minimizeToTrayOnClose = true;
    private bool _enableXrunProtection = true;
    private bool _enableExclusiveModeByDefault;
    private bool _autoCreateRepeaterOnDirectConnect = true;

    private NodeViewModel? _selectedNewRouteSource;
    private NodeViewModel? _selectedNewRouteTarget;
    private NodePinViewModel? _pendingConnectionSource;

    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;
    public Action? OnMinimizeToTrayRequested { get; set; }

    public AudioRoutingStateStore StateStore => _stateStore;
    public UndoRedoService UndoRedo => _undoRedo;
    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public ObservableCollection<ConnectionViewModel> Connections { get; } = [];
    public ObservableCollection<RouteRowViewModel> RouteRows { get; } = [];
    public ObservableCollection<AudioDeviceInfo> AvailableCaptureDevices { get; } = [];
    public ObservableCollection<AudioDeviceInfo> AvailableRenderDevices { get; } = [];

    public DesktopAudioService AudioService => _audioService;
    public AppSettingsService SettingsService => _settingsService;
    public PresetDeviceResolutionReport? LastDeviceResolutionReport { get; private set; }

    public static int[] AvailableBufferSizes => [64, 128, 256, 512, 1024];
    public static QualityMode[] AvailableQualityModes => [QualityMode.Manual, QualityMode.AutoWorstSource, QualityMode.AutoBestSource];
    public static int[] AvailableSampleRates => [44100, 48000, 96000, 192000];
    public static int[] AvailableBitDepths => [16, 24, 32];
    public static int[] AvailableChannels => [1, 2, 6, 8];

    public bool CanUndo => _undoRedo.CanUndo;
    public bool CanRedo => _undoRedo.CanRedo;
    public int UndoCount => _undoRedo.UndoCount;
    public int RedoCount => _undoRedo.RedoCount;

    public bool IsInBackgroundTrayMode
    {
        get => _isInBackgroundTrayMode;
        private set => SetProperty(ref _isInBackgroundTrayMode, value);
    }

    public bool AutoCreateRepeaterOnDirectConnect
    {
        get => _autoCreateRepeaterOnDirectConnect;
        set => SetProperty(ref _autoCreateRepeaterOnDirectConnect, value);
    }

    public bool IsAllSystemDevicesShown
    {
        get => _isAllSystemDevicesShown;
        set
        {
            if (_isAllSystemDevicesShown != value)
            {
                if (value)
                    ShowAllSystemDevices();
                else
                    HideUnconnectedSystemDevices();
            }
        }
    }

    public string PopulateSystemDevicesButtonText =>
        _isAllSystemDevicesShown ? "🔌 Все входы/выходы: ВКЛ" : "🔌 Все входы/выходы";

    public AppViewMode CurrentViewMode
    {
        get => _currentViewMode;
        set
        {
            if (SetProperty(ref _currentViewMode, value))
            {
                OnPropertyChanged(nameof(IsNodeGraphView));
                OnPropertyChanged(nameof(IsStringTableView));
                if (_currentViewMode == AppViewMode.StringTable)
                {
                    SyncGraphToDslAndTable();
                }
            }
        }
    }

    public bool IsNodeGraphView => _currentViewMode == AppViewMode.NodeGraph;
    public bool IsStringTableView => _currentViewMode == AppViewMode.StringTable;
    public bool HasUnappliedDslEdits => _hasUnappliedDslEdits;

    public bool ShowMinimap
    {
        get => _showMinimap;
        set
        {
            if (SetProperty(ref _showMinimap, value))
                SaveAppSettings();
        }
    }

    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set => SetProperty(ref _isSettingsOpen, value);
    }

    public bool AutoStartWithWindows
    {
        get => _autoStartWithWindows;
        set
        {
            if (SetProperty(ref _autoStartWithWindows, value))
            {
                _settingsService.SetWindowsAutoStart(value);
                SaveAppSettings();
            }
        }
    }

    public bool AutoStartEngineOnLaunch
    {
        get => _autoStartEngineOnLaunch;
        set
        {
            if (SetProperty(ref _autoStartEngineOnLaunch, value))
                SaveAppSettings();
        }
    }

    public bool StartMinimized
    {
        get => _startMinimized;
        set
        {
            if (SetProperty(ref _startMinimized, value))
                SaveAppSettings();
        }
    }

    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTrayOnClose;
        set
        {
            if (SetProperty(ref _minimizeToTrayOnClose, value))
                SaveAppSettings();
        }
    }

    public bool EnableXrunProtection
    {
        get => _enableXrunProtection;
        set
        {
            if (SetProperty(ref _enableXrunProtection, value))
            {
                _audioService.EnableXrunProtection = value;
                ApplyGraphToEngine();
                SaveAppSettings();
            }
        }
    }

    public bool EnableExclusiveModeByDefault
    {
        get => _enableExclusiveModeByDefault;
        set
        {
            if (SetProperty(ref _enableExclusiveModeByDefault, value))
            {
                foreach (var n in Nodes.Where(n => n.IsDeviceNode))
                {
                    n.ExclusiveMode = value;
                }
                ApplyGraphToEngine();
                SaveAppSettings();
            }
        }
    }

    public NodeViewModel? SelectedNewRouteSource
    {
        get => _selectedNewRouteSource;
        set => SetProperty(ref _selectedNewRouteSource, value);
    }

    public NodeViewModel? SelectedNewRouteTarget
    {
        get => _selectedNewRouteTarget;
        set => SetProperty(ref _selectedNewRouteTarget, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(PlaybackButtonText));
                OnPropertyChanged(nameof(EngineStatusColor));
            }
        }
    }

    public string PlaybackButtonText => _isRunning ? "Остановить повторитель" : "Запустить повторитель";
    public string EngineStatusColor => _isRunning ? "#10B981" : "#71717A";

    public int MasterBufferFrameSize
    {
        get => _masterBufferFrameSize;
        set
        {
            int clamped = Math.Clamp(value, 16, 4096);
            if (SetProperty(ref _masterBufferFrameSize, clamped))
            {
                _isSyncing = true;
                try
                {
                    foreach (var n in Nodes)
                    {
                        n.BufferFrameSize = clamped;
                        PushNodeViewModelToStore(n, notify: false);
                    }
                    _stateStore.RecalculateGraphState();
                }
                finally
                {
                    _isSyncing = false;
                }
                SyncProjectionsFromStore();
                UpdateLatencyDisplay();
                ApplyGraphToEngine();
                if (!_isRestoringHistory)
                {
                    RecordUndoCheckpoint("Изменение размера буфера");
                }
                SaveAppSettings();
            }
        }
    }

    public double MeasuredLatencyMs
    {
        get => _measuredLatencyMs;
        private set => SetProperty(ref _measuredLatencyMs, value);
    }

    public string LatencyDisplay => $"{_measuredLatencyMs:0.0} мс ({_masterBufferFrameSize} сэмплов)";

    public int SampleRate
    {
        get => _sampleRate;
        private set => SetProperty(ref _sampleRate, value);
    }

    public long Underruns
    {
        get => _underruns;
        private set => SetProperty(ref _underruns, value);
    }

    public long Overruns
    {
        get => _overruns;
        private set => SetProperty(ref _overruns, value);
    }

    public string DslText
    {
        get => _dslText;
        set
        {
            if (SetProperty(ref _dslText, value) && !_isSyncing)
            {
                _hasUnappliedDslEdits = true;
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public string? DslErrorMessage
    {
        get => _dslErrorMessage;
        set
        {
            if (SetProperty(ref _dslErrorMessage, value))
                OnPropertyChanged(nameof(HasDslError));
        }
    }

    public bool HasDslError => !string.IsNullOrEmpty(_dslErrorMessage);

    public int ActiveRoutesCount => _stateStore.Graph.Links.Count;

    public NodePinViewModel? PendingConnectionSource
    {
        get => _pendingConnectionSource;
        set => SetProperty(ref _pendingConnectionSource, value);
    }

    public RelayCommand TogglePlaybackCommand { get; }
    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand AddInputNodeCommand { get; }
    public RelayCommand AddRepeaterNodeCommand { get; }
    public RelayCommand AddOutputNodeCommand { get; }
    public RelayCommand DeleteSelectedCommand { get; }
    public RelayCommand ClearGraphCommand { get; }
    public RelayCommand ApplyDslCommand { get; }
    public RelayCommand LoadDefaultTemplateCommand { get; }
    public RelayCommand RefreshDevicesCommand { get; }
    public RelayCommand SavePresetToFileCommand { get; }
    public RelayCommand LoadPresetFromFileCommand { get; }
    public RelayCommand ZoomInCommand { get; }
    public RelayCommand ZoomOutCommand { get; }
    public RelayCommand ResetZoomCommand { get; }
    public RelayCommand ResetViewCommand => ResetZoomCommand;
    public RelayCommand PopulateAllSystemDevicesCommand { get; }
    public RelayCommand AutoLayoutCommand { get; }
    public RelayCommand AddRouteFromTableCommand { get; }
    public RelayCommand OpenSettingsCommand { get; }
    public RelayCommand CloseSettingsCommand { get; }
    public RelayCommand SaveSettingsCommand { get; }
    public RelayCommand ToggleMinimapCommand { get; }
    public RelayCommand ResetXrunCountersCommand { get; }
    public RelayCommand MinimizeToTrayCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }

    public MainViewModel(
        DesktopAudioService? audioService = null,
        StringDslService? dslService = null,
        AppSettingsService? settingsService = null)
    {
        _ownsAudioService = audioService == null;
        _audioService = audioService ?? new DesktopAudioService();
        _dslService = dslService ?? new StringDslService();
        _settingsService = settingsService ?? new AppSettingsService();
        _presetManager = new PresetManager(_audioService.DeviceEnumerator);

        _stateStore.StateChanged += (_, kind) =>
        {
            if (!_isSyncing && !_isInteractiveDragging)
            {
                SyncProjectionsFromStore();
                if (!_isRestoringHistory && !_suppressUndoRecording)
                {
                    string? coalesceKey = kind == RoutingMutationKind.TopologyOrFormatChanged
                        ? null
                        : _pendingUndoCoalesceKey;
                    RecordUndoCheckpoint("Изменение маршрутизации", coalesceKey);
                }

                if (kind == RoutingMutationKind.TopologyOrFormatChanged)
                {
                    ApplyGraphToEngine();
                }
                else if (kind == RoutingMutationKind.GainOrMuteChanged)
                {
                    SyncGainAndMuteToEngine();
                }
            }
        };

        TogglePlaybackCommand = new RelayCommand(TogglePlayback);
        StartCommand = new RelayCommand(StartEngine);
        StopCommand = new RelayCommand(StopEngine);
        AddInputNodeCommand = new RelayCommand(param =>
        {
            if (param is System.Windows.Point pt) AddInputNode(pt.X, pt.Y);
            else AddInputNode();
        });
        AddRepeaterNodeCommand = new RelayCommand(param =>
        {
            if (param is System.Windows.Point pt) AddRepeaterNode(pt.X, pt.Y);
            else AddRepeaterNode();
        });
        AddOutputNodeCommand = new RelayCommand(param =>
        {
            if (param is System.Windows.Point pt) AddOutputNode(pt.X, pt.Y);
            else AddOutputNode();
        });
        DeleteSelectedCommand = new RelayCommand(DeleteSelected);
        ClearGraphCommand = new RelayCommand(ClearGraph);
        ApplyDslCommand = new RelayCommand(ApplyDslText);
        LoadDefaultTemplateCommand = new RelayCommand(LoadDefaultTemplate);
        RefreshDevicesCommand = new RelayCommand(RefreshDevices);
        SavePresetToFileCommand = new RelayCommand(param =>
        {
            if (param is string path && !string.IsNullOrWhiteSpace(path))
                SavePreset(path);
            else
                SavePreset();
        });
        LoadPresetFromFileCommand = new RelayCommand(param =>
        {
            if (param is string path && !string.IsNullOrWhiteSpace(path))
                LoadPreset(path);
            else
                LoadPreset();
        });
        ZoomInCommand = new RelayCommand(ZoomIn);
        ZoomOutCommand = new RelayCommand(ZoomOut);
        ResetZoomCommand = new RelayCommand(ResetZoom);
        PopulateAllSystemDevicesCommand = new RelayCommand(ToggleAllSystemDevices);
        AutoLayoutCommand = new RelayCommand(AutoLayoutNodes);
        AddRouteFromTableCommand = new RelayCommand(AddRouteFromTable);
        OpenSettingsCommand = new RelayCommand(() => IsSettingsOpen = true);
        CloseSettingsCommand = new RelayCommand(() => IsSettingsOpen = false);
        SaveSettingsCommand = new RelayCommand(() =>
        {
            SaveAppSettings();
            IsSettingsOpen = false;
            StatusMessage = "Настройки приложения сохранены.";
        });
        ToggleMinimapCommand = new RelayCommand(() => ShowMinimap = !ShowMinimap);
        ResetXrunCountersCommand = new RelayCommand(() =>
        {
            _audioService.ResetXrunCounters();
            foreach (var n in Nodes)
            {
                n.ResetDiagnostics();
            }
            Underruns = 0;
            Overruns = 0;
            StatusMessage = "Счетчики XRun и индикаторы клиппинга сброшены.";
        });
        MinimizeToTrayCommand = new RelayCommand(() => OnMinimizeToTrayRequested?.Invoke());
        UndoCommand = new RelayCommand(() => Undo(), () => CanUndo);
        RedoCommand = new RelayCommand(() => Redo(), () => CanRedo);

        LoadAppSettings();
        SubscribeToDeviceEvents();
        RefreshDevices();
        LoadDefaultTemplate();
        InitializeUndoHistory();

        _meterTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(25)
        };
        _meterTimer.Tick += OnMeterTick;
        _meterTimer.Start();
    }

    public void EnterBackgroundMode()
    {
        if (_isInBackgroundTrayMode) return;
        IsInBackgroundTrayMode = true;

        _meterTimer.Interval = TimeSpan.FromMilliseconds(500);
        MemoryOptimizer.OptimizeForBackgroundMode(_isRunning);
    }

    public void ExitBackgroundMode()
    {
        if (!_isInBackgroundTrayMode) return;
        IsInBackgroundTrayMode = false;

        _meterTimer.Interval = TimeSpan.FromMilliseconds(25);
        UpdateNodeTelemetry();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _meterTimer.Stop();
        _meterTimer.Tick -= OnMeterTick;
        UnsubscribeFromDeviceEvents();

        if (_ownsAudioService)
        {
            _audioService.Dispose();
        }
    }
}