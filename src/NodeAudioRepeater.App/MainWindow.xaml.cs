using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;

namespace NodeAudioRepeater.App;

/// <summary>
/// Main application window supporting both App-managed Headless Tray teardown (zero visual remnants, zero leaks)
/// and standalone construction for automated UI tests.
/// </summary>
public partial class MainWindow : Window
{
    private enum PendingCloseAction
    {
        None = 0,
        CloseToTray = 1,
        ExitApplication = 2
    }

    private MainViewModel? _viewModel;
    private readonly TrayIconService? _standaloneTrayIconService;
    private readonly bool _isAppManaged;
    private readonly bool _ownsViewModel;
    private bool _isExplicitExitRequested;
    private bool _isDetached;
    private PendingCloseAction _pendingCloseAction = PendingCloseAction.None;

    public MainViewModel ViewModel => _viewModel!;

    public event EventHandler? BeforeCloseToTray;
    public event EventHandler? ClosedToTray;
    public event EventHandler? CloseToTrayRequested;
    public event EventHandler? ExplicitCloseRequested;

    public MainWindow() : this(null, isAppManaged: false)
    {
    }

    public MainWindow(MainViewModel? viewModel) : this(viewModel, isAppManaged: false)
    {
    }

    public MainWindow(MainViewModel? viewModel, bool isAppManaged)
    {
        InitializeComponent();
        _isAppManaged = isAppManaged;
        _ownsViewModel = viewModel == null && !isAppManaged;
        _viewModel = viewModel ?? new MainViewModel();
        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        SyncTransformsFromViewModel();

        if (!_isAppManaged)
        {
            _viewModel.OnMinimizeToTrayRequested = MoveToBackgroundTray;

            _standaloneTrayIconService = new TrayIconService
            {
                IsEngineRunningProvider = () => _viewModel?.IsRunning ?? false,
                XrunStatsProvider = () => _viewModel != null ? (_viewModel.Underruns, _viewModel.Overruns) : (0, 0)
            };
            _standaloneTrayIconService.RestoreRequested += (_, _) => Dispatcher.Invoke(RestoreFromBackgroundTray);
            _standaloneTrayIconService.ToggleEngineRequested += (_, _) => Dispatcher.Invoke(() =>
            {
                _viewModel?.TogglePlayback();
                UpdateTrayTooltip();
            });
            _standaloneTrayIconService.ResetXrunRequested += (_, _) => Dispatcher.Invoke(() =>
            {
                _viewModel?.ResetXrunCountersCommand.Execute(null);
                UpdateTrayTooltip();
            });
            _standaloneTrayIconService.ExitRequested += (_, _) => Dispatcher.Invoke(() =>
            {
                _isExplicitExitRequested = true;
                Close();
            });
        }

        Loaded += OnMainWindowLoaded;
        Closing += OnMainWindowClosing;
        Closed += OnMainWindowClosed;
    }

    /// <summary>
    /// Initiates a clean hide + native Close() when transitioning to Headless Tray Mode from a toolbar button.
    /// DataContext is detached strictly inside OnClosed (never while visible).
    /// </summary>
    public void CloseForTray()
    {
        _pendingCloseAction = PendingCloseAction.CloseToTray;
        try { if (IsVisible) Hide(); } catch { }
        try { Close(); } catch { }
    }

    /// <summary>
    /// Initiates a clean exit close requested by the App host.
    /// </summary>
    public void CloseForExit()
    {
        _pendingCloseAction = PendingCloseAction.ExitApplication;
        try { if (IsVisible) Hide(); } catch { }
        try { Close(); } catch { }
    }

    /// <summary>
    /// Closes and detaches all bindings immediately (used by tests and non-visible teardown).
    /// </summary>
    public void CloseAndDetachForTray()
    {
        _pendingCloseAction = PendingCloseAction.CloseToTray;
        if (IsVisible)
        {
            try { Hide(); } catch { }
        }

        if (IsLoaded || IsVisible)
        {
            try { Close(); } catch { }
        }

        DetachBindingsAndReferences();
    }

    private void DetachBindingsAndReferences()
    {
        if (_isDetached) return;
        _isDetached = true;

        Loaded -= OnMainWindowLoaded;
        Closing -= OnMainWindowClosing;
        Closed -= OnMainWindowClosed;

        ResetCanvasInteractionState();

        var vm = _viewModel;
        if (vm != null)
        {
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            if (!_isAppManaged)
            {
                vm.OnMinimizeToTrayRequested = null;
            }
        }

        BeforeCloseToTray = null;
        ClosedToTray = null;
        CloseToTrayRequested = null;
        ExplicitCloseRequested = null;
        DataContext = null;

        if (_isAppManaged)
        {
            _viewModel = null;
        }
    }

    private void OnMainWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;

        if (CanvasViewport.ActualWidth > 0 && CanvasViewport.ActualHeight > 0)
        {
            _viewModel.ViewportWidth = CanvasViewport.ActualWidth;
            _viewModel.ViewportHeight = CanvasViewport.ActualHeight;
        }

        if (!_isAppManaged)
        {
            if (_viewModel.AutoStartEngineOnLaunch && !_viewModel.IsRunning)
            {
                _viewModel.StartEngine();
            }

            if (_viewModel.StartMinimized)
            {
                MoveToBackgroundTray();
            }
        }
    }

    private void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_viewModel == null || _pendingCloseAction != PendingCloseAction.None)
            return;

        if (_isAppManaged)
        {
            if (_viewModel.MinimizeToTrayOnClose)
            {
                if (_viewModel.OptimizeMemoryInTrayMode)
                {
                    // Let Win32/WPF close the window natively (do NOT cancel or call Close() re-entrantly!)
                    // Geometry is captured now; DataContext is cleared only inside OnMainWindowClosed after HWND closes.
                    _pendingCloseAction = PendingCloseAction.CloseToTray;
                    BeforeCloseToTray?.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    // Hide-only mode: cancel close and defer Hide() cleanly outside OnClosing.
                    e.Cancel = true;
                    Dispatcher.BeginInvoke(() => CloseToTrayRequested?.Invoke(this, EventArgs.Empty));
                }
            }
            else
            {
                _pendingCloseAction = PendingCloseAction.ExitApplication;
            }
            return;
        }

        if (!_isExplicitExitRequested && _viewModel.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(MoveToBackgroundTray);
        }
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        var closeAction = _pendingCloseAction;
        var closedToTrayHandler = ClosedToTray;
        var explicitCloseHandler = ExplicitCloseRequested;
        var vmToDispose = _ownsViewModel ? _viewModel : null;

        DetachBindingsAndReferences();
        _standaloneTrayIconService?.Dispose();
        vmToDispose?.Dispose();

        if (_isAppManaged)
        {
            if (closeAction == PendingCloseAction.CloseToTray)
            {
                closedToTrayHandler?.Invoke(this, EventArgs.Empty);
            }
            else if (closeAction == PendingCloseAction.ExitApplication)
            {
                explicitCloseHandler?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void MoveToBackgroundTray()
    {
        if (_viewModel == null) return;

        if (_isAppManaged)
        {
            CloseToTrayRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        UpdateTrayTooltip();
        _standaloneTrayIconService?.Show();
        Hide();
        _viewModel.EnterBackgroundMode();
    }

    public void RestoreFromBackgroundTray()
    {
        if (_viewModel == null) return;

        _viewModel.ExitBackgroundMode();
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Focus();
        _standaloneTrayIconService?.Hide();
    }

    private void UpdateTrayTooltip()
    {
        if (_viewModel == null) return;
        _standaloneTrayIconService?.UpdateTooltip(_viewModel.BuildTrayTooltipText());
    }

    private void OnCanvasViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_viewModel != null && e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            _viewModel.ViewportWidth = e.NewSize.Width;
            _viewModel.ViewportHeight = e.NewSize.Height;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel == null) return;

        if (e.PropertyName is nameof(MainViewModel.CanvasScale) or nameof(MainViewModel.CanvasTranslateX) or nameof(MainViewModel.CanvasTranslateY))
        {
            SyncTransformsFromViewModel();
        }
        else if (e.PropertyName == nameof(MainViewModel.PendingConnectionSource))
        {
            SyncPendingCableVisualState();
        }
        else if (!_isAppManaged && _viewModel.IsInBackgroundTrayMode &&
                 e.PropertyName is nameof(MainViewModel.Underruns) or nameof(MainViewModel.Overruns) or nameof(MainViewModel.IsRunning))
        {
            UpdateTrayTooltip();
        }
    }

    private void SyncTransformsFromViewModel()
    {
        if (_viewModel == null) return;
        CanvasScaleTransform?.SetCurrentValue(ScaleTransform.ScaleXProperty, _viewModel.CanvasScale);
        CanvasScaleTransform?.SetCurrentValue(ScaleTransform.ScaleYProperty, _viewModel.CanvasScale);
        CanvasTranslateTransform?.SetCurrentValue(TranslateTransform.XProperty, _viewModel.CanvasTranslateX);
        CanvasTranslateTransform?.SetCurrentValue(TranslateTransform.YProperty, _viewModel.CanvasTranslateY);
    }

    public void ApplyZoomAtViewportPoint(double targetScale, Point viewportPoint)
    {
        if (_viewModel == null) return;
        _viewModel.ZoomAtPoint(targetScale, viewportPoint.X, viewportPoint.Y);
        SyncTransformsFromViewModel();
    }

    private void OnSelectNodeGraphView(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        if (_viewModel.HasUnappliedDslEdits)
        {
            _viewModel.ApplyDslText();
        }
        _viewModel.CurrentViewMode = AppViewMode.NodeGraph;
    }

    private void OnSelectStringTableView(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        _viewModel.CurrentViewMode = AppViewMode.StringTable;
    }

    private void OnToggleConnectionMuteClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null && sender is MenuItem mi && mi.DataContext is ConnectionViewModel conn)
        {
            conn.IsMuted = !conn.IsMuted;
            _viewModel.StatusMessage = conn.IsMuted ? "Маршрут заглушен (Mute)." : "Маршрут включен.";
        }
    }

    private void OnResetConnectionVolumeClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null && sender is MenuItem mi && mi.DataContext is ConnectionViewModel conn)
        {
            conn.Volume = 1.0f;
            _viewModel.StatusMessage = "Громкость маршрута сброшена на 100%.";
        }
    }

    private void OnDeleteConnectionMenuClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null && sender is MenuItem mi && mi.DataContext is ConnectionViewModel conn)
        {
            _viewModel.RemoveConnection(conn);
        }
    }

    private void OnDeleteNodeClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null && sender is FrameworkElement fe && fe.DataContext is NodeViewModel node)
        {
            _viewModel.RemoveNode(node);
        }
    }
}