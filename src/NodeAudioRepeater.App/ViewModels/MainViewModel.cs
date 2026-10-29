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

    private readonly DesktopAudioService _audioService;
    private readonly bool _ownsAudioService;
    private readonly StringDslService _dslService;
    private readonly PresetManager _presetManager;
    private readonly DispatcherTimer _meterTimer;

    private AppViewMode _currentViewMode = AppViewMode.NodeGraph;
    private bool _isRunning;
    private int _masterBufferFrameSize = 64; // Default ultra-low-latency 64 frames (~1.3ms @ 48kHz)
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

    private double _canvasScale = DefaultZoom;
    private double _canvasTranslateX;
    private double _canvasTranslateY;

    private NodePinViewModel? _pendingConnectionSource;

    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public ObservableCollection<ConnectionViewModel> Connections { get; } = [];
    public ObservableCollection<RouteRowViewModel> RouteRows { get; } = [];
    public ObservableCollection<AudioDeviceInfo> AvailableCaptureDevices { get; } = [];
    public ObservableCollection<AudioDeviceInfo> AvailableRenderDevices { get; } = [];

    public DesktopAudioService AudioService => _audioService;
    public PresetDeviceResolutionReport? LastDeviceResolutionReport { get; private set; }

    public static int[] AvailableBufferSizes => [64, 128, 256, 512, 1024];
    public static QualityMode[] AvailableQualityModes => [QualityMode.Manual, QualityMode.AutoWorstSource, QualityMode.AutoBestSource];
    public static int[] AvailableSampleRates => [44100, 48000, 96000, 192000];
    public static int[] AvailableBitDepths => [16, 24, 32];
    public static int[] AvailableChannels => [1, 2, 6, 8];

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
                UpdateLatencyDisplay();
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

    public MainViewModel(
        DesktopAudioService? audioService = null,
        StringDslService? dslService = null)
    {
        _ownsAudioService = audioService == null;
        _audioService = audioService ?? new DesktopAudioService();
        _dslService = dslService ?? new StringDslService();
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

        SubscribeToDeviceEvents();
        RefreshDevices();
        LoadDefaultTemplate();

        // 30 FPS meter timer for smooth VU feedback and statistics
        _meterTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _meterTimer.Tick += OnMeterTick;
        _meterTimer.Start();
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
                // Ignore if application is shutting down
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

        var inNode = new NodeViewModel("in-mic", capDev?.Name ?? "Микрофон / Вход", AudioNodeType.InputDevice, 60, 100)
        {
            DeviceId = capDev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = capDev?.Name ?? "Аудиовход WASAPI",
            BufferFrameSize = 64,
            SampleRate = 48000,
            BitDepth = 24,
            Channels = 2,
            Volume = 1.0f
        };

        var repeaterNode = new NodeViewModel("repeater-main", "Узел-Повторитель 1", AudioNodeType.Mixer, 380, 140)
        {
            BufferFrameSize = 64,
            SampleRate = 48000,
            BitDepth = 32,
            Channels = 2,
            QualityMode = QualityMode.AutoBestSource,
            EnableLimiter = true,
            Volume = 1.0f
        };

        var outNode = new NodeViewModel("out-speakers", renDev?.Name ?? "Динамики / Выход", AudioNodeType.OutputDevice, 720, 100)
        {
            DeviceId = renDev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = renDev?.Name ?? "Аудиовыход WASAPI",
            BufferFrameSize = 64,
            SampleRate = 48000,
            BitDepth = 24,
            Channels = 2,
            Volume = 1.0f
        };

        AddNodeInternal(inNode);
        AddNodeInternal(repeaterNode);
        AddNodeInternal(outNode);

        // Connect In -> Repeater and Repeater -> Out
        ConnectPins(inNode.OutputPins[0], repeaterNode.InputPins[0]);
        ConnectPins(repeaterNode.OutputPins[0], outNode.InputPins[0]);

        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
        StatusMessage = "Загружен стартовый шаблон маршрутизации: Вход -> Повторитель (AutoBest) -> Выход.";
    }

    public void AddInputNode()
    {
        int count = Nodes.Count(n => n.NodeType == AudioNodeType.InputDevice) + 1;
        var dev = AvailableCaptureDevices.ElementAtOrDefault(count - 1) ?? AvailableCaptureDevices.FirstOrDefault();
        var node = new NodeViewModel($"in-{count}", dev?.Name ?? $"Вход {count}", AudioNodeType.InputDevice, 60, 80 + (count * 90))
        {
            DeviceId = dev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = dev?.Name ?? "WASAPI Вход",
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = 48000,
            BitDepth = 24,
            Channels = 2
        };
        AddNodeInternal(node);
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    public void AddRepeaterNode()
    {
        int count = Nodes.Count(n => n.NodeType == AudioNodeType.Mixer) + 1;
        var node = new NodeViewModel($"repeater-{count}", $"Повторитель {count}", AudioNodeType.Mixer, 380, 80 + (count * 90))
        {
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = 48000,
            BitDepth = 32,
            Channels = 2,
            QualityMode = QualityMode.AutoBestSource,
            EnableLimiter = true
        };
        AddNodeInternal(node);
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    public void AddOutputNode()
    {
        int count = Nodes.Count(n => n.NodeType == AudioNodeType.OutputDevice) + 1;
        var dev = AvailableRenderDevices.ElementAtOrDefault(count - 1) ?? AvailableRenderDevices.FirstOrDefault();
        var node = new NodeViewModel($"out-{count}", dev?.Name ?? $"Выход {count}", AudioNodeType.OutputDevice, 720, 80 + (count * 90))
        {
            DeviceId = dev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = dev?.Name ?? "WASAPI Выход",
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = 48000,
            BitDepth = 24,
            Channels = 2
        };
        AddNodeInternal(node);
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    private void AddNodeInternal(NodeViewModel node)
    {
        node.SyncAvailableDevices(AvailableCaptureDevices, AvailableRenderDevices);
        node.OnChanged = OnGraphModified;
        Nodes.Add(node);
    }

    public bool ConnectPins(NodePinViewModel sourcePin, NodePinViewModel targetPin)
    {
        if (sourcePin == null || targetPin == null) return false;
        if (sourcePin.IsInput == targetPin.IsInput) return false; // Must be output -> input

        var outPin = sourcePin.IsInput ? targetPin : sourcePin;
        var inPin = sourcePin.IsInput ? sourcePin : targetPin;

        if (outPin.OwnerNode == inPin.OwnerNode) return false; // No self loops

        // Avoid duplicate links
        if (Connections.Any(c => c.SourcePin == outPin && c.TargetPin == inPin))
            return false;

        string id = $"link-{outPin.OwnerNode.Id}-{inPin.OwnerNode.Id}";
        var connection = new ConnectionViewModel(id, outPin, inPin)
        {
            OnChanged = OnGraphModified
        };

        Connections.Add(connection);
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
        OnPropertyChanged(nameof(ActiveRoutesCount));
        OnGraphModified();
    }

    private void OnGraphModified()
    {
        if (_isSyncing || _isInteractiveDragging) return;
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    public AudioRoutingGraphModel BuildCoreGraphModel()
    {
        var graph = new AudioRoutingGraphModel();

        foreach (var n in Nodes)
        {
            var encoding = n.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
            var format = new AudioFormat(n.SampleRate, n.BitDepth, n.Channels, encoding);
            var streamConfig = new AudioStreamConfig(n.BufferFrameSize, false, n.SampleRate, n.BitDepth, n.Channels);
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
                // Ignore invalid connection attempts in model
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

            // Sync Table Rows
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
                        Connections.Remove(conn);
                        RouteRows.Remove(r);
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
                }
                else if (node is OutputDeviceNode outDevice)
                {
                    vm.DeviceId = outDevice.DeviceId;
                    vm.DeviceDisplayName = outDevice.Name;
                    vm.SampleRate = outDevice.DeviceFormat.SampleRate;
                    vm.BitDepth = outDevice.DeviceFormat.BitDepth;
                    vm.Channels = outDevice.DeviceFormat.Channels;
                    vm.BufferFrameSize = outDevice.StreamConfig.BufferFrameSize;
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
            ApplyGraphToEngine();
            _audioService.Start();
            IsRunning = true;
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

    private void OnMeterTick(object? sender, EventArgs e)
    {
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
        }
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