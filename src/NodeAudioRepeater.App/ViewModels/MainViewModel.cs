using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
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
/// Supports Global/Auto/Manual per-node buffers (64..2048), automatic zero-click cushion relaxation,
/// optional persistence of learned Auto-mode adjustments, 30-step Undo/Redo, and Background Tray Mode.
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
    private readonly ProfileLibraryService _profileLibrary;
    private readonly DispatcherTimer _meterTimer;
    private System.Threading.Timer? _backgroundTelemetryTimer;
    private int _backgroundTickRunning;
    private readonly Dictionary<string, LearnedAutoBufferEntry> _learnedAutoBuffers = new(StringComparer.OrdinalIgnoreCase);

    private AppViewMode _currentViewMode = AppViewMode.NodeGraph;
    private bool _isRunning;
    private bool _isInBackgroundTrayMode;
    private int _masterBufferFrameSize = 64;
    private bool _isGlobalAutoBuffer;
    private bool _enableRuntimeAutoBufferAdjustment = true;
    private bool _persistAutoBufferAdjustments;
    private BufferOptionItem _selectedGlobalBufferOption = BufferOptionItem.ForGlobal(false, 64);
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
    private bool _isSyncingProfiles;
    private bool _isSyncingGlobalBufferOption;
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
    private bool _isProfilesManagerOpen;
    private bool _autoStartWithWindows;
    private bool _autoStartEngineOnLaunch;
    private bool _startMinimized;
    private bool _minimizeToTrayOnClose = true;
    private bool _optimizeMemoryInTrayMode = true;
    private bool _enableXrunProtection = true;
    private bool _enableExclusiveModeByDefault;
    private bool _autoCreateRepeaterOnDirectConnect = true;

    private string? _activeProfileId;
    private string? _startupProfileId;
    private string? _startupProfileName;
    private AudioProfileInfo? _selectedProfile;
    private AudioProfileInfo? _managedSelectedProfile;
    private AudioProfileInfo? _selectedStartupProfileOption;
    private string _newProfileName = string.Empty;
    private string _renameProfileName = string.Empty;

    private NodeViewModel? _selectedNewRouteSource;
    private NodeViewModel? _selectedNewRouteTarget;
    private NodePinViewModel? _pendingConnectionSource;

    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;
    public Action? OnMinimizeToTrayRequested { get; set; }
    public Action<string>? OnTrayTooltipUpdated { get; set; }

    public AudioRoutingStateStore StateStore => _stateStore;
    public UndoRedoService UndoRedo => _undoRedo;
    public ProfileLibraryService ProfileLibrary => _profileLibrary;
    public IReadOnlyDictionary<string, LearnedAutoBufferEntry> LearnedAutoBuffers => _learnedAutoBuffers;
    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public ObservableCollection<ConnectionViewModel> Connections { get; } = [];
    public ObservableCollection<RouteRowViewModel> RouteRows { get; } = [];
    public ObservableCollection<AudioDeviceInfo> AvailableCaptureDevices { get; } = [];
    public ObservableCollection<AudioDeviceInfo> AvailableRenderDevices { get; } = [];
    public ObservableCollection<AudioProfileInfo> Profiles { get; } = [];
    public ObservableCollection<AudioProfileInfo> StartupProfileOptions { get; } = [];

    public DesktopAudioService AudioService => _audioService;
    public AppSettingsService SettingsService => _settingsService;
    public PresetDeviceResolutionReport? LastDeviceResolutionReport { get; private set; }

    public static int[] AvailableBufferSizes => [64, 128, 256, 512, 1024, 2048];
    public static IReadOnlyList<BufferOptionItem> GlobalBufferOptions => BufferOptionItem.GlobalOptions;
    public static QualityMode[] AvailableQualityModes => [QualityMode.Manual, QualityMode.AutoWorstSource, QualityMode.AutoBestSource];
    public static int[] AvailableSampleRates => [44100, 48000, 96000, 192000];
    public static int[] AvailableBitDepths => [16, 24, 32];
    public static int[] AvailableChannels => [1, 2, 6, 8];

    public bool CanUndo => _undoRedo.CanUndo;
    public bool CanRedo => _undoRedo.CanRedo;
    public int UndoCount => _undoRedo.UndoCount;
    public int RedoCount => _undoRedo.RedoCount;

    public string? ActiveProfileId => _activeProfileId;
    public string ActiveProfileDisplayName => _selectedProfile?.Name ?? "Шаблон (без профиля)";
    public string? StartupProfileId => _startupProfileId;

    public bool IsProfilesManagerOpen
    {
        get => _isProfilesManagerOpen;
        set
        {
            if (SetProperty(ref _isProfilesManagerOpen, value) && value)
            {
                RefreshProfiles();
            }
        }
    }

    public string NewProfileName
    {
        get => _newProfileName;
        set => SetProperty(ref _newProfileName, value ?? string.Empty);
    }

    public string RenameProfileName
    {
        get => _renameProfileName;
        set => SetProperty(ref _renameProfileName, value ?? string.Empty);
    }

    public AudioProfileInfo? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (_isSyncingProfiles)
                return;

            if (SetProperty(ref _selectedProfile, value))
            {
                OnPropertyChanged(nameof(ActiveProfileDisplayName));
                if (value != null && !string.Equals(value.Id, _activeProfileId, StringComparison.OrdinalIgnoreCase))
                {
                    LoadProfileById(value.Id);
                }
            }
        }
    }

    public AudioProfileInfo? ManagedSelectedProfile
    {
        get => _managedSelectedProfile;
        set
        {
            if (SetProperty(ref _managedSelectedProfile, value))
            {
                RenameProfileName = value?.Name ?? string.Empty;
            }
        }
    }

    public AudioProfileInfo? SelectedStartupProfileOption
    {
        get => _selectedStartupProfileOption;
        set
        {
            if (_isSyncingProfiles || value == null)
                return;

            if (SetProperty(ref _selectedStartupProfileOption, value))
            {
                SetStartupProfile(value.IsDefaultTemplateOption ? null : value.Id);
            }
        }
    }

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
        set
        {
            if (SetProperty(ref _isSettingsOpen, value) && value)
            {
                RefreshProfiles();
            }
        }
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

    public bool OptimizeMemoryInTrayMode
    {
        get => _optimizeMemoryInTrayMode;
        set
        {
            if (SetProperty(ref _optimizeMemoryInTrayMode, value))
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

    public bool EnableRuntimeAutoBufferAdjustment
    {
        get => _enableRuntimeAutoBufferAdjustment;
        set
        {
            if (SetProperty(ref _enableRuntimeAutoBufferAdjustment, value))
            {
                _audioService.EnableRuntimeAutoBufferAdjustment = value;
                SaveAppSettings();
            }
        }
    }

    public bool PersistAutoBufferAdjustments
    {
        get => _persistAutoBufferAdjustments;
        set
        {
            if (SetProperty(ref _persistAutoBufferAdjustments, value))
            {
                if (value)
                {
                    CaptureCurrentAutoAdjustmentsToLearnedMap();
                }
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

    public bool IsGlobalAutoBuffer
    {
        get => _isGlobalAutoBuffer;
        set
        {
            if (SetProperty(ref _isGlobalAutoBuffer, value))
            {
                SyncGlobalBufferOptionInternal();
                ApplyGlobalBufferToNodes(recordUndo: !_isRestoringHistory);
                SaveAppSettings();
            }
        }
    }

    public BufferOptionItem SelectedGlobalBufferOption
    {
        get => _selectedGlobalBufferOption;
        set
        {
            if (_isSyncingGlobalBufferOption || value == null)
                return;

            if (SetProperty(ref _selectedGlobalBufferOption, value))
            {
                if (value.Mode == NodeBufferMode.Auto)
                {
                    _isGlobalAutoBuffer = true;
                    OnPropertyChanged(nameof(IsGlobalAutoBuffer));
                }
                else if (value.FrameSize.HasValue)
                {
                    _isGlobalAutoBuffer = false;
                    _masterBufferFrameSize = Math.Clamp(value.FrameSize.Value, 16, 4096);
                    OnPropertyChanged(nameof(IsGlobalAutoBuffer));
                    OnPropertyChanged(nameof(MasterBufferFrameSize));
                }

                ApplyGlobalBufferToNodes(recordUndo: !_isRestoringHistory);
                SaveAppSettings();
            }
        }
    }

    public int MasterBufferFrameSize
    {
        get => _masterBufferFrameSize;
        set
        {
            int clamped = Math.Clamp(value, 16, 4096);
            bool autoChanged = _isGlobalAutoBuffer;
            _isGlobalAutoBuffer = false;
            if (SetProperty(ref _masterBufferFrameSize, clamped) || autoChanged)
            {
                if (autoChanged) OnPropertyChanged(nameof(IsGlobalAutoBuffer));
                SyncGlobalBufferOptionInternal();
                ApplyGlobalBufferToNodes(recordUndo: !_isRestoringHistory);
                SaveAppSettings();
            }
        }
    }

    public bool HasAnyAutoAdjustedNode => Nodes.Any(n => n.IsAutoBufferAdjusted);

    public double MeasuredLatencyMs
    {
        get => _measuredLatencyMs;
        private set => SetProperty(ref _measuredLatencyMs, value);
    }

    public string LatencyDisplay
    {
        get
        {
            int activeFrames = GetMasterDisplayBufferFrames();
            double latencyMs = _sampleRate > 0 ? ((double)activeFrames / _sampleRate * 1000.0) : _measuredLatencyMs;
            return _isGlobalAutoBuffer
                ? $"Авто: {latencyMs:0.0} мс ({activeFrames} сэмплов)"
                : $"{latencyMs:0.0} мс ({activeFrames} сэмплов)";
        }
    }

    public int SampleRate
    {
        get => _sampleRate;
        private set
        {
            if (SetProperty(ref _sampleRate, value))
            {
                OnPropertyChanged(nameof(LatencyDisplay));
            }
        }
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
    public RelayCommand ClearLearnedAutoBuffersCommand { get; }
    public RelayCommand MinimizeToTrayCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }

    public RelayCommand OpenProfilesManagerCommand { get; }
    public RelayCommand CloseProfilesManagerCommand { get; }
    public RelayCommand SaveCurrentProfileCommand { get; }
    public RelayCommand CreateProfileFromCurrentCommand { get; }
    public RelayCommand CreateTemplateProfileCommand { get; }
    public RelayCommand LoadProfileCommand { get; }
    public RelayCommand UpdateProfileCommand { get; }
    public RelayCommand RenameProfileCommand { get; }
    public RelayCommand DuplicateProfileCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }
    public RelayCommand SetStartupProfileCommand { get; }
    public RelayCommand ClearStartupProfileCommand { get; }

    public MainViewModel(
        DesktopAudioService? audioService = null,
        StringDslService? dslService = null,
        AppSettingsService? settingsService = null,
        ProfileLibraryService? profileLibraryService = null)
    {
        _ownsAudioService = audioService == null;
        _audioService = audioService ?? new DesktopAudioService();
        _dslService = dslService ?? new StringDslService();
        _settingsService = settingsService ?? new AppSettingsService();
        _presetManager = new PresetManager(_audioService.DeviceEnumerator);

        string profilesDir = Path.Combine(
            Path.GetDirectoryName(_settingsService.SettingsFilePath) ?? Environment.CurrentDirectory,
            "Profiles");
        _profileLibrary = profileLibraryService ?? new ProfileLibraryService(_presetManager, profilesDir);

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
        LoadDefaultTemplateCommand = new RelayCommand(() =>
        {
            SetActiveProfileSelection(null);
            LoadDefaultTemplate();
        });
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
        ClearLearnedAutoBuffersCommand = new RelayCommand(ClearAllLearnedAutoBuffers);
        MinimizeToTrayCommand = new RelayCommand(() => OnMinimizeToTrayRequested?.Invoke());
        UndoCommand = new RelayCommand(() => _ = Undo(), () => CanUndo);
        RedoCommand = new RelayCommand(() => _ = Redo(), () => CanRedo);

        OpenProfilesManagerCommand = new RelayCommand(() => IsProfilesManagerOpen = true);
        CloseProfilesManagerCommand = new RelayCommand(() => IsProfilesManagerOpen = false);
        SaveCurrentProfileCommand = new RelayCommand(() => _ = SaveCurrentProfile());
        CreateProfileFromCurrentCommand = new RelayCommand(() => _ = CreateProfileFromCurrent(NewProfileName));
        CreateTemplateProfileCommand = new RelayCommand(() => _ = CreateTemplateProfile(NewProfileName));
        LoadProfileCommand = new RelayCommand(param =>
        {
            if (param is AudioProfileInfo info) LoadProfileById(info.Id);
            else if (param is string id) LoadProfileById(id);
            else if (ManagedSelectedProfile != null) LoadProfileById(ManagedSelectedProfile.Id);
        });
        UpdateProfileCommand = new RelayCommand(param =>
        {
            if (param is AudioProfileInfo info) SaveCurrentToProfile(info.Id, info.Name);
            else if (ManagedSelectedProfile != null) SaveCurrentToProfile(ManagedSelectedProfile.Id, ManagedSelectedProfile.Name);
        });
        RenameProfileCommand = new RelayCommand(() =>
        {
            if (ManagedSelectedProfile != null)
            {
                RenameProfile(ManagedSelectedProfile.Id, RenameProfileName);
            }
        });
        DuplicateProfileCommand = new RelayCommand(param =>
        {
            if (param is AudioProfileInfo info) DuplicateProfile(info.Id);
            else if (ManagedSelectedProfile != null) DuplicateProfile(ManagedSelectedProfile.Id);
        });
        DeleteProfileCommand = new RelayCommand(param =>
        {
            if (param is AudioProfileInfo info) DeleteProfile(info.Id);
            else if (ManagedSelectedProfile != null) DeleteProfile(ManagedSelectedProfile.Id);
        });
        SetStartupProfileCommand = new RelayCommand(param =>
        {
            string? targetId = param is AudioProfileInfo info
                ? info.Id
                : (param as string ?? ManagedSelectedProfile?.Id);
            if (!string.IsNullOrWhiteSpace(targetId))
            {
                if (string.Equals(_startupProfileId, targetId, StringComparison.OrdinalIgnoreCase))
                    SetStartupProfile(null);
                else
                    SetStartupProfile(targetId);
            }
        });
        ClearStartupProfileCommand = new RelayCommand(() => SetStartupProfile(null));

        LoadAppSettings();
        SubscribeToDeviceEvents();
        RefreshDevices();
        RefreshProfiles();
        LoadStartupProfileOrDefault();
        InitializeUndoHistory();

        _meterTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _meterTimer.Tick += OnMeterTick;
        _meterTimer.Start();
    }

    private void SyncGlobalBufferOptionInternal()
    {
        _isSyncingGlobalBufferOption = true;
        try
        {
            var opt = BufferOptionItem.ForGlobal(_isGlobalAutoBuffer, _masterBufferFrameSize);
            if (!Equals(_selectedGlobalBufferOption, opt))
            {
                _selectedGlobalBufferOption = opt;
                OnPropertyChanged(nameof(SelectedGlobalBufferOption));
            }
        }
        finally
        {
            _isSyncingGlobalBufferOption = false;
        }
    }

    private int GetMasterDisplayBufferFrames()
    {
        var masterId = _audioService.MasterClockNodeId;
        NodeViewModel? masterNode = !string.IsNullOrWhiteSpace(masterId)
            ? Nodes.FirstOrDefault(n => string.Equals(n.Id, masterId, StringComparison.OrdinalIgnoreCase))
            : null;
        masterNode ??= Nodes.FirstOrDefault(n => n.IsOutputDevice && !n.IsMuted)
                       ?? Nodes.FirstOrDefault(n => n.IsOutputDevice);

        if (masterNode != null)
        {
            return masterNode.DisplayBufferFrames;
        }

        return _isGlobalAutoBuffer
            ? AutoBufferPolicy.ResolveInitialAutoBuffer(_sampleRate, null, _enableExclusiveModeByDefault)
            : _masterBufferFrameSize;
    }

    public int ResolveEffectiveNodeBufferFrames(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);

        if (!node.IsDeviceNode)
        {
            return GetMasterDisplayBufferFrames();
        }

        if (node.BufferMode == NodeBufferMode.Manual)
        {
            return Math.Clamp(node.ManualBufferFrameSize > 0 ? node.ManualBufferFrameSize : node.BufferFrameSize, 16, 8192);
        }

        bool isAuto = node.BufferMode == NodeBufferMode.Auto || _isGlobalAutoBuffer;
        if (!isAuto)
        {
            return _masterBufferFrameSize;
        }

        int baseline = node.ResolveAutoInitialBufferFrames();
        if (_persistAutoBufferAdjustments &&
            !string.IsNullOrWhiteSpace(node.DeviceId) &&
            _learnedAutoBuffers.TryGetValue(node.DeviceId, out var learned) &&
            learned.BufferFrames > baseline)
        {
            return Math.Clamp(learned.BufferFrames, baseline, AutoBufferPolicy.MaxAutoBufferFrames);
        }

        return baseline;
    }

    private void CaptureCurrentAutoAdjustmentsToLearnedMap()
    {
        foreach (var n in Nodes)
        {
            if (n.IsDeviceNode && n.IsEffectiveAutoBuffer && n.IsAutoBufferAdjusted && !string.IsNullOrWhiteSpace(n.DeviceId))
            {
                _learnedAutoBuffers[n.DeviceId] = new LearnedAutoBufferEntry
                {
                    BufferFrames = n.BufferFrameSize,
                    ExtraCushionMs = n.AutoAdjustedExtraCushionMs
                };
            }
        }
    }

    private void ApplyGlobalBufferToNodes(bool recordUndo)
    {
        _isSyncing = true;
        try
        {
            foreach (var n in Nodes)
            {
                if (!n.IsDeviceNode)
                {
                    n.ApplyResolvedBufferFromContext(_masterBufferFrameSize, _isGlobalAutoBuffer);
                    continue;
                }

                if (n.BufferMode == NodeBufferMode.Global)
                {
                    n.ClearAutoBufferAdjustment();
                    int resolved = ResolveEffectiveNodeBufferFrames(n);
                    n.ApplyResolvedBufferFromContext(resolved, _isGlobalAutoBuffer);
                    PushNodeViewModelToStore(n, notify: false);
                }
                else
                {
                    n.ApplyResolvedBufferFromContext(n.BufferFrameSize, _isGlobalAutoBuffer);
                }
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
        OnPropertyChanged(nameof(HasAnyAutoAdjustedNode));

        if (recordUndo)
        {
            RecordUndoCheckpoint(_isGlobalAutoBuffer ? "Общий буфер: Авто" : $"Общий буфер: {_masterBufferFrameSize}");
        }
    }

    public string BuildTrayTooltipText()
    {
        string state = _isRunning ? "Активен" : "Остановлен";
        return $"Node Audio Repeater ({state}) | XRun: {_underruns} / {_overruns}";
    }

    public void PublishTrayTooltip()
    {
        OnTrayTooltipUpdated?.Invoke(BuildTrayTooltipText());
    }

    public void EnterBackgroundMode()
    {
        if (_isInBackgroundTrayMode) return;
        IsInBackgroundTrayMode = true;

        // Stop WPF DispatcherTimer completely so PresentationFramework / UI Dispatcher stay asleep in tray.
        _meterTimer.Stop();

        var prevBg = Interlocked.Exchange(
            ref _backgroundTelemetryTimer,
            new System.Threading.Timer(OnBackgroundTelemetryTick, null, TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(1000)));
        prevBg?.Dispose();

        PublishTrayTooltip();

        if (_optimizeMemoryInTrayMode)
        {
            MemoryOptimizer.OptimizeForBackgroundMode(
                isAudioEngineRunning: _isRunning,
                touchHotAudioPages: _audioService.TouchHotAudioPages);
        }
    }

    public void ExitBackgroundMode() => ExitBackgroundMode(deferMeterStart: false);

    public void ExitBackgroundMode(bool deferMeterStart)
    {
        if (!_isInBackgroundTrayMode) return;
        IsInBackgroundTrayMode = false;

        MemoryOptimizer.CancelPendingOptimization();

        var bgTimer = Interlocked.Exchange(ref _backgroundTelemetryTimer, null);
        bgTimer?.Dispose();

        if (!deferMeterStart)
        {
            ResumeForegroundMeterTimer();
        }
    }

    public void ResumeForegroundMeterTimer()
    {
        if (_disposed || _isInBackgroundTrayMode) return;
        _meterTimer.Interval = TimeSpan.FromMilliseconds(33);
        if (!_meterTimer.IsEnabled)
        {
            _meterTimer.Start();
        }
        UpdateNodeTelemetry();
    }

    private void OnBackgroundTelemetryTick(object? state)
    {
        if (_disposed || !_isInBackgroundTrayMode) return;
        if (Interlocked.Exchange(ref _backgroundTickRunning, 1) != 0) return;

        try
        {
            UpdateNodeTelemetry();
            PublishTrayTooltip();
        }
        catch
        {
        }
        finally
        {
            Volatile.Write(ref _backgroundTickRunning, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        MemoryOptimizer.CancelPendingOptimization();
        var bgTimer = Interlocked.Exchange(ref _backgroundTelemetryTimer, null);
        bgTimer?.Dispose();

        _meterTimer.Stop();
        _meterTimer.Tick -= OnMeterTick;
        UnsubscribeFromDeviceEvents();

        if (_ownsAudioService)
        {
            _audioService.Dispose();
        }
    }
}