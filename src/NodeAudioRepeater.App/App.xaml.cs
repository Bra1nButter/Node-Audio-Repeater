using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.App.ViewModels;

namespace NodeAudioRepeater.App;

/// <summary>
/// Application lifecycle host supporting true Headless Tray Mode:
/// - Native MainWindow destruction on close-to-tray (no re-entrant Close(), zero visual remnants);
/// - Low-priority UI thread reconstruction + deferred 30 Hz meter start on restore so WASAPI audio never crackles.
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
            _trayIconService.Show(_viewModel.BuildTrayTooltipText());
            _viewModel.EnterBackgroundMode();
        }
        else
        {
            ShowOrRestoreMainWindow(isRestoringFromTray: false);
        }
    }

    private void ShowOrRestoreMainWindow(bool isRestoringFromTray)
    {
        if (_isShuttingDown || _viewModel == null) return;

        bool audioRunning = _viewModel.IsRunning;
        _viewModel.ExitBackgroundMode(deferMeterStart: isRestoringFromTray && audioRunning);

        Thread uiThread = Thread.CurrentThread;
        ThreadPriority prevPriority = uiThread.Priority;
        bool loweredPriority = isRestoringFromTray && audioRunning && _activeWindow == null;

        try
        {
            if (loweredPriority)
            {
                // Keep UI thread strictly below MMCSS Critical / Highest WASAPI threads during WPF XAML + D3D rebuild
                uiThread.Priority = ThreadPriority.BelowNormal;
            }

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

                win.BeforeCloseToTray += OnWindowBeforeCloseToTray;
                win.ClosedToTray += OnWindowClosedToTray;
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
        finally
        {
            if (loweredPriority)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    try { uiThread.Priority = prevPriority; } catch { }
                    _viewModel?.ResumeForegroundMeterTimer();
                }));
            }
            else if (isRestoringFromTray && audioRunning)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    _viewModel?.ResumeForegroundMeterTimer();
                }));
            }
        }
    }

    private void OnWindowBeforeCloseToTray(object? sender, EventArgs e)
    {
        if (sender is Window win)
        {
            CaptureWindowGeometry(win);
        }
        if (_viewModel != null)
        {
            _trayIconService?.Show(_viewModel.BuildTrayTooltipText());
        }
    }

    private void OnWindowClosedToTray(object? sender, EventArgs e)
    {
        if (_isShuttingDown || _viewModel == null) return;

        if (ReferenceEquals(_activeWindow, sender))
        {
            _activeWindow = null;
            MainWindow = null;
        }

        _trayIconService?.Show(_viewModel.BuildTrayTooltipText());
        _viewModel.EnterBackgroundMode();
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
                // CloseForTray hides first and closes cleanly; OnWindowClosedToTray finishes EnterBackgroundMode()
                var windowToDestroy = _activeWindow;
                windowToDestroy.CloseForTray();
                return;
            }

            _activeWindow.Hide();
        }

        _viewModel.EnterBackgroundMode();
    }

    private void RestoreFromBackgroundTray()
    {
        ShowOrRestoreMainWindow(isRestoringFromTray: true);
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
                MainWindow = null;
                win.CloseForExit();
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