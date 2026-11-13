using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NodeAudioRepeater.App.ViewModels;

namespace NodeAudioRepeater.App;

public partial class MainWindow
{
    private NodeViewModel? _draggedNode;
    private Point _dragStartMousePos;
    private Point _nodeStartPos;

    private NodePinViewModel? _draggedPin;

    private bool _isPanning;
    private Point _panStartMousePos;
    private Point _panStartTranslate;

    private bool _isMinimapDragging;

    private void OnNodeCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement cardRoot)
        {
            UpdateAllPinOffsetsForCard(cardRoot);
        }
    }

    private void OnNodeCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement cardRoot)
        {
            UpdateAllPinOffsetsForCard(cardRoot);
        }
    }

    private void OnPinSocketLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Ellipse pinEllipse && pinEllipse.DataContext is NodePinViewModel)
        {
            var cardRoot = FindAncestorByName(pinEllipse, "NodeCardRoot");
            if (cardRoot != null)
            {
                UpdateAllPinOffsetsForCard(cardRoot);
            }
        }
    }

    private static FrameworkElement? FindAncestorByName(DependencyObject? current, string name)
    {
        while (current != null)
        {
            if (current is FrameworkElement fe && string.Equals(fe.Name, name, StringComparison.Ordinal))
            {
                return fe;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static void UpdateAllPinOffsetsForCard(DependencyObject parent)
    {
        var cardRoot = parent as FrameworkElement ?? FindAncestorByName(parent, "NodeCardRoot");
        if (cardRoot == null) return;

        MeasurePinEllipsesRecursive(cardRoot, cardRoot);
    }

    private static void MeasurePinEllipsesRecursive(DependencyObject current, FrameworkElement cardRoot)
    {
        int count = VisualTreeHelper.GetChildrenCount(current);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(current, i);
            if (child is Ellipse ellipse && ellipse.DataContext is NodePinViewModel pin)
            {
                MeasureSinglePinOffset(ellipse, cardRoot, pin);
            }
            else
            {
                MeasurePinEllipsesRecursive(child, cardRoot);
            }
        }
    }

    private static void MeasureSinglePinOffset(Ellipse ellipse, FrameworkElement cardRoot, NodePinViewModel pin)
    {
        if (!ellipse.IsLoaded || ellipse.ActualWidth <= 0 || ellipse.ActualHeight <= 0)
            return;

        try
        {
            Point center = ellipse.TranslatePoint(new Point(ellipse.ActualWidth * 0.5, ellipse.ActualHeight * 0.5), cardRoot);
            pin.SetVisualRelativeOffset(center.X, center.Y);
        }
        catch
        {
        }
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
            var cardRoot = FindAncestorByName(fe, "NodeCardRoot");
            if (cardRoot != null)
            {
                UpdateAllPinOffsetsForCard(cardRoot);
            }

            if (_draggedPin == null)
            {
                if (pin.IsConnected)
                {
                    // Clicking an already-connected pin detaches the cable from this node
                    // and makes it hang from the opposite node's pin so the user can re-route it.
                    var anchorPin = _viewModel.DetachPinConnection(pin);
                    if (anchorPin != null)
                    {
                        _draggedPin = anchorPin;
                        UpdatePendingCableGeometry(new Point(anchorPin.X, anchorPin.Y), e.GetPosition(GraphCanvas));
                        PendingCablePath.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    _draggedPin = pin;
                    _viewModel.PendingConnectionSource = pin;
                    UpdatePendingCableGeometry(new Point(pin.X, pin.Y), e.GetPosition(GraphCanvas));
                    PendingCablePath.Visibility = Visibility.Visible;
                    _viewModel.StatusMessage = $"Выбран пин '{pin.OwnerNode.Name} : {pin.Name}'. Нажмите на ответный пин или создайте узел через ПКМ.";
                }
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

    private void SyncPendingCableVisualState()
    {
        if (_viewModel.PendingConnectionSource == null)
        {
            _draggedPin = null;
            if (PendingCablePath != null)
            {
                PendingCablePath.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            _draggedPin = _viewModel.PendingConnectionSource;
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
        geometry.Freeze();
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

    private void OnCanvasMouseUp(object sender, MouseEventArgs e)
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
}