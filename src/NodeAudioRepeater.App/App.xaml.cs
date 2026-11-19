using System;
using System.Windows;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;

namespace NodeAudioRepeater.App;

/// <summary>
/// Application lifecycle host supporting true Headless Tray Mode:
/// owns MainViewModel and TrayIconService independently so MainWindow (HWND + WPF VisualTree + Direct3D surfaces)
/// can be completely unloaded in tray (~15-25 MB RAM) and recreated seamlessly on restore without interrupting audio.
/// </summary>
public partial class App : Application
{
    private MainViewModel? _viewModel;
    private TrayIconService? _trayIconService;
    private MainWindow? _activeWindow;
    private bool _isShuttingDown;

    private double _savedWidth = 1360;
    private double _savedHeight = 860;
    private double _savedLeft = double.NaN;
    private double _savedTop = double.NaN;
    private WindowState _savedWindowState = WindowState.Normal;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _viewModel = new MainViewModel();
        _viewModel.OnMinimizeToTrayRequested = MoveToBackgroundTray;

        _trayIconService = new TrayIconService
        {
            IsEngineRunningProvider = () => _viewModel.IsRunning,
            XrunStatsProvider = () => (_viewModel.Underruns, _viewModel.Overruns)
        };

        _viewModel.OnTrayTooltipUpdated = tip => _trayIconService?.UpdateTooltip(tip);

        _trayIconService.RestoreRequested += (_, _) => Dispatcher.BeginInvoke(RestoreFromBackgroundTray);
        _trayIconService.ToggleEngineRequested += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _viewModel?.TogglePlayback();
            _viewModel?.PublishTrayTooltip();
        });
        _trayIconService.ResetXrunRequested += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _viewModel?.ResetXrunCountersCommand.Execute(null);
            _viewModel?.PublishTrayTooltip();
        });
        _trayIconService.ExitRequested += (_, _) => Dispatcher.BeginInvoke(ExitApplication);

        if (_viewModel.AutoStartEngineOnLaunch && !_viewModel.IsRunning)
        {
            _viewModel.StartEngine();
        }

        if (_viewModel.StartMinimized)
        {
            // Boot straight into Headless Tray Mode without ever instantiating MainWindow / Direct3D surfaces.
            _trayIconService.Show(_viewModel.BuildTrayTooltipText());
            _viewModel.EnterBackgroundMode();
        }
        else
        {
            ShowOrRestoreMainWindow();
        }
    }

    private void ShowOrRestoreMainWindow()
    {
        if (_isShuttingDown || _viewModel == null) return;

        _viewModel.ExitBackgroundMode();

        if (_activeWindow == null)
        {
            var win = new MainWindow(_viewModel, isAppManaged: true)
            {
                Width = _savedWidth,
                Height = _savedHeight
            };

            if (!double.IsNaN(_savedLeft) && !double.IsNaN(_savedTop))
            {
                win.WindowStartupLocation = WindowStartupLocation.Manual;
                win.Left = _savedLeft;
                win.Top = _savedTop;
            }

            win.CloseToTrayRequested += (_, _) => MoveToBackgroundTray();
            win.ExplicitCloseRequested += (_, _) => ExitApplication();
            _activeWindow = win;
        }

        MainWindow = _activeWindow;
        _activeWindow.Show();
        _activeWindow.WindowState = _savedWindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        _activeWindow.Activate();
        _activeWindow.Focus();
        _trayIconService?.Hide();
    }

    private void MoveToBackgroundTray()
    {
        if (_isShuttingDown || _viewModel == null) return;

        _trayIconService?.Show(_viewModel.BuildTrayTooltipText());

        if (_activeWindow != null)
        {
            CaptureWindowGeometry(_activeWindow);

            if (_viewModel.OptimizeMemoryInTrayMode)
            {
                var windowToDestroy = _activeWindow;
                _activeWindow = null;
                MainWindow = null;
                windowToDestroy.CloseAndDetachForTray();
            }
            else
            {
                _activeWindow.Hide();
            }
        }

        _viewModel.EnterBackgroundMode();
    }

    private void RestoreFromBackgroundTray()
    {
        ShowOrRestoreMainWindow();
    }

    private void CaptureWindowGeometry(Window win)
    {
        try
        {
            _savedWindowState = win.WindowState;
            var bounds = win.WindowState == WindowState.Normal
                ? new Rect(win.Left, win.Top, win.Width, win.Height)
                : win.RestoreBounds;

            if (bounds.Width >= win.MinWidth && bounds.Height >= win.MinHeight)
            {
                _savedWidth = bounds.Width;
                _savedHeight = bounds.Height;
                _savedLeft = bounds.Left;
                _savedTop = bounds.Top;
            }
        }
        catch
        {
        }
    }

    private void ExitApplication()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        try
        {
            if (_activeWindow != null)
            {
                var win = _activeWindow;
                _activeWindow = null;
                win.CloseAndDetachForTray();
            }
        }
        catch
        {
        }

        CleanupHostResources();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isShuttingDown = true;
        CleanupHostResources();
        base.OnExit(e);
    }

    private void CleanupHostResources()
    {
        MemoryOptimizer.CancelPendingOptimization();

        if (_viewModel != null)
        {
            _viewModel.OnMinimizeToTrayRequested = null;
            _viewModel.OnTrayTooltipUpdated = null;
            try { _viewModel.Dispose(); } catch { }
            _viewModel = null;
        }

        if (_trayIconService != null)
        {
            try { _trayIconService.Dispose(); } catch { }
            _trayIconService = null;
        }
    }
}