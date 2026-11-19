using System;
using System.Collections.Generic;
using System.Linq;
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
    private NodeViewModel? _pendingExclusiveSelectNode;
    private readonly Dictionary<NodeViewModel, Point> _draggedNodeStartPositions = [];
    private Point _dragStartMousePos;
    private bool _hasMovedDraggedNodes;

    private NodePinViewModel? _draggedPin;

    private bool _isPanning;
    private Point _panStartMousePos;
    private Point _panStartTranslate;

    private bool _isBoxSelecting;
    private Point _boxSelectStartPos;
    private bool _boxSelectIsCtrl;
    private readonly HashSet<NodeViewModel> _boxSelectInitialSelection = [];

    private bool _isMinimapDragging;
    private Point? _graphContextMenuCanvasPos;
    private Point? _wireContextMenuCanvasPos;

    private void ResetCanvasInteractionState()
    {
        _draggedNode = null;
        _pendingExclusiveSelectNode = null;
        _draggedNodeStartPositions.Clear();
        _hasMovedDraggedNodes = false;
        _draggedPin = null;
        _isPanning = false;
        _isBoxSelecting = false;
        _boxSelectInitialSelection.Clear();
        _isMinimapDragging = false;
        _graphContextMenuCanvasPos = null;
        _wireContextMenuCanvasPos = null;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBoxBase)
            return;

        bool isCtrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool isShift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (isCtrl && !isShift && e.Key == Key.Z)
        {
            if (_viewModel.UndoCommand.CanExecute(null))
            {
                _viewModel.UndoCommand.Execute(null);
                SyncPendingCableVisualState();
                e.Handled = true;
            }
            return;
        }

        if ((isCtrl && e.Key == Key.Y) || (isCtrl && isShift && e.Key == Key.Z))
        {
            if (_viewModel.RedoCommand.CanExecute(null))
            {
                _viewModel.RedoCommand.Execute(null);
                SyncPendingCableVisualState();
                e.Handled = true;
            }
            return;
        }

        if (isCtrl && e.Key == Key.A && _viewModel.IsNodeGraphView)
        {
            foreach (var n in _viewModel.Nodes) n.IsSelected = true;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete && _viewModel.IsNodeGraphView)
        {
            if (_viewModel.Nodes.Any(n => n.IsSelected) || _viewModel.Connections.Any(c => c.IsSelected))
            {
                _viewModel.DeleteSelectedCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_draggedPin != null)
            {
                _draggedPin = null;
                _viewModel.PendingConnectionSource = null;
                PendingCablePath.Visibility = Visibility.Collapsed;
                _viewModel.StatusMessage = "Соединение отменено.";
            }
            else
            {
                foreach (var n in _viewModel.Nodes) n.IsSelected = false;
                foreach (var c in _viewModel.Connections) c.IsSelected = false;
            }
            e.Handled = true;
        }
    }

    private void OnGraphCanvasContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        Point pos = Mouse.GetPosition(GraphCanvas);
        double clampedX = Math.Clamp(pos.X, 0, Math.Max(0, _viewModel.CanvasWidth - NodeViewModel.NodeCardWidth));
        double clampedY = Math.Clamp(pos.Y, 0, Math.Max(0, _viewModel.CanvasHeight - 240.0));
        _graphContextMenuCanvasPos = new Point(clampedX, clampedY);
    }

    private void OnContextMenuAddInputClick(object sender, RoutedEventArgs e)
    {
        var pos = _graphContextMenuCanvasPos;
        _graphContextMenuCanvasPos = null;
        _viewModel.AddInputNode(pos?.X, pos?.Y);
        SyncPendingCableVisualState();
    }

    private void OnContextMenuAddRepeaterClick(object sender, RoutedEventArgs e)
    {
        var pos = _graphContextMenuCanvasPos;
        _graphContextMenuCanvasPos = null;
        _viewModel.AddRepeaterNode(pos?.X, pos?.Y);
        SyncPendingCableVisualState();
    }

    private void OnContextMenuAddOutputClick(object sender, RoutedEventArgs e)
    {
        var pos = _graphContextMenuCanvasPos;
        _graphContextMenuCanvasPos = null;
        _viewModel.AddOutputNode(pos?.X, pos?.Y);
        SyncPendingCableVisualState();
    }

    private void OnWireContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        Point pos = Mouse.GetPosition(GraphCanvas);
        _wireContextMenuCanvasPos = new Point(Math.Max(0, pos.X), Math.Max(0, pos.Y));
    }

    private void OnInsertRepeaterOnConnectionClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.DataContext is ConnectionViewModel conn)
        {
            var pos = _wireContextMenuCanvasPos;
            _wireContextMenuCanvasPos = null;
            _viewModel.InsertRepeaterOnConnection(conn, pos?.X, pos?.Y);
        }
    }

    private void OnNodeCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement cardRoot)
        {
            if (cardRoot.DataContext is NodeViewModel nodeVm && cardRoot.ActualHeight > 0)
            {
                nodeVm.VisualHeight = cardRoot.ActualHeight;
            }
            UpdateAllPinOffsetsForCard(cardRoot);
        }
    }

    private void OnNodeCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement cardRoot)
        {
            if (cardRoot.DataContext is NodeViewModel nodeVm && e.NewSize.Height > 0)
            {
                nodeVm.VisualHeight = e.NewSize.Height;
            }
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
            bool isCtrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

            if (e.RightButton == MouseButtonState.Pressed)
            {
                if (!node.IsSelected && !isCtrl)
                {
                    foreach (var n in _viewModel.Nodes) n.IsSelected = ReferenceEquals(n, node);
                    foreach (var c in _viewModel.Connections) c.IsSelected = false;
                }
                return;
            }

            if (e.LeftButton != MouseButtonState.Pressed || IsInteractiveChildControl(e.OriginalSource as DependencyObject))
            {
                return;
            }

            foreach (var c in _viewModel.Connections) c.IsSelected = false;

            if (isCtrl)
            {
                node.IsSelected = !node.IsSelected;
                if (!node.IsSelected)
                {
                    e.Handled = true;
                    return;
                }
                _pendingExclusiveSelectNode = null;
            }
            else
            {
                if (!node.IsSelected)
                {
                    foreach (var n in _viewModel.Nodes) n.IsSelected = ReferenceEquals(n, node);
                    _pendingExclusiveSelectNode = null;
                }
                else
                {
                    _pendingExclusiveSelectNode = node;
                }
            }

            _draggedNode = node;
            _dragStartMousePos = e.GetPosition(GraphCanvas);
            _hasMovedDraggedNodes = false;
            _draggedNodeStartPositions.Clear();
            foreach (var selected in _viewModel.Nodes.Where(n => n.IsSelected))
            {
                _draggedNodeStartPositions[selected] = new Point(selected.X, selected.Y);
            }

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

            if (!_hasMovedDraggedNodes)
            {
                if (Math.Abs(dx) < 3.0 && Math.Abs(dy) < 3.0)
                {
                    return;
                }

                _hasMovedDraggedNodes = true;
                _pendingExclusiveSelectNode = null;
                _viewModel.BeginInteractiveDrag();
            }

            foreach (var (n, startPos) in _draggedNodeStartPositions)
            {
                n.X = Math.Max(0, startPos.X + dx);
                n.Y = Math.Max(0, startPos.Y + dy);
            }

            e.Handled = true;
        }
    }

    private void OnNodeMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggedNode != null && sender is FrameworkElement fe)
        {
            fe.ReleaseMouseCapture();

            if (!_hasMovedDraggedNodes && _pendingExclusiveSelectNode != null)
            {
                foreach (var n in _viewModel.Nodes)
                {
                    n.IsSelected = ReferenceEquals(n, _pendingExclusiveSelectNode);
                }
            }

            if (_hasMovedDraggedNodes)
            {
                _viewModel.EndInteractiveDrag();
            }

            _draggedNode = null;
            _pendingExclusiveSelectNode = null;
            _draggedNodeStartPositions.Clear();
            _hasMovedDraggedNodes = false;
            e.Handled = true;
        }
    }

    private void OnPinMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
            return;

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
        if (_viewModel == null || _viewModel.PendingConnectionSource == null)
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
            (e.LeftButton == MouseButtonState.Pressed && Keyboard.IsKeyDown(Key.Space)))
        {
            _isPanning = true;
            _panStartMousePos = e.GetPosition(CanvasViewport);
            _panStartTranslate = new Point(_viewModel.CanvasTranslateX, _viewModel.CanvasTranslateY);
            CanvasViewport.CaptureMouse();
            e.Handled = true;
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed &&
            (ReferenceEquals(e.OriginalSource, GraphCanvas) || ReferenceEquals(e.OriginalSource, CanvasViewport)))
        {
            if (_draggedPin != null)
            {
                _draggedPin = null;
                _viewModel.PendingConnectionSource = null;
                PendingCablePath.Visibility = Visibility.Collapsed;
                _viewModel.StatusMessage = "Соединение отменено.";
                e.Handled = true;
                return;
            }

            _isBoxSelecting = true;
            _boxSelectStartPos = e.GetPosition(GraphCanvas);
            _boxSelectIsCtrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            _boxSelectInitialSelection.Clear();

            if (_boxSelectIsCtrl)
            {
                foreach (var n in _viewModel.Nodes.Where(n => n.IsSelected))
                {
                    _boxSelectInitialSelection.Add(n);
                }
            }
            else
            {
                foreach (var n in _viewModel.Nodes) n.IsSelected = false;
                foreach (var c in _viewModel.Connections) c.IsSelected = false;
            }

            Canvas.SetLeft(SelectionBoxRectangle, _boxSelectStartPos.X);
            Canvas.SetTop(SelectionBoxRectangle, _boxSelectStartPos.Y);
            SelectionBoxRectangle.Width = 0;
            SelectionBoxRectangle.Height = 0;
            SelectionBoxRectangle.Visibility = Visibility.Visible;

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
            return;
        }

        if (_isBoxSelecting)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                FinishBoxSelection();
                return;
            }

            Point currentPos = e.GetPosition(GraphCanvas);
            double x = Math.Min(_boxSelectStartPos.X, currentPos.X);
            double y = Math.Min(_boxSelectStartPos.Y, currentPos.Y);
            double w = Math.Abs(currentPos.X - _boxSelectStartPos.X);
            double h = Math.Abs(currentPos.Y - _boxSelectStartPos.Y);

            Canvas.SetLeft(SelectionBoxRectangle, x);
            Canvas.SetTop(SelectionBoxRectangle, y);
            SelectionBoxRectangle.Width = w;
            SelectionBoxRectangle.Height = h;

            if (w >= 2.0 || h >= 2.0)
            {
                var selectionRect = new Rect(x, y, Math.Max(1.0, w), Math.Max(1.0, h));
                foreach (var node in _viewModel.Nodes)
                {
                    double height = node.VisualHeight > 10.0 ? node.VisualHeight : 260.0;
                    var nodeRect = new Rect(node.X, node.Y, NodeViewModel.NodeCardWidth, height);
                    bool intersects = selectionRect.IntersectsWith(nodeRect);

                    if (_boxSelectIsCtrl)
                    {
                        node.IsSelected = _boxSelectInitialSelection.Contains(node) ^ intersects;
                    }
                    else
                    {
                        node.IsSelected = intersects;
                    }
                }
            }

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
            return;
        }

        if (_isBoxSelecting)
        {
            FinishBoxSelection();
            e.Handled = true;
        }
    }

    private void FinishBoxSelection()
    {
        _isBoxSelecting = false;
        _boxSelectInitialSelection.Clear();
        SelectionBoxRectangle.Visibility = Visibility.Collapsed;
        if (CanvasViewport.IsMouseCaptured)
        {
            CanvasViewport.ReleaseMouseCapture();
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
            e.Handled = true;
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
            _pendingExclusiveSelectNode = null;
            _draggedNodeStartPositions.Clear();
            _hasMovedDraggedNodes = false;
            _viewModel.EndInteractiveDrag();
        }
    }

    private void OnConnectionMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ConnectionViewModel conn)
        {
            conn.IsHovered = true;
        }
    }

    private void OnConnectionMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ConnectionViewModel conn)
        {
            conn.IsHovered = false;
        }
    }

    private void OnConnectionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ConnectionViewModel conn)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
            {
                foreach (var n in _viewModel.Nodes) n.IsSelected = false;
            }
            foreach (var c in _viewModel.Connections) c.IsSelected = false;
            conn.IsSelected = true;
            e.Handled = true;
        }
    }
}