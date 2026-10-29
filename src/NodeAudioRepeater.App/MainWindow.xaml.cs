using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NodeAudioRepeater.App.ViewModels;

namespace NodeAudioRepeater.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    private NodeViewModel? _draggedNode;
    private Point _dragStartMousePos;
    private Point _nodeStartPos;

    private NodePinViewModel? _draggedPin;

    private bool _isPanning;
    private Point _panStartMousePos;
    private Point _panStartTranslate;

    private bool _isMinimapDragging;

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
        _viewModel.CurrentViewMode = AppViewMode.NodeGraph;
    }

    private void OnSelectStringTableView(object sender, RoutedEventArgs e)
    {
        _viewModel.CurrentViewMode = AppViewMode.StringTable;
    }

    private static bool IsInteractiveChildControl(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is Slider or ComboBox or ComboBoxItem or TextBoxBase or ButtonBase or Thumb or CheckBox)
                return true;
            if (source is Visual || source is System.Windows.Media.Media3D.Visual3D)
                source = VisualTreeHelper.GetParent(source);
            else
                source = LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void OnNodeMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is NodeViewModel node)
        {
            foreach (var n in _viewModel.Nodes) n.IsSelected = false;
            node.IsSelected = true;

            if (e.LeftButton != MouseButtonState.Pressed || IsInteractiveChildControl(e.OriginalSource as DependencyObject))
            {
                return;
            }

            _draggedNode = node;
            _dragStartMousePos = e.GetPosition(GraphCanvas);
            _nodeStartPos = new Point(node.X, node.Y);
            _viewModel.BeginInteractiveDrag();

            fe.CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnNodeMouseMove(object sender, MouseEventArgs e)
    {
        if (_draggedNode != null && e.LeftButton == MouseButtonState.Pressed)
        {
            var currentMousePos = e.GetPosition(GraphCanvas);
            double dx = currentMousePos.X - _dragStartMousePos.X;
            double dy = currentMousePos.Y - _dragStartMousePos.Y;

            _draggedNode.X = Math.Max(0, _nodeStartPos.X + dx);
            _draggedNode.Y = Math.Max(0, _nodeStartPos.Y + dy);

            foreach (var conn in _viewModel.Connections)
            {
                if (conn.SourcePin.OwnerNode == _draggedNode || conn.TargetPin.OwnerNode == _draggedNode)
                {
                    conn.UpdatePositions();
                }
            }

            e.Handled = true;
        }
    }

    private void OnNodeMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggedNode != null && sender is FrameworkElement fe)
        {
            fe.ReleaseMouseCapture();
            _draggedNode = null;
            _viewModel.EndInteractiveDrag();
            e.Handled = true;
        }
    }

    private void OnPinMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is NodePinViewModel pin)
        {
            if (_draggedPin == null)
            {
                _draggedPin = pin;
                _viewModel.PendingConnectionSource = pin;
                UpdatePendingCableGeometry(new Point(pin.X, pin.Y), e.GetPosition(GraphCanvas));
                PendingCablePath.Visibility = Visibility.Visible;
                _viewModel.StatusMessage = $"Выбран пин '{pin.OwnerNode.Name} : {pin.Name}'. Нажмите на ответный пин для соединения.";
            }
            else
            {
                if (_draggedPin != pin)
                {
                    bool connected = _viewModel.ConnectPins(_draggedPin, pin);
                    if (connected)
                    {
                        _viewModel.StatusMessage = $"Соединение установлено: {_draggedPin.OwnerNode.Name} -> {pin.OwnerNode.Name}";
                    }
                    else
                    {
                        _viewModel.StatusMessage = "Не удалось соединить выбранные пины (проверьте направление Вход -> Выход или отсутствие циклов).";
                    }
                }
                _draggedPin = null;
                _viewModel.PendingConnectionSource = null;
                PendingCablePath.Visibility = Visibility.Collapsed;
            }
            e.Handled = true;
        }
    }

    private void UpdatePendingCableGeometry(Point startPoint, Point endPoint)
    {
        double dx = Math.Abs(endPoint.X - startPoint.X);
        double offset = Math.Max(40.0, dx * 0.5);
        double dir = endPoint.X >= startPoint.X ? 1.0 : -1.0;

        var figure = new PathFigure
        {
            StartPoint = startPoint,
            IsClosed = false
        };
        figure.Segments.Add(new BezierSegment(
            new Point(startPoint.X + offset * dir, startPoint.Y),
            new Point(endPoint.X - offset * dir, endPoint.Y),
            endPoint,
            true));

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        PendingCablePath.Data = geometry;
    }

    private void OnMinimapMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            _isMinimapDragging = true;
            Point pos = e.GetPosition(MinimapCanvas);
            _viewModel.CenterViewportOnMinimapPoint(pos.X, pos.Y);
            SyncTransformsFromViewModel();
            MinimapCanvas.CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnMinimapMouseMove(object sender, MouseEventArgs e)
    {
        if (_isMinimapDragging && e.LeftButton == MouseButtonState.Pressed)
        {
            Point pos = e.GetPosition(MinimapCanvas);
            _viewModel.CenterViewportOnMinimapPoint(pos.X, pos.Y);
            SyncTransformsFromViewModel();
            e.Handled = true;
        }
    }

    private void OnMinimapMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isMinimapDragging)
        {
            _isMinimapDragging = false;
            MinimapCanvas.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private void OnCanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        Point cursorViewportPos = e.GetPosition(CanvasViewport);
        double deltaStep = e.Delta > 0 ? MainViewModel.ZoomStep : -MainViewModel.ZoomStep;
        double targetScale = Math.Round((_viewModel.CanvasScale + deltaStep) * 100.0) / 100.0;
        ApplyZoomAtViewportPoint(targetScale, cursorViewportPos);
        e.Handled = true;
    }

    private void OnViewportMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveChildControl(e.OriginalSource as DependencyObject))
            return;

        if (e.MiddleButton == MouseButtonState.Pressed ||
            (e.LeftButton == MouseButtonState.Pressed && (Keyboard.IsKeyDown(Key.Space) || ReferenceEquals(e.OriginalSource, GraphCanvas) || ReferenceEquals(e.OriginalSource, CanvasViewport))))
        {
            _isPanning = true;
            _panStartMousePos = e.GetPosition(CanvasViewport);
            _panStartTranslate = new Point(_viewModel.CanvasTranslateX, _viewModel.CanvasTranslateY);
            CanvasViewport.CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnViewportMouseMove(object sender, MouseEventArgs e)
    {
        if (_isPanning)
        {
            if (e.MiddleButton != MouseButtonState.Pressed && e.LeftButton != MouseButtonState.Pressed)
            {
                _isPanning = false;
                CanvasViewport.ReleaseMouseCapture();
                return;
            }

            Point currentViewportPos = e.GetPosition(CanvasViewport);
            _viewModel.CanvasTranslateX = _panStartTranslate.X + (currentViewportPos.X - _panStartMousePos.X);
            _viewModel.CanvasTranslateY = _panStartTranslate.Y + (currentViewportPos.Y - _panStartMousePos.Y);
            SyncTransformsFromViewModel();
            e.Handled = true;
        }
    }

    private void OnViewportMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanning)
        {
            _isPanning = false;
            CanvasViewport.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_draggedPin != null && e.LeftButton == MouseButtonState.Pressed)
        {
            _draggedPin = null;
            _viewModel.PendingConnectionSource = null;
            PendingCablePath.Visibility = Visibility.Collapsed;
            _viewModel.StatusMessage = "Соединение отменено.";
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            foreach (var n in _viewModel.Nodes) n.IsSelected = false;
            foreach (var c in _viewModel.Connections) c.IsSelected = false;
        }
    }

    private void OnCanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (_draggedPin != null)
        {
            Point currentCanvasPos = e.GetPosition(GraphCanvas);
            UpdatePendingCableGeometry(new Point(_draggedPin.X, _draggedPin.Y), currentCanvasPos);
        }
    }

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggedNode != null)
        {
            _draggedNode = null;
            _viewModel.EndInteractiveDrag();
        }
    }

    private void OnConnectionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ConnectionViewModel conn)
        {
            foreach (var c in _viewModel.Connections) c.IsSelected = false;
            conn.IsSelected = true;
        }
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
            _viewModel.Connections.Remove(conn);
            conn.SourcePin.IsConnected = false;
            conn.TargetPin.IsConnected = false;
            _viewModel.SyncGraphToDslAndTable();
            _viewModel.StatusMessage = "Соединение удалено.";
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