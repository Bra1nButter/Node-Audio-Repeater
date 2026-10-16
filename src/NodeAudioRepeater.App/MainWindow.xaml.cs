using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NodeAudioRepeater.App.ViewModels;

namespace NodeAudioRepeater.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    private NodeViewModel? _draggedNode;
    private Point _dragStartMousePos;
    private Point _nodeStartPos;

    private NodePinViewModel? _draggedPin;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
    }

    private void OnSelectNodeGraphView(object sender, RoutedEventArgs e)
    {
        _viewModel.CurrentViewMode = AppViewMode.NodeGraph;
    }

    private void OnSelectStringTableView(object sender, RoutedEventArgs e)
    {
        _viewModel.CurrentViewMode = AppViewMode.StringTable;
    }

    private void OnNodeMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && sender is FrameworkElement fe && fe.DataContext is NodeViewModel node)
        {
            _draggedNode = node;
            _dragStartMousePos = e.GetPosition(GraphCanvas);
            _nodeStartPos = new Point(node.X, node.Y);

            foreach (var n in _viewModel.Nodes) n.IsSelected = false;
            node.IsSelected = true;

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

            // Update all connection positions attached to this node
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
            e.Handled = true;
        }
    }

    private void OnPinMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is NodePinViewModel pin)
        {
            if (_draggedPin == null)
            {
                // Start connection drag
                _draggedPin = pin;
                _viewModel.StatusMessage = $"Выбран пин '{pin.OwnerNode.Name} : {pin.Name}'. Нажмите на ответный пин для соединения.";
            }
            else
            {
                // Complete connection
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
                PendingCablePath.Visibility = Visibility.Collapsed;
            }
            e.Handled = true;
        }
    }

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_draggedPin != null)
        {
            _draggedPin = null;
            PendingCablePath.Visibility = Visibility.Collapsed;
            _viewModel.StatusMessage = "Соединение отменено.";
        }

        foreach (var n in _viewModel.Nodes) n.IsSelected = false;
        foreach (var c in _viewModel.Connections) c.IsSelected = false;
    }

    private void OnConnectionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ConnectionViewModel conn)
        {
            if (e.RightButton == MouseButtonState.Pressed)
            {
                // Delete connection on right click
                _viewModel.Connections.Remove(conn);
                conn.SourcePin.IsConnected = false;
                conn.TargetPin.IsConnected = false;
                _viewModel.SyncGraphToDslAndTable();
                _viewModel.StatusMessage = "Соединение удалено.";
                e.Handled = true;
            }
            else
            {
                foreach (var c in _viewModel.Connections) c.IsSelected = false;
                conn.IsSelected = true;
            }
        }
    }

    private void OnDeleteNodeClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is NodeViewModel node)
        {
            node.IsSelected = true;
            _viewModel.DeleteSelected();
            _viewModel.StatusMessage = $"Узел '{node.Name}' удален.";
        }
    }
}
