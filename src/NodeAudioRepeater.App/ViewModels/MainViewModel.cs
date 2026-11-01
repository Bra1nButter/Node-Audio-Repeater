using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization;
using NodeAudioRepeater.Core.Serialization.Devices;

namespace NodeAudioRepeater.App.ViewModels;

public enum AppViewMode
{
    NodeGraph,
    StringTable
}

public sealed class MainViewModel : ViewModelBase, IDisposable
{
    public const double MinZoom = 0.5;
    public const double MaxZoom = 2.0;
    public const double DefaultZoom = 1.0;
    public const double ZoomStep = 0.1;
    public const double LogicalCanvasWidth = 2600.0;
    public const double LogicalCanvasHeight = 2000.0;
    public const double MinimapScale = 0.08;

    // Layout constants ensuring zero overlap between 260x270 node cards
    public const double InputColumnX = 60.0;
    public const double MixerColumnX = 480.0;
    public const double OutputColumnX = 900.0;
    public const double VerticalNodeSpacing = 310.0;

    private readonly DesktopAudioService _audioService;
    private readonly bool _ownsAudioService;
    private readonly StringDslService _dslService;
    private readonly PresetManager _presetManager;
    private readonly AppSettingsService _settingsService;
    private readonly QualityModeResolver _qualityModeResolver = new();
    private readonly DispatcherTimer _meterTimer;

    private AppViewMode _currentViewMode = AppViewMode.NodeGraph;
    private bool _isRunning;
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
    private bool _disposed;
    private bool _isAllSystemDevicesShown;

    // Canvas & Minimap state
    private double _canvasScale = DefaultZoom;
    private double _canvasTranslateX;
    private double _canvasTranslateY;
    private double _viewportWidth = 1200.0;
    private double _viewportHeight = 700.0;
    private bool _showMinimap = true;

    // App Settings Modal state
    private bool _isSettingsOpen;
    private bool _autoStartWithWindows;
    private bool _autoStartEngineOnLaunch;
    private bool _startMinimized;
    private bool _enableXrunProtection = true;
    private bool _enableExclusiveModeByDefault;
    private bool _autoCreateRepeaterOnDirectConnect = true;

    // Table Route Creator state
    private NodeViewModel? _selectedNewRouteSource;
    private NodeViewModel? _selectedNewRouteTarget;

    private NodePinViewModel? _pendingConnectionSource;

    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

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

    public double CanvasScale
    {
        get => _canvasScale;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return;

            double clamped = Math.Clamp(value, MinZoom, MaxZoom);
            if (SetProperty(ref _canvasScale, clamped))
            {
                OnPropertyChanged(nameof(ZoomScale));
                OnPropertyChanged(nameof(ZoomLevel));
                OnPropertyChanged(nameof(Scale));
                OnPropertyChanged(nameof(ZoomPercent));
                OnPropertyChanged(nameof(ZoomPercentage));
                OnPropertyChanged(nameof(ZoomPercentText));
                OnPropertyChanged(nameof(ZoomDisplayText));
                NotifyMinimapViewportChanged();
            }
        }
    }

    public double ZoomScale
    {
        get => _canvasScale;
        set => CanvasScale = value;
    }

    public double ZoomLevel
    {
        get => _canvasScale;
        set => CanvasScale = value;
    }

    public double Scale
    {
        get => _canvasScale;
        set => CanvasScale = value;
    }

    public int ZoomPercent => (int)Math.Round(_canvasScale * 100.0);
    public double ZoomPercentage => Math.Round(_canvasScale * 100.0, 0);
    public string ZoomPercentText => $"{ZoomPercent}%";
    public string ZoomDisplayText => ZoomPercentText;

    public double CanvasTranslateX
    {
        get => _canvasTranslateX;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return;

            if (SetProperty(ref _canvasTranslateX, value))
            {
                OnPropertyChanged(nameof(PanX));
                OnPropertyChanged(nameof(TranslateX));
                OnPropertyChanged(nameof(CanvasOffsetX));
                NotifyMinimapViewportChanged();
            }
        }
    }

    public double PanX
    {
        get => _canvasTranslateX;
        set => CanvasTranslateX = value;
    }

    public double TranslateX
    {
        get => _canvasTranslateX;
        set => CanvasTranslateX = value;
    }

    public double CanvasOffsetX
    {
        get => _canvasTranslateX;
        set => CanvasTranslateX = value;
    }

    public double CanvasTranslateY
    {
        get => _canvasTranslateY;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return;

            if (SetProperty(ref _canvasTranslateY, value))
            {
                OnPropertyChanged(nameof(PanY));
                OnPropertyChanged(nameof(TranslateY));
                OnPropertyChanged(nameof(CanvasOffsetY));
                NotifyMinimapViewportChanged();
            }
        }
    }

    public double PanY
    {
        get => _canvasTranslateY;
        set => CanvasTranslateY = value;
    }

    public double TranslateY
    {
        get => _canvasTranslateY;
        set => CanvasTranslateY = value;
    }

    public double CanvasOffsetY
    {
        get => _canvasTranslateY;
        set => CanvasTranslateY = value;
    }

    public double ViewportWidth
    {
        get => _viewportWidth;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return;
            if (SetProperty(ref _viewportWidth, value))
                NotifyMinimapViewportChanged();
        }
    }

    public double ViewportHeight
    {
        get => _viewportHeight;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return;
            if (SetProperty(ref _viewportHeight, value))
                NotifyMinimapViewportChanged();
        }
    }

    public double MinimapCanvasWidth => LogicalCanvasWidth * MinimapScale;
    public double MinimapCanvasHeight => LogicalCanvasHeight * MinimapScale;

    public double MinimapViewportLeft
    {
        get
        {
            double logicalLeft = -_canvasTranslateX / Math.Max(0.1, _canvasScale);
            return Math.Clamp(logicalLeft * MinimapScale, 0, MinimapCanvasWidth - 10);
        }
    }

    public double MinimapViewportTop
    {
        get
        {
            double logicalTop = -_canvasTranslateY / Math.Max(0.1, _canvasScale);
            return Math.Clamp(logicalTop * MinimapScale, 0, MinimapCanvasHeight - 10);
        }
    }

    public double MinimapViewportWidth
    {
        get
        {
            double logicalW = _viewportWidth / Math.Max(0.1, _canvasScale);
            return Math.Clamp(logicalW * MinimapScale, 16, MinimapCanvasWidth);
        }
    }

    public double MinimapViewportHeight
    {
        get
        {
            double logicalH = _viewportHeight / Math.Max(0.1, _canvasScale);
            return Math.Clamp(logicalH * MinimapScale, 12, MinimapCanvasHeight);
        }
    }

    public bool ShowMinimap
    {
        get => _showMinimap;
        set => SetProperty(ref _showMinimap, value);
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
                    }
                }
                finally
                {
                    _isSyncing = false;
                }
                UpdateLatencyDisplay();
                SyncGraphToDslAndTable();
                ApplyGraphToEngine();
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
        set => SetProperty(ref _dslText, value);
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

    public int ActiveRoutesCount => Connections.Count;

    public NodePinViewModel? PendingConnectionSource
    {
        get => _pendingConnectionSource;
        set => SetProperty(ref _pendingConnectionSource, value);
    }

    // Commands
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

        TogglePlaybackCommand = new RelayCommand(TogglePlayback);
        StartCommand = new RelayCommand(StartEngine);
        StopCommand = new RelayCommand(StopEngine);
        AddInputNodeCommand = new RelayCommand(AddInputNode);
        AddRepeaterNodeCommand = new RelayCommand(AddRepeaterNode);
        AddOutputNodeCommand = new RelayCommand(AddOutputNode);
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
            StatusMessage = "Счетчики переполнений и опустошений сброшены.";
        });

        LoadAppSettings();
        SubscribeToDeviceEvents();
        RefreshDevices();
        LoadDefaultTemplate();

        _meterTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _meterTimer.Tick += OnMeterTick;
        _meterTimer.Start();
    }

    private void LoadAppSettings()
    {
        var s = _settingsService.Load();
        _autoStartWithWindows = s.AutoStartWithWindows;
        _autoStartEngineOnLaunch = s.AutoStartEngineOnLaunch;
        _startMinimized = s.StartMinimized;
        _enableXrunProtection = s.EnableXrunProtection;
        _enableExclusiveModeByDefault = s.EnableExclusiveModeByDefault;
        _showMinimap = s.ShowMinimap;
        _audioService.EnableXrunProtection = _enableXrunProtection;
    }

    public void SaveAppSettings()
    {
        var model = new AppSettingsModel
        {
            AutoStartWithWindows = _autoStartWithWindows,
            AutoStartEngineOnLaunch = _autoStartEngineOnLaunch,
            StartMinimized = _startMinimized,
            DefaultBufferFrameSize = _masterBufferFrameSize,
            EnableXrunProtection = _enableXrunProtection,
            EnableExclusiveModeByDefault = _enableExclusiveModeByDefault,
            ShowMinimap = _showMinimap
        };
        _settingsService.Save(model);
    }

    private void NotifyMinimapViewportChanged()
    {
        OnPropertyChanged(nameof(MinimapViewportLeft));
        OnPropertyChanged(nameof(MinimapViewportTop));
        OnPropertyChanged(nameof(MinimapViewportWidth));
        OnPropertyChanged(nameof(MinimapViewportHeight));
    }

    public void CenterViewportOnMinimapPoint(double minimapX, double minimapY)
    {
        double logicalX = minimapX / MinimapScale;
        double logicalY = minimapY / MinimapScale;
        double targetTranslateX = (_viewportWidth * 0.5) - (logicalX * _canvasScale);
        double targetTranslateY = (_viewportHeight * 0.5) - (logicalY * _canvasScale);
        CanvasTranslateX = targetTranslateX;
        CanvasTranslateY = targetTranslateY;
    }

    private void SubscribeToDeviceEvents()
    {
        var enumerator = _audioService.DeviceEnumerator;
        if (enumerator == null) return;

        enumerator.DeviceAdded += OnDeviceHotplugEvent;
        enumerator.DeviceRemoved += OnDeviceHotplugEvent;
        enumerator.DeviceStateChanged += OnDeviceStateChangedEvent;
        enumerator.DefaultDeviceChanged += OnDefaultDeviceChangedEvent;
    }

    private void UnsubscribeFromDeviceEvents()
    {
        var enumerator = _audioService.DeviceEnumerator;
        if (enumerator == null) return;

        enumerator.DeviceAdded -= OnDeviceHotplugEvent;
        enumerator.DeviceRemoved -= OnDeviceHotplugEvent;
        enumerator.DeviceStateChanged -= OnDeviceStateChangedEvent;
        enumerator.DefaultDeviceChanged -= OnDefaultDeviceChangedEvent;
    }

    private void OnDeviceHotplugEvent(object? sender, DeviceHotplugEventArgs e) =>
        DispatchRefreshDevices();

    private void OnDeviceStateChangedEvent(object? sender, DeviceStateChangedEventArgs e) =>
        DispatchRefreshDevices();

    private void OnDefaultDeviceChangedEvent(object? sender, DefaultDeviceChangedEventArgs e) =>
        DispatchRefreshDevices();

    private void DispatchRefreshDevices()
    {
        if (_disposed) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            try
            {
                dispatcher.Invoke(RefreshDevices);
            }
            catch
            {
            }
        }
        else
        {
            RefreshDevices();
        }
    }

    public void RefreshDevices()
    {
        AvailableCaptureDevices.Clear();
        foreach (var dev in _audioService.GetCaptureDevices())
            AvailableCaptureDevices.Add(dev);

        AvailableRenderDevices.Clear();
        foreach (var dev in _audioService.GetRenderDevices())
            AvailableRenderDevices.Add(dev);

        foreach (var node in Nodes)
        {
            node.SyncAvailableDevices(AvailableCaptureDevices, AvailableRenderDevices);
        }
    }

    public void ResolveAutoQualityModes()
    {
        bool wasSyncing = _isSyncing;
        _isSyncing = true;
        try
        {
            foreach (var node in Nodes.Where(n => n.IsMixerNode))
            {
                if (node.QualityMode == QualityMode.Manual)
                    continue;

                var incomingSources = Connections
                    .Where(c => c.TargetPin.OwnerNode == node)
                    .Select(c => c.SourcePin.OwnerNode)
                    .ToList();

                if (incomingSources.Count == 0)
                    continue;

                var sourceFormats = incomingSources
                    .Select(s => new AudioFormat(
                        s.SampleRate,
                        s.BitDepth,
                        s.Channels,
                        s.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm))
                    .ToList();

                var fallback = new AudioFormat(
                    node.SampleRate,
                    node.BitDepth,
                    node.Channels,
                    node.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm);

                var resolved = _qualityModeResolver.Resolve(node.QualityMode, sourceFormats, fallback);
                node.SampleRate = resolved.SampleRate;
                node.BitDepth = resolved.BitDepth;
                node.Channels = resolved.Channels;
            }

            foreach (var node in Nodes.Where(n => n.IsOutputDevice))
            {
                if (node.QualityMode == QualityMode.Manual)
                    continue;

                var incomingSources = Connections
                    .Where(c => c.TargetPin.OwnerNode == node)
                    .Select(c => c.SourcePin.OwnerNode)
                    .ToList();

                if (incomingSources.Count == 0)
                    continue;

                var sourceFormats = incomingSources
                    .Select(s => new AudioFormat(
                        s.SampleRate,
                        s.BitDepth,
                        s.Channels,
                        s.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm))
                    .ToList();

                var fallback = new AudioFormat(
                    node.SampleRate,
                    node.BitDepth,
                    node.Channels,
                    node.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm);

                var resolved = _qualityModeResolver.Resolve(node.QualityMode, sourceFormats, fallback);
                node.SampleRate = resolved.SampleRate;
                node.BitDepth = resolved.BitDepth;
                node.Channels = resolved.Channels;
            }
        }
        finally
        {
            _isSyncing = wasSyncing;
        }
    }

    public void ToggleAllSystemDevices()
    {
        if (_isAllSystemDevicesShown)
        {
            HideUnconnectedSystemDevices();
        }
        else
        {
            ShowAllSystemDevices();
        }
    }

    public void PopulateAllSystemDevices() => ToggleAllSystemDevices();

    public void ShowAllSystemDevices()
    {
        if (!_isAllSystemDevicesShown)
        {
            _isAllSystemDevicesShown = true;
            OnPropertyChanged(nameof(IsAllSystemDevicesShown));
            OnPropertyChanged(nameof(PopulateSystemDevicesButtonText));
        }

        RefreshDevices();

        _isSyncing = true;
        int addedInputs = 0;
        int addedOutputs = 0;

        try
        {
            foreach (var capDev in AvailableCaptureDevices)
            {
                var existing = Nodes.FirstOrDefault(n => n.IsInputDevice && string.Equals(n.DeviceId, capDev.Id, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    int idx = Nodes.Count(n => n.IsInputDevice) + 1;
                    string id = $"in-sys-{idx}";
                    while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)))
                        id = $"in-sys-{++idx}";

                    var inNode = new NodeViewModel(id, capDev.Name, AudioNodeType.InputDevice, InputColumnX, 50 + ((idx - 1) * VerticalNodeSpacing))
                    {
                        DeviceId = capDev.Id,
                        DeviceDisplayName = capDev.Name,
                        BufferFrameSize = _masterBufferFrameSize,
                        SampleRate = capDev.DefaultFormat.SampleRate,
                        BitDepth = capDev.DefaultFormat.BitDepth,
                        Channels = capDev.DefaultFormat.Channels,
                        ExclusiveMode = _enableExclusiveModeByDefault,
                        QualityMode = QualityMode.AutoBestSource,
                        Volume = 1.0f
                    };
                    AddNodeInternal(inNode);
                    addedInputs++;
                }
                else
                {
                    existing.Name = capDev.Name;
                    existing.DeviceDisplayName = capDev.Name;
                    existing.SampleRate = capDev.DefaultFormat.SampleRate;
                    existing.BitDepth = capDev.DefaultFormat.BitDepth;
                    existing.Channels = capDev.DefaultFormat.Channels;
                }
            }

            if (!Nodes.Any(n => n.IsMixerNode))
            {
                var mixer = new NodeViewModel("repeater-main", "Узел-Повторитель 1", AudioNodeType.Mixer, MixerColumnX, 50)
                {
                    BufferFrameSize = _masterBufferFrameSize,
                    SampleRate = 48000,
                    BitDepth = 32,
                    Channels = 2,
                    QualityMode = QualityMode.AutoBestSource,
                    EnableLimiter = true,
                    Volume = 1.0f
                };
                AddNodeInternal(mixer);
            }

            foreach (var renDev in AvailableRenderDevices)
            {
                var existing = Nodes.FirstOrDefault(n => n.IsOutputDevice && string.Equals(n.DeviceId, renDev.Id, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    int idx = Nodes.Count(n => n.IsOutputDevice) + 1;
                    string id = $"out-sys-{idx}";
                    while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)))
                        id = $"out-sys-{++idx}";

                    var outNode = new NodeViewModel(id, renDev.Name, AudioNodeType.OutputDevice, OutputColumnX, 50 + ((idx - 1) * VerticalNodeSpacing))
                    {
                        DeviceId = renDev.Id,
                        DeviceDisplayName = renDev.Name,
                        BufferFrameSize = _masterBufferFrameSize,
                        SampleRate = renDev.DefaultFormat.SampleRate,
                        BitDepth = renDev.DefaultFormat.BitDepth,
                        Channels = renDev.DefaultFormat.Channels,
                        ExclusiveMode = _enableExclusiveModeByDefault,
                        QualityMode = QualityMode.Manual,
                        Volume = 1.0f
                    };
                    AddNodeInternal(outNode);
                    addedOutputs++;
                }
                else
                {
                    existing.Name = renDev.Name;
                    existing.DeviceDisplayName = renDev.Name;
                    existing.SampleRate = renDev.DefaultFormat.SampleRate;
                    existing.BitDepth = renDev.DefaultFormat.BitDepth;
                    existing.Channels = renDev.DefaultFormat.Channels;
                }
            }

            AutoLayoutNodesCore();
        }
        finally
        {
            _isSyncing = false;
        }

        ResolveAutoQualityModes();
        UpdateDefaultRouteSelections();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
        StatusMessage = $"Отображены все аудиоустройства системы: входов {Nodes.Count(n => n.IsInputDevice)} (+{addedInputs}), выходов {Nodes.Count(n => n.IsOutputDevice)} (+{addedOutputs}).";
    }

    public void HideUnconnectedSystemDevices()
    {
        if (_isAllSystemDevicesShown)
        {
            _isAllSystemDevicesShown = false;
            OnPropertyChanged(nameof(IsAllSystemDevicesShown));
            OnPropertyChanged(nameof(PopulateSystemDevicesButtonText));
        }

        _isSyncing = true;
        int removedCount = 0;
        try
        {
            var unconnectedNodes = Nodes
                .Where(n => !Connections.Any(c => c.SourcePin.OwnerNode == n || c.TargetPin.OwnerNode == n))
                .ToList();

            foreach (var node in unconnectedNodes)
            {
                Nodes.Remove(node);
                removedCount++;
            }

            AutoLayoutNodesCore();
        }
        finally
        {
            _isSyncing = false;
        }

        ResolveAutoQualityModes();
        UpdateDefaultRouteSelections();
        OnPropertyChanged(nameof(ActiveRoutesCount));
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
        StatusMessage = $"Скрыты неиспользуемые устройства ({removedCount}). Активные узлы со связями сохранены.";
    }

    public void AutoLayoutNodes()
    {
        _isSyncing = true;
        try
        {
            AutoLayoutNodesCore();
        }
        finally
        {
            _isSyncing = false;
        }

        SyncGraphToDslAndTable();
        StatusMessage = "Узлы автоматически выровнены по колонкам без перекрытий.";
    }

    private void AutoLayoutNodesCore()
    {
        var inputs = Nodes.Where(n => n.IsInputDevice).ToList();
        var mixers = Nodes.Where(n => n.IsMixerNode).ToList();
        var outputs = Nodes.Where(n => n.IsOutputDevice).ToList();

        for (int i = 0; i < inputs.Count; i++)
        {
            inputs[i].X = InputColumnX;
            inputs[i].Y = 50.0 + (i * VerticalNodeSpacing);
        }

        for (int i = 0; i < outputs.Count; i++)
        {
            outputs[i].X = OutputColumnX;
            outputs[i].Y = 50.0 + (i * VerticalNodeSpacing);
        }

        var connectedMixers = mixers
            .Where(m => Connections.Any(c => c.SourcePin.OwnerNode == m || c.TargetPin.OwnerNode == m))
            .ToList();

        var unconnectedMixers = mixers
            .Where(m => !Connections.Any(c => c.SourcePin.OwnerNode == m || c.TargetPin.OwnerNode == m))
            .ToList();

        for (int pass = 0; pass < 3; pass++)
        {
            foreach (var mixer in connectedMixers)
            {
                var incomingNodes = Connections
                    .Where(c => c.TargetPin.OwnerNode == mixer)
                    .Select(c => c.SourcePin.OwnerNode)
                    .Distinct()
                    .ToList();

                var outgoingNodes = Connections
                    .Where(c => c.SourcePin.OwnerNode == mixer)
                    .Select(c => c.TargetPin.OwnerNode)
                    .Distinct()
                    .ToList();

                double targetX;
                double targetY;

                if (incomingNodes.Count > 0 && outgoingNodes.Count > 0)
                {
                    targetX = (incomingNodes.Average(n => n.X) + outgoingNodes.Average(n => n.X)) * 0.5;
                    targetY = (incomingNodes.Average(n => n.Y) + outgoingNodes.Average(n => n.Y)) * 0.5;
                }
                else if (incomingNodes.Count > 0)
                {
                    targetX = MixerColumnX;
                    targetY = incomingNodes.Average(n => n.Y);
                }
                else if (outgoingNodes.Count > 0)
                {
                    targetX = MixerColumnX;
                    targetY = outgoingNodes.Average(n => n.Y);
                }
                else
                {
                    targetX = MixerColumnX;
                    targetY = 50.0;
                }

                mixer.X = Math.Clamp(targetX, InputColumnX + 220.0, OutputColumnX - 220.0);
                mixer.Y = Math.Max(50.0, targetY);
            }
        }

        for (int iter = 0; iter < 25; iter++)
        {
            bool hadOverlap = false;
            for (int i = 0; i < connectedMixers.Count; i++)
            {
                var a = connectedMixers[i];
                for (int j = i + 1; j < connectedMixers.Count; j++)
                {
                    var b = connectedMixers[j];
                    if (Math.Abs(a.X - b.X) < 260.0)
                    {
                        double dist = b.Y - a.Y;
                        if (Math.Abs(dist) < VerticalNodeSpacing)
                        {
                            hadOverlap = true;
                            double overlap = VerticalNodeSpacing - Math.Abs(dist);
                            double shift = (overlap * 0.5) + 0.5;

                            if (dist >= 0)
                            {
                                a.Y -= shift;
                                b.Y += shift;
                            }
                            else
                            {
                                a.Y += shift;
                                b.Y -= shift;
                            }

                            if (a.Y < 50.0) a.Y = 50.0;
                            if (b.Y < 50.0) b.Y = 50.0;
                        }
                    }
                }
            }
            if (!hadOverlap) break;
        }

        double minY = connectedMixers.Select(m => m.Y).DefaultIfEmpty(50.0).Min();
        if (minY < 50.0)
        {
            double shiftDown = 50.0 - minY;
            foreach (var m in connectedMixers)
            {
                m.Y += shiftDown;
            }
        }

        double currentSlotY = 50.0;
        foreach (var unconnected in unconnectedMixers)
        {
            unconnected.X = MixerColumnX;
            while (connectedMixers.Any(m => Math.Abs(m.X - MixerColumnX) < 260.0 && Math.Abs(m.Y - currentSlotY) < VerticalNodeSpacing))
            {
                currentSlotY += VerticalNodeSpacing;
            }
            unconnected.Y = currentSlotY;
            currentSlotY += VerticalNodeSpacing;
        }

        foreach (var conn in Connections)
        {
            conn.UpdatePositions();
        }
    }

    public NodeViewModel DuplicateNode(NodeViewModel source)
    {
        ArgumentNullException.ThrowIfNull(source);

        int suffix = Nodes.Count + 1;
        string newId = $"{source.Id}-copy-{suffix}";
        while (Nodes.Any(n => string.Equals(n.Id, newId, StringComparison.OrdinalIgnoreCase)))
        {
            newId = $"{source.Id}-copy-{++suffix}";
        }

        var copy = new NodeViewModel(newId, $"{source.Name} (Копия)", source.NodeType, source.X + 40, source.Y + VerticalNodeSpacing)
        {
            DeviceId = source.DeviceId,
            DeviceDisplayName = source.DeviceDisplayName,
            SampleRate = source.SampleRate,
            BitDepth = source.BitDepth,
            Channels = source.Channels,
            BufferFrameSize = source.BufferFrameSize,
            ExclusiveMode = source.ExclusiveMode,
            QualityMode = source.QualityMode,
            EnableLimiter = source.EnableLimiter,
            Volume = source.Volume,
            IsMuted = source.IsMuted
        };
        copy.ResetDiagnostics();

        AddNodeInternal(copy);
        ResolveAutoQualityModes();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
        StatusMessage = $"Создана копия узла '{source.Name}'.";
        return copy;
    }

    public void RestartNode(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.ResetDiagnostics();
        _audioService.RestartNode(node.Id);

        string? engineErr = _audioService.GetNodeError(node.Id);
        if (!string.IsNullOrWhiteSpace(engineErr))
        {
            node.SetError(engineErr);
            StatusMessage = $"Ошибка при перезапуске узла '{node.Name}': {engineErr}";
        }
        else
        {
            StatusMessage = $"Узел '{node.Name}' успешно перезапущен.";
        }
    }

    public void DisconnectAllNodeLinks(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);

        var attached = Connections
            .Where(c => c.SourcePin.OwnerNode == node || c.TargetPin.OwnerNode == node)
            .ToList();

        foreach (var conn in attached)
        {
            conn.SourcePin.IsConnected = false;
            conn.TargetPin.IsConnected = false;
            Connections.Remove(conn);
        }

        OnPropertyChanged(nameof(ActiveRoutesCount));
        OnGraphModified();
        StatusMessage = $"Все связи узла '{node.Name}' отключены ({attached.Count}).";
    }

    public void RemoveNode(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);

        var attached = Connections
            .Where(c => c.SourcePin.OwnerNode == node || c.TargetPin.OwnerNode == node)
            .ToList();

        foreach (var conn in attached)
        {
            conn.SourcePin.IsConnected = false;
            conn.TargetPin.IsConnected = false;
            Connections.Remove(conn);
        }

        Nodes.Remove(node);
        UpdateDefaultRouteSelections();
        OnPropertyChanged(nameof(ActiveRoutesCount));
        OnGraphModified();
        StatusMessage = $"Узел '{node.Name}' удален.";
    }

    public void AddRouteFromTable()
    {
        if (SelectedNewRouteSource == null || SelectedNewRouteTarget == null)
        {
            StatusMessage = "Выберите узел-источник и узел-назначение для создания маршрута.";
            return;
        }

        var outPin = SelectedNewRouteSource.OutputPins.FirstOrDefault();
        var inPin = SelectedNewRouteTarget.InputPins.FirstOrDefault();

        if (outPin == null)
        {
            StatusMessage = $"Узел '{SelectedNewRouteSource.Name}' не имеет выходных портов.";
            return;
        }

        if (inPin == null)
        {
            StatusMessage = $"Узел '{SelectedNewRouteTarget.Name}' не имеет входных портов.";
            return;
        }

        if (ConnectPins(outPin, inPin))
        {
            StatusMessage = $"Маршрут добавлен: {SelectedNewRouteSource.Name} -> {SelectedNewRouteTarget.Name}";
        }
        else
        {
            StatusMessage = $"Не удалось создать маршрут {SelectedNewRouteSource.Name} -> {SelectedNewRouteTarget.Name} (уже существует или недопустим).";
        }
    }

    private void UpdateDefaultRouteSelections()
    {
        if (_selectedNewRouteSource == null || !Nodes.Contains(_selectedNewRouteSource))
        {
            SelectedNewRouteSource = Nodes.FirstOrDefault(n => n.OutputPins.Count > 0);
        }
        if (_selectedNewRouteTarget == null || !Nodes.Contains(_selectedNewRouteTarget))
        {
            SelectedNewRouteTarget = Nodes.FirstOrDefault(n => n.InputPins.Count > 0 && n != _selectedNewRouteSource)
                                     ?? Nodes.FirstOrDefault(n => n.InputPins.Count > 0);
        }
    }

    public void ZoomAtPoint(double targetScale, double anchorX, double anchorY)
    {
        if (double.IsNaN(targetScale) || double.IsInfinity(targetScale))
            return;
        if (double.IsNaN(anchorX) || double.IsInfinity(anchorX)) anchorX = 0.0;
        if (double.IsNaN(anchorY) || double.IsInfinity(anchorY)) anchorY = 0.0;

        double oldScale = _canvasScale;
        double newScale = Math.Clamp(targetScale, MinZoom, MaxZoom);
        double ratio = newScale / oldScale;

        CanvasTranslateX = anchorX - (anchorX - _canvasTranslateX) * ratio;
        CanvasTranslateY = anchorY - (anchorY - _canvasTranslateY) * ratio;
        CanvasScale = newScale;
    }

    public void ZoomAt(double targetScale, double anchorX, double anchorY) =>
        ZoomAtPoint(targetScale, anchorX, anchorY);

    public void ZoomIn()
    {
        double next = Math.Round((_canvasScale + ZoomStep) * 100.0) / 100.0;
        CanvasScale = Math.Clamp(next, MinZoom, MaxZoom);
    }

    public void ZoomOut()
    {
        double next = Math.Round((_canvasScale - ZoomStep) * 100.0) / 100.0;
        CanvasScale = Math.Clamp(next, MinZoom, MaxZoom);
    }

    public void ResetZoom()
    {
        CanvasScale = DefaultZoom;
        CanvasTranslateX = 0.0;
        CanvasTranslateY = 0.0;
    }

    public void ResetView() => ResetZoom();

    public void Pan(double deltaX, double deltaY)
    {
        if (!double.IsNaN(deltaX) && !double.IsInfinity(deltaX))
            CanvasTranslateX += deltaX;
        if (!double.IsNaN(deltaY) && !double.IsInfinity(deltaY))
            CanvasTranslateY += deltaY;
    }

    public void BeginInteractiveDrag() => _isInteractiveDragging = true;

    public void EndInteractiveDrag()
    {
        if (_isInteractiveDragging)
        {
            _isInteractiveDragging = false;
            SyncGraphToDslAndTable();
        }
    }

    public void LoadDefaultTemplate()
    {
        ClearGraph();

        var capDev = AvailableCaptureDevices.FirstOrDefault();
        var renDev = AvailableRenderDevices.FirstOrDefault();

        var inNode = new NodeViewModel("in-mic", capDev?.Name ?? "Микрофон / Вход", AudioNodeType.InputDevice, InputColumnX, 60)
        {
            DeviceId = capDev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = capDev?.Name ?? "Аудиовход WASAPI",
            BufferFrameSize = 64,
            SampleRate = capDev?.DefaultFormat.SampleRate ?? 48000,
            BitDepth = capDev?.DefaultFormat.BitDepth ?? 24,
            Channels = capDev?.DefaultFormat.Channels ?? 2,
            ExclusiveMode = _enableExclusiveModeByDefault,
            QualityMode = QualityMode.AutoBestSource,
            Volume = 1.0f
        };

        var repeaterNode = new NodeViewModel("repeater-main", "Узел-Повторитель 1", AudioNodeType.Mixer, MixerColumnX, 60)
        {
            BufferFrameSize = 64,
            SampleRate = 48000,
            BitDepth = 32,
            Channels = 2,
            QualityMode = QualityMode.AutoBestSource,
            EnableLimiter = true,
            Volume = 1.0f
        };

        var outNode = new NodeViewModel("out-speakers", renDev?.Name ?? "Динамики / Выход", AudioNodeType.OutputDevice, OutputColumnX, 60)
        {
            DeviceId = renDev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = renDev?.Name ?? "Аудиовыход WASAPI",
            BufferFrameSize = 64,
            SampleRate = renDev?.DefaultFormat.SampleRate ?? 48000,
            BitDepth = renDev?.DefaultFormat.BitDepth ?? 24,
            Channels = renDev?.DefaultFormat.Channels ?? 2,
            ExclusiveMode = _enableExclusiveModeByDefault,
            QualityMode = QualityMode.Manual,
            Volume = 1.0f
        };

        AddNodeInternal(inNode);
        AddNodeInternal(repeaterNode);
        AddNodeInternal(outNode);

        ConnectPins(inNode.OutputPins[0], repeaterNode.InputPins[0]);
        ConnectPins(repeaterNode.OutputPins[0], outNode.InputPins[0]);

        ResolveAutoQualityModes();
        UpdateDefaultRouteSelections();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
        StatusMessage = "Загружен стартовый шаблон маршрутизации: Вход -> Повторитель (AutoBest) -> Выход.";
    }

    public void AddInputNode()
    {
        int count = Nodes.Count(n => n.NodeType == AudioNodeType.InputDevice) + 1;
        string id = $"in-{count}";
        while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)))
            id = $"in-{++count}";

        var dev = AvailableCaptureDevices.ElementAtOrDefault(count - 1) ?? AvailableCaptureDevices.FirstOrDefault();
        var node = new NodeViewModel(id, dev?.Name ?? $"Вход {count}", AudioNodeType.InputDevice, InputColumnX, 50 + ((count - 1) * VerticalNodeSpacing))
        {
            DeviceId = dev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = dev?.Name ?? "WASAPI Вход",
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = dev?.DefaultFormat.SampleRate ?? 48000,
            BitDepth = dev?.DefaultFormat.BitDepth ?? 24,
            Channels = dev?.DefaultFormat.Channels ?? 2,
            ExclusiveMode = _enableExclusiveModeByDefault
        };
        AddNodeInternal(node);
        UpdateDefaultRouteSelections();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    public void AddRepeaterNode()
    {
        int count = Nodes.Count(n => n.NodeType == AudioNodeType.Mixer) + 1;
        string id = $"repeater-{count}";
        while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)))
            id = $"repeater-{++count}";

        var node = new NodeViewModel(id, $"Повторитель {count}", AudioNodeType.Mixer, MixerColumnX, 50 + ((count - 1) * VerticalNodeSpacing))
        {
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = 48000,
            BitDepth = 32,
            Channels = 2,
            QualityMode = QualityMode.AutoBestSource,
            EnableLimiter = true
        };
        AddNodeInternal(node);
        UpdateDefaultRouteSelections();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    public void AddOutputNode()
    {
        int count = Nodes.Count(n => n.NodeType == AudioNodeType.OutputDevice) + 1;
        string id = $"out-{count}";
        while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)))
            id = $"out-{++count}";

        var dev = AvailableRenderDevices.ElementAtOrDefault(count - 1) ?? AvailableRenderDevices.FirstOrDefault();
        var node = new NodeViewModel(id, dev?.Name ?? $"Выход {count}", AudioNodeType.OutputDevice, OutputColumnX, 50 + ((count - 1) * VerticalNodeSpacing))
        {
            DeviceId = dev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = dev?.Name ?? "WASAPI Выход",
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = dev?.DefaultFormat.SampleRate ?? 48000,
            BitDepth = dev?.DefaultFormat.BitDepth ?? 24,
            Channels = dev?.DefaultFormat.Channels ?? 2,
            ExclusiveMode = _enableExclusiveModeByDefault
        };
        AddNodeInternal(node);
        UpdateDefaultRouteSelections();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    private void AddNodeInternal(NodeViewModel node)
    {
        node.SyncAvailableDevices(AvailableCaptureDevices, AvailableRenderDevices);
        node.OnChanged = OnGraphModified;
        node.OnDuplicateRequested = n => DuplicateNode(n);
        node.OnDisconnectAllRequested = DisconnectAllNodeLinks;
        node.OnDeleteRequested = RemoveNode;
        node.OnRestartRequested = n => RestartNode(n);
        Nodes.Add(node);
    }

    public bool ConnectPins(NodePinViewModel sourcePin, NodePinViewModel targetPin)
    {
        if (sourcePin == null || targetPin == null) return false;
        if (sourcePin.IsInput == targetPin.IsInput) return false;

        var outPin = sourcePin.IsInput ? targetPin : sourcePin;
        var inPin = sourcePin.IsInput ? sourcePin : targetPin;

        if (outPin.OwnerNode == inPin.OwnerNode) return false;

        if (_autoCreateRepeaterOnDirectConnect &&
            outPin.OwnerNode.IsInputDevice &&
            inPin.OwnerNode.IsOutputDevice)
        {
            var existingBridge = Nodes.FirstOrDefault(n =>
                n.IsMixerNode &&
                Connections.Any(c => c.SourcePin.OwnerNode == outPin.OwnerNode && c.TargetPin.OwnerNode == n) &&
                Connections.Any(c => c.SourcePin.OwnerNode == n && c.TargetPin.OwnerNode == inPin.OwnerNode));

            if (existingBridge != null)
            {
                return false;
            }

            int repIndex = Nodes.Count(n => n.IsMixerNode) + 1;
            string repId = $"repeater-{repIndex}";
            while (Nodes.Any(n => string.Equals(n.Id, repId, StringComparison.OrdinalIgnoreCase)))
            {
                repId = $"repeater-{++repIndex}";
            }

            double midX = (outPin.OwnerNode.X + inPin.OwnerNode.X) * 0.5;
            double midY = (outPin.OwnerNode.Y + inPin.OwnerNode.Y) * 0.5;

            var blockingUnconnected = Nodes.FirstOrDefault(n =>
                n.IsMixerNode &&
                !Connections.Any(c => c.SourcePin.OwnerNode == n || c.TargetPin.OwnerNode == n) &&
                Math.Abs(n.X - midX) < 220 && Math.Abs(n.Y - midY) < 260);

            if (blockingUnconnected != null)
            {
                blockingUnconnected.Y += VerticalNodeSpacing;
            }

            while (Nodes.Any(n => Math.Abs(n.X - midX) < 220 && Math.Abs(n.Y - midY) < 260))
            {
                midY += VerticalNodeSpacing;
            }

            bool prevSync = _isSyncing;
            _isSyncing = true;
            try
            {
                var autoRepeater = new NodeViewModel(repId, $"Повторитель {repIndex}", AudioNodeType.Mixer, midX, midY)
                {
                    BufferFrameSize = _masterBufferFrameSize,
                    SampleRate = outPin.OwnerNode.SampleRate,
                    BitDepth = Math.Max(outPin.OwnerNode.BitDepth, inPin.OwnerNode.BitDepth),
                    Channels = Math.Max(outPin.OwnerNode.Channels, inPin.OwnerNode.Channels),
                    QualityMode = QualityMode.AutoBestSource,
                    EnableLimiter = true,
                    Volume = 1.0f
                };

                AddNodeInternal(autoRepeater);

                string id1 = $"link-{outPin.OwnerNode.Id}-{autoRepeater.Id}";
                var conn1 = new ConnectionViewModel(id1, outPin, autoRepeater.InputPins[0])
                {
                    OnChanged = OnGraphModified
                };
                Connections.Add(conn1);

                string id2 = $"link-{autoRepeater.Id}-{inPin.OwnerNode.Id}";
                var conn2 = new ConnectionViewModel(id2, autoRepeater.OutputPins[0], inPin)
                {
                    OnChanged = OnGraphModified
                };
                Connections.Add(conn2);
            }
            finally
            {
                _isSyncing = prevSync;
            }

            ResolveAutoQualityModes();
            OnPropertyChanged(nameof(ActiveRoutesCount));
            OnGraphModified();
            StatusMessage = $"Автоматически создан узел-повторитель для связи '{outPin.OwnerNode.Name}' -> '{inPin.OwnerNode.Name}'.";
            return true;
        }

        if (Connections.Any(c => c.SourcePin.OwnerNode == outPin.OwnerNode && c.TargetPin.OwnerNode == inPin.OwnerNode))
            return false;

        string id = $"link-{outPin.OwnerNode.Id}-{inPin.OwnerNode.Id}";
        var connection = new ConnectionViewModel(id, outPin, inPin)
        {
            OnChanged = OnGraphModified
        };

        Connections.Add(connection);
        ResolveAutoQualityModes();
        OnPropertyChanged(nameof(ActiveRoutesCount));
        OnGraphModified();
        return true;
    }

    public void DeleteSelected()
    {
        var selectedNodes = Nodes.Where(n => n.IsSelected).ToList();
        var selectedConnections = Connections.Where(c => c.IsSelected).ToList();

        foreach (var conn in selectedConnections)
        {
            conn.SourcePin.IsConnected = false;
            conn.TargetPin.IsConnected = false;
            Connections.Remove(conn);
        }

        foreach (var node in selectedNodes)
        {
            var attachedConns = Connections.Where(c => c.SourcePin.OwnerNode == node || c.TargetPin.OwnerNode == node).ToList();
            foreach (var conn in attachedConns)
            {
                conn.SourcePin.IsConnected = false;
                conn.TargetPin.IsConnected = false;
                Connections.Remove(conn);
            }
            Nodes.Remove(node);
        }

        UpdateDefaultRouteSelections();
        OnPropertyChanged(nameof(ActiveRoutesCount));
        OnGraphModified();
    }

    public void ClearGraph()
    {
        StopEngine();
        Connections.Clear();
        Nodes.Clear();
        RouteRows.Clear();
        PendingConnectionSource = null;
        _isAllSystemDevicesShown = false;
        OnPropertyChanged(nameof(IsAllSystemDevicesShown));
        OnPropertyChanged(nameof(PopulateSystemDevicesButtonText));
        UpdateDefaultRouteSelections();
        OnPropertyChanged(nameof(ActiveRoutesCount));
        OnGraphModified();
    }

    private void OnGraphModified()
    {
        if (_isSyncing || _isInteractiveDragging) return;
        ResolveAutoQualityModes();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    public AudioRoutingGraphModel BuildCoreGraphModel()
    {
        ResolveAutoQualityModes();

        var graph = new AudioRoutingGraphModel();

        foreach (var n in Nodes)
        {
            var encoding = n.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
            var format = new AudioFormat(n.SampleRate, n.BitDepth, n.Channels, encoding);
            var streamConfig = new AudioStreamConfig(n.BufferFrameSize, n.ExclusiveMode, n.SampleRate, n.BitDepth, n.Channels);
            string adapterName = string.IsNullOrWhiteSpace(n.DeviceDisplayName) ? n.Name : n.DeviceDisplayName;

            AudioNode coreNode;
            if (n.NodeType == AudioNodeType.InputDevice)
            {
                coreNode = new InputDeviceNode(n.Id, n.Name, n.DeviceId, adapterName, format, streamConfig)
                {
                    QualityMode = n.QualityMode
                };
            }
            else if (n.NodeType == AudioNodeType.OutputDevice)
            {
                coreNode = new OutputDeviceNode(n.Id, n.Name, n.DeviceId, adapterName, format, streamConfig);
            }
            else
            {
                var mixer = new AudioMixerNode(n.Id, n.Name, n.Channels, format)
                {
                    QualityMode = n.QualityMode,
                    EnableSafetyLimiter = n.EnableLimiter
                };
                coreNode = mixer;
            }

            coreNode.PositionX = n.X;
            coreNode.PositionY = n.Y;
            coreNode.Volume = n.Volume;
            coreNode.IsMuted = n.IsMuted;

            graph.AddNode(coreNode);
        }

        foreach (var conn in Connections)
        {
            try
            {
                var link = graph.Connect(conn.SourcePin.OwnerNode.Id, conn.TargetPin.OwnerNode.Id);
                link.Volume = conn.Volume;
                link.IsMuted = conn.IsMuted;
            }
            catch
            {
            }
        }

        return graph;
    }

    public void SyncGraphToDslAndTable()
    {
        if (_isSyncing) return;
        _isSyncing = true;
        try
        {
            var graph = BuildCoreGraphModel();
            var positions = Nodes.ToDictionary(n => n.Id, n => (n.X, n.Y), StringComparer.OrdinalIgnoreCase);
            DslText = _dslService.FormatGraphToDsl(graph, positions);
            DslErrorMessage = null;

            RouteRows.Clear();
            foreach (var conn in Connections)
            {
                RouteRowViewModel row = null!;
                row = new RouteRowViewModel(
                    conn.Id,
                    conn.SourcePin.OwnerNode.Id,
                    conn.SourcePin.OwnerNode.Name,
                    conn.TargetPin.OwnerNode.Id,
                    conn.TargetPin.OwnerNode.Name)
                {
                    Volume = conn.Volume,
                    IsMuted = conn.IsMuted,
                    SampleRate = conn.TargetPin.OwnerNode.SampleRate,
                    BitDepth = conn.TargetPin.OwnerNode.BitDepth,
                    Channels = conn.TargetPin.OwnerNode.Channels,
                    BufferFrames = conn.TargetPin.OwnerNode.BufferFrameSize,
                    QualityMode = conn.TargetPin.OwnerNode.QualityMode,
                    OnChanged = () =>
                    {
                        conn.Volume = row.Volume;
                        conn.IsMuted = row.IsMuted;
                        OnGraphModified();
                    },
                    OnDeleteRequested = (r) =>
                    {
                        conn.SourcePin.IsConnected = false;
                        conn.TargetPin.IsConnected = false;
                        Connections.Remove(conn);
                        RouteRows.Remove(r);
                        OnPropertyChanged(nameof(ActiveRoutesCount));
                        OnGraphModified();
                    }
                };
                RouteRows.Add(row);
            }
        }
        finally
        {
            _isSyncing = false;
        }
    }

    public void ApplyDslText()
    {
        var result = _dslService.ParseDslToGraph(DslText);
        if (!result.Success || result.Graph == null)
        {
            DslErrorMessage = string.Join(Environment.NewLine, result.Errors);
            StatusMessage = "Ошибка в синтаксисе строки/скрипта!";
            return;
        }

        DslErrorMessage = null;
        _isSyncing = true;
        try
        {
            Connections.Clear();
            Nodes.Clear();
            RouteRows.Clear();

            foreach (var node in result.Graph.Nodes)
            {
                if (!result.NodePositions.TryGetValue(node.Id, out var pos))
                {
                    pos = (100, 100);
                }

                var vm = new NodeViewModel(node.Id, node.Name, node.NodeType, pos.X, pos.Y)
                {
                    Volume = node.Volume,
                    IsMuted = node.IsMuted
                };

                if (node is InputDeviceNode inDevice)
                {
                    vm.DeviceId = inDevice.DeviceId;
                    vm.DeviceDisplayName = inDevice.Name;
                    vm.SampleRate = inDevice.DeviceFormat.SampleRate;
                    vm.BitDepth = inDevice.DeviceFormat.BitDepth;
                    vm.Channels = inDevice.DeviceFormat.Channels;
                    vm.BufferFrameSize = inDevice.StreamConfig.BufferFrameSize;
                    vm.ExclusiveMode = inDevice.StreamConfig.ExclusiveMode;
                }
                else if (node is OutputDeviceNode outDevice)
                {
                    vm.DeviceId = outDevice.DeviceId;
                    vm.DeviceDisplayName = outDevice.Name;
                    vm.SampleRate = outDevice.DeviceFormat.SampleRate;
                    vm.BitDepth = outDevice.DeviceFormat.BitDepth;
                    vm.Channels = outDevice.DeviceFormat.Channels;
                    vm.BufferFrameSize = outDevice.StreamConfig.BufferFrameSize;
                    vm.ExclusiveMode = outDevice.StreamConfig.ExclusiveMode;
                }
                else if (node is AudioMixerNode mixer)
                {
                    vm.SampleRate = mixer.BusFormat?.SampleRate ?? 48000;
                    vm.BitDepth = mixer.BusFormat?.BitDepth ?? 32;
                    vm.Channels = mixer.BusFormat?.Channels ?? 2;
                    vm.QualityMode = mixer.QualityMode;
                    vm.EnableLimiter = mixer.EnableSafetyLimiter;
                }

                AddNodeInternal(vm);
            }

            foreach (var link in result.Graph.Links)
            {
                var srcNode = Nodes.FirstOrDefault(n => n.Id.Equals(link.SourceNodeId, StringComparison.OrdinalIgnoreCase));
                var tgtNode = Nodes.FirstOrDefault(n => n.Id.Equals(link.TargetNodeId, StringComparison.OrdinalIgnoreCase));

                if (srcNode != null && tgtNode != null && srcNode.OutputPins.Count > 0 && tgtNode.InputPins.Count > 0)
                {
                    var conn = new ConnectionViewModel(link.Id, srcNode.OutputPins[0], tgtNode.InputPins[0])
                    {
                        Volume = link.Volume,
                        IsMuted = link.IsMuted,
                        OnChanged = OnGraphModified
                    };
                    Connections.Add(conn);
                }
            }

            ResolveAutoQualityModes();
            UpdateDefaultRouteSelections();
            OnPropertyChanged(nameof(ActiveRoutesCount));
            StatusMessage = "Карта маршрутизации успешно обновлена из строки DSL.";
        }
        finally
        {
            _isSyncing = false;
        }

        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    private void ApplyGraphToEngine()
    {
        try
        {
            var graph = BuildCoreGraphModel();
            _audioService.ApplyGraph(graph, _masterBufferFrameSize);
            UpdateLatencyDisplay();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка обновления графа: {ex.Message}";
        }
    }

    private void UpdateLatencyDisplay()
    {
        double latency = _sampleRate > 0 ? ((double)_masterBufferFrameSize / _sampleRate) * 1000.0 : 1.33;
        MeasuredLatencyMs = Math.Round(latency, 2);
        OnPropertyChanged(nameof(LatencyDisplay));
    }

    public void TogglePlayback()
    {
        if (IsRunning) StopEngine();
        else StartEngine();
    }

    public void StartEngine()
    {
        try
        {
            _audioService.ClearAllNodeErrors();
            _audioService.ResetXrunCounters();
            foreach (var n in Nodes)
            {
                n.ResetDiagnostics();
            }

            ApplyGraphToEngine();
            _audioService.Start();
            IsRunning = true;

            foreach (var n in Nodes)
            {
                string? err = _audioService.GetNodeError(n.Id);
                if (!string.IsNullOrWhiteSpace(err))
                {
                    n.SetError(err);
                }
            }

            StatusMessage = $"Повторитель активен. Буфер: {_masterBufferFrameSize} сэмплов (~{_measuredLatencyMs:0.0} мс).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка запуска аудиопотока: {ex.Message}";
            IsRunning = false;
        }
    }

    public void StopEngine()
    {
        try
        {
            _audioService.Stop();
            IsRunning = false;
            _audioService.ClearAllNodeErrors();
            _audioService.ResetXrunCounters();
            foreach (var n in Nodes)
            {
                n.ResetDiagnostics();
            }
            StatusMessage = "Повторитель остановлен.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка остановки: {ex.Message}";
        }
    }

    public string ExportPresetToJson(string presetName = "MyPreset")
    {
        var graph = BuildCoreGraphModel();
        var engineSettings = new NodeAudioRepeater.Core.Serialization.Dtos.EngineSettingsDto
        {
            DefaultLatency = _masterBufferFrameSize
        };
        var presetDto = graph.ToPresetDto(presetName, engineSettings);
        return _presetManager.ExportToJson(presetDto);
    }

    public void SavePreset() => SavePreset(null);

    public void SavePreset(string? customFilePath)
    {
        try
        {
            var graph = BuildCoreGraphModel();
            var engineSettings = new NodeAudioRepeater.Core.Serialization.Dtos.EngineSettingsDto
            {
                DefaultLatency = _masterBufferFrameSize
            };
            var presetDto = graph.ToPresetDto("MyPreset", engineSettings);

            string filePath = customFilePath ?? GetDefaultPresetFilePath();
            _presetManager.SaveToFile(filePath, presetDto);
            StatusMessage = $"Пресет сохранен: {filePath}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка сохранения пресета: {ex.Message}";
        }
    }

    public void LoadPreset() => LoadPreset(null);

    public void LoadPreset(string? customFilePath)
    {
        try
        {
            string filePath = customFilePath ?? GetDefaultPresetFilePath();

            if (!File.Exists(filePath))
            {
                StatusMessage = "Файл пресета не найден. Сначала сохраните пресет.";
                return;
            }

            _presetManager.LoadFromFile(filePath, out var report);
            ApplyPresetReport(report);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка загрузки пресета: {ex.Message}";
        }
    }

    public PresetLoadReport? LoadPresetFromJson(string json)
    {
        try
        {
            var report = _presetManager.ImportFromJson(json);
            ApplyPresetReport(report);
            return report;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка загрузки пресета: {ex.Message}";
            return null;
        }
    }

    public void ApplyPresetReport(PresetLoadReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (!report.Success)
        {
            StatusMessage = $"Ошибка валидации пресета: {report.Validation.Errors.FirstOrDefault()?.Message}";
            return;
        }

        LastDeviceResolutionReport = report.DeviceResolutions;
        RefreshDevices();

        var dto = report.Preset;
        var graph = dto.ToGraphModel();
        _masterBufferFrameSize = Math.Clamp(dto.EngineSettings?.DefaultLatency ?? 64, 16, 4096);
        OnPropertyChanged(nameof(MasterBufferFrameSize));
        UpdateLatencyDisplay();

        _isSyncing = true;
        try
        {
            Connections.Clear();
            Nodes.Clear();
            RouteRows.Clear();

            foreach (var node in graph.Nodes)
            {
                var vm = new NodeViewModel(node.Id, node.Name, node.NodeType, node.PositionX, node.PositionY)
                {
                    Volume = node.Volume,
                    IsMuted = node.IsMuted
                };

                var resolution = report.DeviceResolutions?.Resolutions
                    .FirstOrDefault(r => string.Equals(r.NodeId, node.Id, StringComparison.OrdinalIgnoreCase));

                if (node is InputDeviceNode inDev)
                {
                    vm.SampleRate = inDev.DeviceFormat.SampleRate;
                    vm.BitDepth = inDev.DeviceFormat.BitDepth;
                    vm.Channels = inDev.DeviceFormat.Channels;
                    vm.BufferFrameSize = inDev.StreamConfig.BufferFrameSize;
                    vm.ExclusiveMode = inDev.StreamConfig.ExclusiveMode;
                    vm.QualityMode = inDev.QualityMode;

                    if (resolution?.MatchedDevice != null)
                    {
                        vm.DeviceId = resolution.MatchedDevice.Id;
                        vm.DeviceDisplayName = resolution.MatchedDevice.Name;
                    }
                    else if (resolution?.Status == DeviceResolutionStatus.MissingPlaceholder)
                    {
                        vm.DeviceId = inDev.DeviceId;
                        vm.DeviceDisplayName = $"{inDev.Name} (Отключено)";
                    }
                    else
                    {
                        vm.DeviceId = inDev.DeviceId;
                        vm.DeviceDisplayName = inDev.Name;
                    }
                }
                else if (node is OutputDeviceNode outDev)
                {
                    vm.SampleRate = outDev.DeviceFormat.SampleRate;
                    vm.BitDepth = outDev.DeviceFormat.BitDepth;
                    vm.Channels = outDev.DeviceFormat.Channels;
                    vm.BufferFrameSize = outDev.StreamConfig.BufferFrameSize;
                    vm.ExclusiveMode = outDev.StreamConfig.ExclusiveMode;

                    if (resolution?.MatchedDevice != null)
                    {
                        vm.DeviceId = resolution.MatchedDevice.Id;
                        vm.DeviceDisplayName = resolution.MatchedDevice.Name;
                    }
                    else if (resolution?.Status == DeviceResolutionStatus.MissingPlaceholder)
                    {
                        vm.DeviceId = outDev.DeviceId;
                        vm.DeviceDisplayName = $"{outDev.Name} (Отключено)";
                    }
                    else
                    {
                        vm.DeviceId = outDev.DeviceId;
                        vm.DeviceDisplayName = outDev.Name;
                    }
                }
                else if (node is AudioMixerNode mixer)
                {
                    vm.SampleRate = mixer.BusFormat?.SampleRate ?? 48000;
                    vm.BitDepth = mixer.BusFormat?.BitDepth ?? 32;
                    vm.Channels = mixer.BusFormat?.Channels ?? 2;
                    vm.QualityMode = mixer.QualityMode;
                    vm.EnableLimiter = mixer.EnableSafetyLimiter;
                }

                AddNodeInternal(vm);
            }

            foreach (var link in graph.Links)
            {
                var src = Nodes.FirstOrDefault(n => n.Id.Equals(link.SourceNodeId, StringComparison.OrdinalIgnoreCase));
                var tgt = Nodes.FirstOrDefault(n => n.Id.Equals(link.TargetNodeId, StringComparison.OrdinalIgnoreCase));
                if (src != null && tgt != null && src.OutputPins.Count > 0 && tgt.InputPins.Count > 0)
                {
                    var conn = new ConnectionViewModel(link.Id, src.OutputPins[0], tgt.InputPins[0])
                    {
                        Volume = link.Volume,
                        IsMuted = link.IsMuted,
                        OnChanged = OnGraphModified
                    };
                    Connections.Add(conn);
                }
            }

            ResolveAutoQualityModes();
            UpdateDefaultRouteSelections();
            OnPropertyChanged(nameof(ActiveRoutesCount));
        }
        finally
        {
            _isSyncing = false;
        }

        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
        StatusMessage = report.DeviceResolutions?.HasMissingDevices == true
            ? $"Пресет загружен (недоступных устройств: {report.DeviceResolutions.MissingDeviceCount})."
            : "Пресет успешно загружен.";
    }

    private static string GetDefaultPresetFilePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string saveDir = Path.Combine(appData, "NodeAudioRepeater", "Presets");
        return Path.Combine(saveDir, "routing_preset.json");
    }

    public void UpdateNodeTelemetry(DateTimeOffset? timestampOverride = null)
    {
        DateTimeOffset now = timestampOverride ?? Clock();

        if (!_isRunning)
        {
            foreach (var n in Nodes)
            {
                if (n.PeakLevel > 0f) n.PeakLevel = 0f;
            }
            return;
        }

        var stats = _audioService.GetStats();
        Underruns = stats.Underruns;
        Overruns = stats.Overruns;
        SampleRate = stats.SampleRate;

        foreach (var n in Nodes)
        {
            float peak = _audioService.GetPeakLevel(n.Id);
            if (peak < n.PeakLevel)
            {
                n.PeakLevel = Math.Max(0f, n.PeakLevel - 0.05f);
            }
            else
            {
                n.PeakLevel = peak;
            }

            string? err = _audioService.GetNodeError(n.Id);
            if (!string.IsNullOrWhiteSpace(err))
            {
                n.SetError(err);
            }
            else if (n.HasError)
            {
                n.ClearError();
            }

            var (nodeUnderruns, nodeOverruns) = _audioService.GetNodeXrunCounts(n.Id);
            n.UpdateXrunState(nodeUnderruns, nodeOverruns, now);
        }
    }

    private void OnMeterTick(object? sender, EventArgs e)
    {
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