using System;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class MainViewModel
{
    public void LoadDefaultTemplate()
    {
        ClearGraph();

        var capDev = AvailableCaptureDevices.FirstOrDefault();
        var renDev = AvailableRenderDevices.FirstOrDefault();

        var inNode = new NodeViewModel("in-mic", capDev?.Name ?? "Микрофон / Вход", AudioNodeType.InputDevice, InputColumnX, 60)
        {
            DeviceId = capDev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = capDev?.Name ?? "Аудиовход WASAPI",
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = capDev?.DefaultFormat.SampleRate ?? 48000,
            BitDepth = capDev?.DefaultFormat.BitDepth ?? 24,
            Channels = capDev?.DefaultFormat.Channels ?? 2,
            ExclusiveMode = _enableExclusiveModeByDefault,
            QualityMode = QualityMode.AutoBestSource,
            Volume = 1.0f
        };

        var repeaterNode = new NodeViewModel("repeater-main", "Узел-Повторитель 1", AudioNodeType.Mixer, MixerColumnX, 60)
        {
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = 48000,
            BitDepth = 32,
            Channels = 2,
            QualityMode = QualityMode.AutoBestSource,
            EnableLimiter = true,
            Volume = 1.0f
        };

        var outNode = new NodeViewModel("out-speakers", renDev?.Name ?? "Динамики / Выход", AudioNodeType.OutputDevice, OutputColumnX, 60)
        {
            DeviceId = renDev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = renDev?.Name ?? "Аудиовыход WASAPI",
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = renDev?.DefaultFormat.SampleRate ?? 48000,
            BitDepth = renDev?.DefaultFormat.BitDepth ?? 24,
            Channels = renDev?.DefaultFormat.Channels ?? 2,
            ExclusiveMode = _enableExclusiveModeByDefault,
            QualityMode = QualityMode.Manual,
            Volume = 1.0f
        };

        AddNodeInternal(inNode);
        AddNodeInternal(repeaterNode);
        AddNodeInternal(outNode);

        ConnectPins(inNode.OutputPins[0], repeaterNode.InputPins[0]);
        ConnectPins(repeaterNode.OutputPins[0], outNode.InputPins[0]);

        ResolveAutoQualityModes();
        UpdateDefaultRouteSelections();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
        StatusMessage = "Загружен стартовый шаблон маршрутизации: Вход -> Повторитель (AutoBest) -> Выход.";
    }

    public void AddInputNode()
    {
        int count = Nodes.Count(n => n.NodeType == AudioNodeType.InputDevice) + 1;
        string id = $"in-{count}";
        while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)))
            id = $"in-{++count}";

        var dev = AvailableCaptureDevices.ElementAtOrDefault(count - 1) ?? AvailableCaptureDevices.FirstOrDefault();
        var node = new NodeViewModel(id, dev?.Name ?? $"Вход {count}", AudioNodeType.InputDevice, InputColumnX, 50 + ((count - 1) * VerticalNodeSpacing))
        {
            DeviceId = dev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = dev?.Name ?? "WASAPI Вход",
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = dev?.DefaultFormat.SampleRate ?? 48000,
            BitDepth = dev?.DefaultFormat.BitDepth ?? 24,
            Channels = dev?.DefaultFormat.Channels ?? 2,
            ExclusiveMode = _enableExclusiveModeByDefault
        };
        AddNodeInternal(node);
        UpdateDefaultRouteSelections();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    public void AddRepeaterNode()
    {
        int count = Nodes.Count(n => n.NodeType == AudioNodeType.Mixer) + 1;
        string id = $"repeater-{count}";
        while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)))
            id = $"repeater-{++count}";

        var node = new NodeViewModel(id, $"Повторитель {count}", AudioNodeType.Mixer, MixerColumnX, 50 + ((count - 1) * VerticalNodeSpacing))
        {
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = 48000,
            BitDepth = 32,
            Channels = 2,
            QualityMode = QualityMode.AutoBestSource,
            EnableLimiter = true
        };
        AddNodeInternal(node);
        UpdateDefaultRouteSelections();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    public void AddOutputNode()
    {
        int count = Nodes.Count(n => n.NodeType == AudioNodeType.OutputDevice) + 1;
        string id = $"out-{count}";
        while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)))
            id = $"out-{++count}";

        var dev = AvailableRenderDevices.ElementAtOrDefault(count - 1) ?? AvailableRenderDevices.FirstOrDefault();
        var node = new NodeViewModel(id, dev?.Name ?? $"Выход {count}", AudioNodeType.OutputDevice, OutputColumnX, 50 + ((count - 1) * VerticalNodeSpacing))
        {
            DeviceId = dev?.Id ?? Guid.NewGuid().ToString(),
            DeviceDisplayName = dev?.Name ?? "WASAPI Выход",
            BufferFrameSize = _masterBufferFrameSize,
            SampleRate = dev?.DefaultFormat.SampleRate ?? 48000,
            BitDepth = dev?.DefaultFormat.BitDepth ?? 24,
            Channels = dev?.DefaultFormat.Channels ?? 2,
            ExclusiveMode = _enableExclusiveModeByDefault
        };
        AddNodeInternal(node);
        UpdateDefaultRouteSelections();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    private void AddNodeInternal(NodeViewModel node)
    {
        node.SyncAvailableDevices(AvailableCaptureDevices, AvailableRenderDevices);
        node.OnChanged = OnGraphModified;
        node.OnDuplicateRequested = n => DuplicateNode(n);
        node.OnDisconnectAllRequested = DisconnectAllNodeLinks;
        node.OnDeleteRequested = RemoveNode;
        node.OnRestartRequested = n => RestartNode(n);
        Nodes.Add(node);
    }

    public NodeViewModel DuplicateNode(NodeViewModel source)
    {
        ArgumentNullException.ThrowIfNull(source);

        int suffix = Nodes.Count + 1;
        string newId = $"{source.Id}-copy-{suffix}";
        while (Nodes.Any(n => string.Equals(n.Id, newId, StringComparison.OrdinalIgnoreCase)))
        {
            newId = $"{source.Id}-copy-{++suffix}";
        }

        var copy = new NodeViewModel(newId, $"{source.Name} (Копия)", source.NodeType, source.X + 40, source.Y + VerticalNodeSpacing)
        {
            DeviceId = source.DeviceId,
            DeviceDisplayName = source.DeviceDisplayName,
            SampleRate = source.SampleRate,
            BitDepth = source.BitDepth,
            Channels = source.Channels,
            BufferFrameSize = source.BufferFrameSize,
            ExclusiveMode = source.ExclusiveMode,
            QualityMode = source.QualityMode,
            EnableLimiter = source.EnableLimiter,
            Volume = source.Volume,
            IsMuted = source.IsMuted
        };
        copy.ResetDiagnostics();

        AddNodeInternal(copy);
        ResolveAutoQualityModes();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
        StatusMessage = $"Создана копия узла '{source.Name}'.";
        return copy;
    }

    public void DisconnectAllNodeLinks(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);

        var attached = Connections
            .Where(c => c.SourcePin.OwnerNode == node || c.TargetPin.OwnerNode == node)
            .ToList();

        foreach (var conn in attached)
        {
            Connections.Remove(conn);
            RefreshPinConnectionState(conn.SourcePin);
            RefreshPinConnectionState(conn.TargetPin);
        }

        OnPropertyChanged(nameof(ActiveRoutesCount));
        OnGraphModified();
        StatusMessage = $"Все связи узла '{node.Name}' отключены ({attached.Count}).";
    }

    public void RemoveConnection(ConnectionViewModel conn)
    {
        ArgumentNullException.ThrowIfNull(conn);
        if (Connections.Remove(conn))
        {
            RefreshPinConnectionState(conn.SourcePin);
            RefreshPinConnectionState(conn.TargetPin);
            OnPropertyChanged(nameof(ActiveRoutesCount));
            OnGraphModified();
            StatusMessage = "Соединение удалено.";
        }
    }

    public void RemoveNode(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);

        var attached = Connections
            .Where(c => c.SourcePin.OwnerNode == node || c.TargetPin.OwnerNode == node)
            .ToList();

        foreach (var conn in attached)
        {
            Connections.Remove(conn);
            RefreshPinConnectionState(conn.SourcePin);
            RefreshPinConnectionState(conn.TargetPin);
        }

        Nodes.Remove(node);
        UpdateDefaultRouteSelections();
        OnPropertyChanged(nameof(ActiveRoutesCount));
        OnGraphModified();
        StatusMessage = $"Узел '{node.Name}' удален.";
    }

    private void RefreshPinConnectionState(NodePinViewModel pin)
    {
        pin.IsConnected = Connections.Any(c => c.SourcePin == pin || c.TargetPin == pin);
    }

    public void AddRouteFromTable()
    {
        if (SelectedNewRouteSource == null || SelectedNewRouteTarget == null)
        {
            StatusMessage = "Выберите узел-источник и узел-назначение для создания маршрута.";
            return;
        }

        var outPin = SelectedNewRouteSource.OutputPins.FirstOrDefault();
        var inPin = SelectedNewRouteTarget.InputPins.FirstOrDefault();

        if (outPin == null)
        {
            StatusMessage = $"Узел '{SelectedNewRouteSource.Name}' не имеет выходных портов.";
            return;
        }

        if (inPin == null)
        {
            StatusMessage = $"Узел '{SelectedNewRouteTarget.Name}' не имеет входных портов.";
            return;
        }

        if (ConnectPins(outPin, inPin))
        {
            StatusMessage = $"Маршрут добавлен: {SelectedNewRouteSource.Name} -> {SelectedNewRouteTarget.Name}";
        }
        else
        {
            StatusMessage = $"Не удалось создать маршрут {SelectedNewRouteSource.Name} -> {SelectedNewRouteTarget.Name} (уже существует или недопустим).";
        }
    }

    private void UpdateDefaultRouteSelections()
    {
        if (_selectedNewRouteSource == null || !Nodes.Contains(_selectedNewRouteSource))
        {
            SelectedNewRouteSource = Nodes.FirstOrDefault(n => n.OutputPins.Count > 0);
        }
        if (_selectedNewRouteTarget == null || !Nodes.Contains(_selectedNewRouteTarget))
        {
            SelectedNewRouteTarget = Nodes.FirstOrDefault(n => n.InputPins.Count > 0 && n != _selectedNewRouteSource)
                                     ?? Nodes.FirstOrDefault(n => n.InputPins.Count > 0);
        }
    }

    public bool ConnectPins(NodePinViewModel sourcePin, NodePinViewModel targetPin)
    {
        if (sourcePin == null || targetPin == null) return false;
        if (sourcePin.IsInput == targetPin.IsInput) return false;

        var outPin = sourcePin.IsInput ? targetPin : sourcePin;
        var inPin = sourcePin.IsInput ? sourcePin : targetPin;

        if (outPin.OwnerNode == inPin.OwnerNode) return false;

        if (_autoCreateRepeaterOnDirectConnect &&
            outPin.OwnerNode.IsInputDevice &&
            inPin.OwnerNode.IsOutputDevice)
        {
            var existingBridge = Nodes.FirstOrDefault(n =>
                n.IsMixerNode &&
                Connections.Any(c => c.SourcePin.OwnerNode == outPin.OwnerNode && c.TargetPin.OwnerNode == n) &&
                Connections.Any(c => c.SourcePin.OwnerNode == n && c.TargetPin.OwnerNode == inPin.OwnerNode));

            if (existingBridge != null)
            {
                return false;
            }

            int repIndex = Nodes.Count(n => n.IsMixerNode) + 1;
            string repId = $"repeater-{repIndex}";
            while (Nodes.Any(n => string.Equals(n.Id, repId, StringComparison.OrdinalIgnoreCase)))
            {
                repId = $"repeater-{++repIndex}";
            }

            double midX = (outPin.OwnerNode.X + inPin.OwnerNode.X) * 0.5;
            double midY = (outPin.OwnerNode.Y + inPin.OwnerNode.Y) * 0.5;

            var blockingUnconnected = Nodes.FirstOrDefault(n =>
                n.IsMixerNode &&
                !Connections.Any(c => c.SourcePin.OwnerNode == n || c.TargetPin.OwnerNode == n) &&
                Math.Abs(n.X - midX) < 220 && Math.Abs(n.Y - midY) < 260);

            if (blockingUnconnected != null)
            {
                blockingUnconnected.Y += VerticalNodeSpacing;
            }

            while (Nodes.Any(n => Math.Abs(n.X - midX) < 220 && Math.Abs(n.Y - midY) < 260))
            {
                midY += VerticalNodeSpacing;
            }

            bool prevSync = _isSyncing;
            _isSyncing = true;
            try
            {
                var autoRepeater = new NodeViewModel(repId, $"Повторитель {repIndex}", AudioNodeType.Mixer, midX, midY)
                {
                    BufferFrameSize = _masterBufferFrameSize,
                    SampleRate = outPin.OwnerNode.SampleRate,
                    BitDepth = Math.Max(outPin.OwnerNode.BitDepth, inPin.OwnerNode.BitDepth),
                    Channels = Math.Max(outPin.OwnerNode.Channels, inPin.OwnerNode.Channels),
                    QualityMode = QualityMode.AutoBestSource,
                    EnableLimiter = true,
                    Volume = 1.0f
                };

                AddNodeInternal(autoRepeater);

                string id1 = $"link-{outPin.OwnerNode.Id}-{autoRepeater.Id}";
                var conn1 = new ConnectionViewModel(id1, outPin, autoRepeater.InputPins[0])
                {
                    OnChanged = OnGraphModified
                };
                Connections.Add(conn1);

                string id2 = $"link-{autoRepeater.Id}-{inPin.OwnerNode.Id}";
                var conn2 = new ConnectionViewModel(id2, autoRepeater.OutputPins[0], inPin)
                {
                    OnChanged = OnGraphModified
                };
                Connections.Add(conn2);
            }
            finally
            {
                _isSyncing = prevSync;
            }

            ResolveAutoQualityModes();
            OnPropertyChanged(nameof(ActiveRoutesCount));
            OnGraphModified();
            StatusMessage = $"Автоматически создан узел-повторитель для связи '{outPin.OwnerNode.Name}' -> '{inPin.OwnerNode.Name}'.";
            return true;
        }

        if (Connections.Any(c => c.SourcePin.OwnerNode == outPin.OwnerNode && c.TargetPin.OwnerNode == inPin.OwnerNode))
            return false;

        var testGraph = BuildCoreGraphModel();
        if (!testGraph.CanConnect(outPin.OwnerNode.Id, inPin.OwnerNode.Id, out _))
            return false;

        string id = $"link-{outPin.OwnerNode.Id}-{inPin.OwnerNode.Id}";
        var connection = new ConnectionViewModel(id, outPin, inPin)
        {
            OnChanged = OnGraphModified
        };

        Connections.Add(connection);
        ResolveAutoQualityModes();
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
            Connections.Remove(conn);
            RefreshPinConnectionState(conn.SourcePin);
            RefreshPinConnectionState(conn.TargetPin);
        }

        foreach (var node in selectedNodes)
        {
            var attachedConns = Connections.Where(c => c.SourcePin.OwnerNode == node || c.TargetPin.OwnerNode == node).ToList();
            foreach (var conn in attachedConns)
            {
                Connections.Remove(conn);
                RefreshPinConnectionState(conn.SourcePin);
                RefreshPinConnectionState(conn.TargetPin);
            }
            Nodes.Remove(node);
        }

        UpdateDefaultRouteSelections();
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
        _isAllSystemDevicesShown = false;
        OnPropertyChanged(nameof(IsAllSystemDevicesShown));
        OnPropertyChanged(nameof(PopulateSystemDevicesButtonText));
        UpdateDefaultRouteSelections();
        OnPropertyChanged(nameof(ActiveRoutesCount));
        OnGraphModified();
    }

    private void OnGraphModified()
    {
        if (_isSyncing || _isInteractiveDragging) return;
        ResolveAutoQualityModes();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
    }

    public AudioRoutingGraphModel BuildCoreGraphModel()
    {
        ResolveAutoQualityModes();

        var graph = new AudioRoutingGraphModel();

        foreach (var n in Nodes)
        {
            var encoding = n.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
            var format = new AudioFormat(n.SampleRate, n.BitDepth, n.Channels, encoding);
            var streamConfig = new AudioStreamConfig(n.BufferFrameSize, n.ExclusiveMode, n.SampleRate, n.BitDepth, n.Channels);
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
                coreNode = new OutputDeviceNode(n.Id, n.Name, n.DeviceId, adapterName, format, streamConfig)
                {
                    QualityMode = n.QualityMode
                };
            }
            else
            {
                coreNode = new AudioMixerNode(n.Id, n.Name, n.Channels, format)
                {
                    QualityMode = n.QualityMode,
                    EnableSafetyLimiter = n.EnableLimiter
                };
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
            }
        }

        return graph;
    }
}