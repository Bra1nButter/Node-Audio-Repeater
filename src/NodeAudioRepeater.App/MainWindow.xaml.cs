using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NodeAudioRepeater.App.ViewModels;

namespace NodeAudioRepeater.App;

/// <summary>
/// Main application window.
/// Split across:
/// - MainWindow.xaml.cs (Lifecycle, ViewModel synchronization, view mode switching & menu actions)
/// - MainWindow.CanvasInteraction.cs (Node drag, pin cable drag, pan/zoom & minimap navigation)
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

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
        SyncTransformsFromViewModel();

        Loaded += OnMainWindowLoaded;
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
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

        if (_viewModel.StartMinimized)
        {
            WindowState = WindowState.Minimized;
        }

        if (_viewModel.AutoStartEngineOnLaunch && !_viewModel.IsRunning)
        {
            _viewModel.StartEngine();
        }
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