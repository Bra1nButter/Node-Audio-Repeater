using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;

namespace NodeAudioRepeater.App;

/// <summary>
/// Main application window with System Tray & Background Hibernation Mode support.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly TrayIconService _trayIconService;
    private bool _isExplicitExitRequested;

    public MainViewModel ViewModel => _viewModel;

    public MainWindow() : this(null)
    {
    }

    public MainWindow(MainViewModel? viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? new MainViewModel();
        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.OnMinimizeToTrayRequested = MoveToBackgroundTray;
        SyncTransformsFromViewModel();

        _trayIconService = new TrayIconService
        {
            IsEngineRunningProvider = () => _viewModel.IsRunning,
            XrunStatsProvider = () => (_viewModel.Underruns, _viewModel.Overruns)
        };
        _trayIconService.RestoreRequested += (_, _) => Dispatcher.Invoke(RestoreFromBackgroundTray);
        _trayIconService.ToggleEngineRequested += (_, _) => Dispatcher.Invoke(() =>
        {
            _viewModel.TogglePlayback();
            UpdateTrayTooltip();
        });
        _trayIconService.ResetXrunRequested += (_, _) => Dispatcher.Invoke(() =>
        {
            _viewModel.ResetXrunCountersCommand.Execute(null);
            UpdateTrayTooltip();
        });
        _trayIconService.ExitRequested += (_, _) => Dispatcher.Invoke(() =>
        {
            _isExplicitExitRequested = true;
            Close();
        });

        Loaded += OnMainWindowLoaded;
        Closing += OnMainWindowClosing;
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.OnMinimizeToTrayRequested = null;
            _trayIconService.Dispose();
            if (viewModel == null)
            {
                _viewModel.Dispose();
            }
        };
    }

    private void OnMainWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (CanvasViewport.ActualWidth > 0 && CanvasViewport.ActualHeight > 0)
        {
            _viewModel.ViewportWidth = CanvasViewport.ActualWidth;
            _viewModel.ViewportHeight = CanvasViewport.ActualHeight;
        }

        if (_viewModel.AutoStartEngineOnLaunch && !_viewModel.IsRunning)
        {
            _viewModel.StartEngine();
        }

        if (_viewModel.StartMinimized)
        {
            MoveToBackgroundTray();
        }
    }

    private void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        // Only intercept close (X) when MinimizeToTrayOnClose is enabled and user did not click 'Exit' from Tray
        if (!_isExplicitExitRequested && _viewModel.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            MoveToBackgroundTray();
        }
    }

    public void MoveToBackgroundTray()
    {
        UpdateTrayTooltip();
        _trayIconService.Show();
        Hide();
        _viewModel.EnterBackgroundMode();
    }

    public void RestoreFromBackgroundTray()
    {
        _viewModel.ExitBackgroundMode();
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Focus();
        _trayIconService.Hide();
    }

    private void UpdateTrayTooltip()
    {
        string state = _viewModel.IsRunning ? "Активен" : "Остановлен";
        _trayIconService.UpdateTooltip($"Node Audio Repeater ({state}) | XRun: {_viewModel.Underruns} / {_viewModel.Overruns}");
    }

    private void OnCanvasViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            _viewModel.ViewportWidth = e.NewSize.Width;
            _viewModel.ViewportHeight = e.NewSize.Height;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.CanvasScale) or nameof(MainViewModel.CanvasTranslateX) or nameof(MainViewModel.CanvasTranslateY))
        {
            SyncTransformsFromViewModel();
        }
        else if (e.PropertyName == nameof(MainViewModel.PendingConnectionSource))
        {
            SyncPendingCableVisualState();
        }
        else if (_viewModel.IsInBackgroundTrayMode &&
                 e.PropertyName is nameof(MainViewModel.Underruns) or nameof(MainViewModel.Overruns) or nameof(MainViewModel.IsRunning))
        {
            UpdateTrayTooltip();
        }
    }

    private void SyncTransformsFromViewModel()
    {
        CanvasScaleTransform?.SetCurrentValue(ScaleTransform.ScaleXProperty, _viewModel.CanvasScale);
        CanvasScaleTransform?.SetCurrentValue(ScaleTransform.ScaleYProperty, _viewModel.CanvasScale);
        CanvasTranslateTransform?.SetCurrentValue(TranslateTransform.XProperty, _viewModel.CanvasTranslateX);
        CanvasTranslateTransform?.SetCurrentValue(TranslateTransform.YProperty, _viewModel.CanvasTranslateY);
    }

    public void ApplyZoomAtViewportPoint(double targetScale, Point viewportPoint)
    {
        _viewModel.ZoomAtPoint(targetScale, viewportPoint.X, viewportPoint.Y);
        SyncTransformsFromViewModel();
    }

    private void OnSelectNodeGraphView(object sender, RoutedEventArgs e)
    {
        if (_viewModel.HasUnappliedDslEdits)
        {
            _viewModel.ApplyDslText();
        }
        _viewModel.CurrentViewMode = AppViewMode.NodeGraph;
    }

    private void OnSelectStringTableView(object sender, RoutedEventArgs e)
    {
        _viewModel.CurrentViewMode = AppViewMode.StringTable;
    }

    private void OnToggleConnectionMuteClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.DataContext is ConnectionViewModel conn)
        {
            conn.IsMuted = !conn.IsMuted;
            _viewModel.StatusMessage = conn.IsMuted ? "Маршрут заглушен (Mute)." : "Маршрут включен.";
        }
    }

    private void OnResetConnectionVolumeClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.DataContext is ConnectionViewModel conn)
        {
            conn.Volume = 1.0f;
            _viewModel.StatusMessage = "Громкость маршрута сброшена на 100%.";
        }
    }

    private void OnDeleteConnectionMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.DataContext is ConnectionViewModel conn)
        {
            _viewModel.RemoveConnection(conn);
        }
    }

    private void OnDeleteNodeClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is NodeViewModel node)
        {
            _viewModel.RemoveNode(node);
        }
    }
}