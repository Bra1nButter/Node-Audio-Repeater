using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class MainViewModel
{
    private int ResolveInitialBufferForDevice(AudioDeviceInfo? dev)
    {
        if (_isGlobalAutoBuffer)
        {
            int rate = dev?.DefaultFormat?.SampleRate ?? 48000;
            return AutoBufferPolicy.ResolveInitialAutoBuffer(rate, dev?.PeriodCapabilities, _enableExclusiveModeByDefault);
        }
        return _masterBufferFrameSize;
    }

    public void LoadDefaultTemplate()
    {
        StopEngine();

        var capDev = AvailableCaptureDevices.FirstOrDefault();
        var renDev = AvailableRenderDevices.FirstOrDefault();

        var newGraph = new AudioRoutingGraphModel();

        var inFormat = capDev?.DefaultFormat ?? new AudioFormat(48000, 24, 2, AudioEncoding.Pcm);
        int inBuf = ResolveInitialBufferForDevice(capDev);
        var inConfig = new AudioStreamConfig(inBuf, _enableExclusiveModeByDefault, inFormat.SampleRate, inFormat.BitDepth, inFormat.Channels);
        var inNode = new InputDeviceNode(
            "in-mic",
            capDev?.Name ?? "Микрофон / Вход",
            capDev?.Id ?? Guid.NewGuid().ToString(),
            capDev?.Name ?? "Аудиовход WASAPI",
            inFormat,
            inConfig)
        {
            PositionX = InputColumnX,
            PositionY = 60,
            Volume = 1.0f,
            BufferMode = NodeBufferMode.Global,
            ManualBufferFrameSize = _masterBufferFrameSize
        };

        var repeaterNode = new AudioMixerNode("repeater-main", "Узел-Повторитель 1", 2, AudioFormat.StandardStereo48k)
        {
            PositionX = MixerColumnX,
            PositionY = 60,
            QualityMode = QualityMode.AutoBestSource,
            EnableSafetyLimiter = true,
            EnableKeepAlive = false,
            Volume = 1.0f
        };

        var outFormat = renDev?.DefaultFormat ?? new AudioFormat(48000, 24, 2, AudioEncoding.Pcm);
        int outBuf = ResolveInitialBufferForDevice(renDev);
        var outConfig = new AudioStreamConfig(outBuf, _enableExclusiveModeByDefault, outFormat.SampleRate, outFormat.BitDepth, outFormat.Channels);
        var outNode = new OutputDeviceNode(
            "out-speakers",
            renDev?.Name ?? "Динамики / Выход",
            renDev?.Id ?? Guid.NewGuid().ToString(),
            renDev?.Name ?? "Аудиовыход WASAPI",
            outFormat,
            outConfig)
        {
            PositionX = OutputColumnX,
            PositionY = 60,
            Volume = 1.0f,
            BufferMode = NodeBufferMode.Global,
            ManualBufferFrameSize = _masterBufferFrameSize
        };

        newGraph.AddNode(inNode);
        newGraph.AddNode(repeaterNode);
        newGraph.AddNode(outNode);
        newGraph.Connect(inNode.Id, repeaterNode.Id);
        newGraph.Connect(repeaterNode.Id, outNode.Id);

        _isAllSystemDevicesShown = false;
        OnPropertyChanged(nameof(IsAllSystemDevicesShown));
        OnPropertyChanged(nameof(PopulateSystemDevicesButtonText));

        _stateStore.ReplaceGraph(newGraph);
        UpdateDefaultRouteSelections();
        StatusMessage = "Загружен стартовый шаблон маршрутизации: Вход -> Повторитель (AutoBest) -> Выход.";
    }

    public void AddInputNode() => AddInputNode(null, null);

    public void AddInputNode(double? x, double? y)
    {
        int count = _stateStore.Graph.Nodes.Count(n => n.NodeType == AudioNodeType.InputDevice) + 1;
        string id = $"in-{count}";
        while (_stateStore.Graph.GetNode(id) != null)
            id = $"in-{++count}";

        var dev = AvailableCaptureDevices.ElementAtOrDefault(count - 1) ?? AvailableCaptureDevices.FirstOrDefault();
        var fmt = dev?.DefaultFormat ?? new AudioFormat(48000, 24, 2, AudioEncoding.Pcm);
        int buf = ResolveInitialBufferForDevice(dev);
        var cfg = new AudioStreamConfig(buf, _enableExclusiveModeByDefault, fmt.SampleRate, fmt.BitDepth, fmt.Channels);

        double posX = x.HasValue ? Math.Max(0, x.Value) : InputColumnX;
        double posY = y.HasValue ? Math.Max(0, y.Value) : 50 + ((count - 1) * VerticalNodeSpacing);

        var domainNode = new InputDeviceNode(
            id,
            dev?.Name ?? $"Вход {count}",
            dev?.Id ?? Guid.NewGuid().ToString(),
            dev?.Name ?? "WASAPI Вход",
            fmt,
            cfg)
        {
            PositionX = posX,
            PositionY = posY,
            BufferMode = NodeBufferMode.Global,
            ManualBufferFrameSize = _masterBufferFrameSize
        };

        bool hasPending = _pendingConnectionSource != null;
        _suppressUndoRecording = hasPending;
        try
        {
            _stateStore.AddNode(domainNode);
        }
        finally
        {
            _suppressUndoRecording = false;
        }

        ExpandCanvasToFitNodes();
        UpdateDefaultRouteSelections();

        if (!TryAutoConnectPendingCableToNewNode(id) && hasPending)
        {
            RecordUndoCheckpoint("Добавление аудиовхода");
        }
    }

    public void AddRepeaterNode() => AddRepeaterNode(null, null);

    public void AddRepeaterNode(double? x, double? y)
    {
        int count = _stateStore.Graph.Nodes.Count(n => n.NodeType == AudioNodeType.Mixer) + 1;
        string id = $"repeater-{count}";
        while (_stateStore.Graph.GetNode(id) != null)
            id = $"repeater-{++count}";

        double posX = x.HasValue ? Math.Max(0, x.Value) : MixerColumnX;
        double posY = y.HasValue ? Math.Max(0, y.Value) : 50 + ((count - 1) * VerticalNodeSpacing);

        var domainNode = new AudioMixerNode(id, $"Повторитель {count}", 2, AudioFormat.StandardStereo48k)
        {
            PositionX = posX,
            PositionY = posY,
            QualityMode = QualityMode.AutoBestSource,
            EnableSafetyLimiter = true,
            EnableKeepAlive = false
        };

        bool hasPending = _pendingConnectionSource != null;
        _suppressUndoRecording = hasPending;
        try
        {
            _stateStore.AddNode(domainNode);
        }
        finally
        {
            _suppressUndoRecording = false;
        }

        ExpandCanvasToFitNodes();
        UpdateDefaultRouteSelections();

        if (!TryAutoConnectPendingCableToNewNode(id) && hasPending)
        {
            RecordUndoCheckpoint("Добавление повторителя");
        }
    }

    public void AddOutputNode() => AddOutputNode(null, null);

    public void AddOutputNode(double? x, double? y)
    {
        int count = _stateStore.Graph.Nodes.Count(n => n.NodeType == AudioNodeType.OutputDevice) + 1;
        string id = $"out-{count}";
        while (_stateStore.Graph.GetNode(id) != null)
            id = $"out-{++count}";

        var dev = AvailableRenderDevices.ElementAtOrDefault(count - 1) ?? AvailableRenderDevices.FirstOrDefault();
        var fmt = dev?.DefaultFormat ?? new AudioFormat(48000, 24, 2, AudioEncoding.Pcm);
        int buf = ResolveInitialBufferForDevice(dev);
        var cfg = new AudioStreamConfig(buf, _enableExclusiveModeByDefault, fmt.SampleRate, fmt.BitDepth, fmt.Channels);

        double posX = x.HasValue ? Math.Max(0, x.Value) : OutputColumnX;
        double posY = y.HasValue ? Math.Max(0, y.Value) : 50 + ((count - 1) * VerticalNodeSpacing);

        var domainNode = new OutputDeviceNode(
            id,
            dev?.Name ?? $"Выход {count}",
            dev?.Id ?? Guid.NewGuid().ToString(),
            dev?.Name ?? "WASAPI Выход",
            fmt,
            cfg)
        {
            PositionX = posX,
            PositionY = posY,
            BufferMode = NodeBufferMode.Global,
            ManualBufferFrameSize = _masterBufferFrameSize
        };

        bool hasPending = _pendingConnectionSource != null;
        _suppressUndoRecording = hasPending;
        try
        {
            _stateStore.AddNode(domainNode);
        }
        finally
        {
            _suppressUndoRecording = false;
        }

        ExpandCanvasToFitNodes();
        UpdateDefaultRouteSelections();

        if (!TryAutoConnectPendingCableToNewNode(id) && hasPending)
        {
            RecordUndoCheckpoint("Добавление аудиовыхода");
        }
    }

    private bool TryAutoConnectPendingCableToNewNode(string newNodeId)
    {
        var pendingPin = _pendingConnectionSource;
        if (pendingPin == null) return false;

        var newNodeVm = Nodes.FirstOrDefault(n => string.Equals(n.Id, newNodeId, StringComparison.OrdinalIgnoreCase));
        if (newNodeVm == null) return false;

        NodePinViewModel? targetPinOnNewNode = pendingPin.IsInput
            ? (newNodeVm.OutputPins.FirstOrDefault(p => !p.IsConnected) ?? newNodeVm.OutputPins.FirstOrDefault())
            : (newNodeVm.InputPins.FirstOrDefault(p => !p.IsConnected) ?? newNodeVm.InputPins.FirstOrDefault());

        if (targetPinOnNewNode == null) return false;

        string pendingOwnerName = pendingPin.OwnerNode.Name;
        if (ConnectPins(pendingPin, targetPinOnNewNode))
        {
            PendingConnectionSource = null;
            StatusMessage = $"Создан узел '{newNodeVm.Name}' и автоматически подключен к '{pendingOwnerName}'.";
            return true;
        }

        return false;
    }

    public NodeViewModel? InsertRepeaterOnConnection(ConnectionViewModel conn, double? canvasX = null, double? canvasY = null)
    {
        ArgumentNullException.ThrowIfNull(conn);

        var link = _stateStore.Graph.GetLink(conn.Id);
        if (link == null) return null;

        var srcNode = _stateStore.Graph.GetNode(link.SourceNodeId);
        var tgtNode = _stateStore.Graph.GetNode(link.TargetNodeId);
        if (srcNode == null || tgtNode == null) return null;

        string srcId = link.SourceNodeId;
        string srcPortId = link.SourcePortId;
        string tgtId = link.TargetNodeId;
        string tgtPortId = link.TargetPortId;
        float origVolume = link.Volume;
        bool origMuted = link.IsMuted;

        int repIndex = _stateStore.Graph.Nodes.Count(n => n.NodeType == AudioNodeType.Mixer) + 1;
        string repId = $"repeater-{repIndex}";
        while (_stateStore.Graph.GetNode(repId) != null)
        {
            repId = $"repeater-{++repIndex}";
        }

        double repX = canvasX.HasValue
            ? Math.Max(0, canvasX.Value - (NodeViewModel.NodeCardWidth * 0.5))
            : Math.Max(0, (srcNode.PositionX + tgtNode.PositionX) * 0.5);

        double repY = canvasY.HasValue
            ? Math.Max(0, canvasY.Value - 110.0)
            : Math.Max(0, (srcNode.PositionY + tgtNode.PositionY) * 0.5);

        bool prevSync = _isSyncing;
        _isSyncing = true;
        try
        {
            _stateStore.Graph.Disconnect(link.Id);

            var repeater = new AudioMixerNode(repId, $"Повторитель {repIndex}", 2, AudioFormat.StandardStereo48k)
            {
                PositionX = repX,
                PositionY = repY,
                QualityMode = QualityMode.AutoBestSource,
                EnableSafetyLimiter = true,
                EnableKeepAlive = false,
                Volume = 1.0f
            };

            _stateStore.Graph.AddNode(repeater);
            _stateStore.Graph.Connect(srcId, srcPortId, repeater.Id, repeater.DefaultInputPin.Id, new RouteParameters(Volume: 1.0f, IsMuted: false));
            _stateStore.Graph.Connect(repeater.Id, repeater.DefaultOutputPin.Id, tgtId, tgtPortId, new RouteParameters(Volume: origVolume, IsMuted: origMuted));
            _stateStore.RecalculateGraphState();
        }
        finally
        {
            _isSyncing = prevSync;
        }

        SyncProjectionsFromStore();
        ExpandCanvasToFitNodes();
        UpdateDefaultRouteSelections();
        ApplyGraphToEngine();
        if (!_isRestoringHistory)
        {
            RecordUndoCheckpoint("Вставка повторителя на кабель");
        }

        StatusMessage = $"Вставлен узел-повторитель 'Повторитель {repIndex}' в маршрут '{srcNode.Name}' -> '{tgtNode.Name}'.";
        return Nodes.FirstOrDefault(n => string.Equals(n.Id, repId, StringComparison.OrdinalIgnoreCase));
    }

    public NodePinViewModel? DetachPinConnection(NodePinViewModel clickedPin)
    {
        if (clickedPin == null) return null;

        var conn = Connections.FirstOrDefault(c =>
            ReferenceEquals(c.SourcePin, clickedPin) ||
            ReferenceEquals(c.TargetPin, clickedPin) ||
            (string.Equals(c.SourcePin.OwnerNode.Id, clickedPin.OwnerNode.Id, StringComparison.OrdinalIgnoreCase) &&
             string.Equals(c.SourcePin.PinId, clickedPin.PinId, StringComparison.OrdinalIgnoreCase)) ||
            (string.Equals(c.TargetPin.OwnerNode.Id, clickedPin.OwnerNode.Id, StringComparison.OrdinalIgnoreCase) &&
             string.Equals(c.TargetPin.PinId, clickedPin.PinId, StringComparison.OrdinalIgnoreCase)));

        if (conn == null) return null;

        bool clickedIsTarget = ReferenceEquals(conn.TargetPin, clickedPin) ||
                               (clickedPin.IsInput && string.Equals(conn.TargetPin.OwnerNode.Id, clickedPin.OwnerNode.Id, StringComparison.OrdinalIgnoreCase));

        string anchorNodeId = clickedIsTarget ? conn.SourcePin.OwnerNode.Id : conn.TargetPin.OwnerNode.Id;
        string anchorPinId = clickedIsTarget ? conn.SourcePin.PinId : conn.TargetPin.PinId;
        bool anchorIsInput = !clickedIsTarget;

        if (!_stateStore.Disconnect(conn.Id))
            return null;

        var anchorNodeVm = Nodes.FirstOrDefault(n => string.Equals(n.Id, anchorNodeId, StringComparison.OrdinalIgnoreCase));
        if (anchorNodeVm == null) return null;

        NodePinViewModel? anchorPinVm = anchorIsInput
            ? (anchorNodeVm.InputPins.FirstOrDefault(p => string.Equals(p.PinId, anchorPinId, StringComparison.OrdinalIgnoreCase) && !p.IsConnected)
               ?? anchorNodeVm.InputPins.FirstOrDefault(p => !p.IsConnected)
               ?? anchorNodeVm.InputPins.LastOrDefault())
            : (anchorNodeVm.OutputPins.FirstOrDefault(p => string.Equals(p.PinId, anchorPinId, StringComparison.OrdinalIgnoreCase) && !p.IsConnected)
               ?? anchorNodeVm.OutputPins.FirstOrDefault(p => !p.IsConnected)
               ?? anchorNodeVm.OutputPins.LastOrDefault());

        if (anchorPinVm != null)
        {
            PendingConnectionSource = anchorPinVm;
            StatusMessage = $"Кабель отвязан от '{clickedPin.OwnerNode.Name}'. Выберите другой пин или создайте узел через ПКМ.";
        }

        return anchorPinVm;
    }

    public NodeViewModel DuplicateNode(NodeViewModel source)
    {
        ArgumentNullException.ThrowIfNull(source);

        int suffix = _stateStore.Graph.Nodes.Count + 1;
        string newId = $"{source.Id}-copy-{suffix}";
        while (_stateStore.Graph.GetNode(newId) != null)
        {
            newId = $"{source.Id}-copy-{++suffix}";
        }

        var encoding = source.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
        var fmt = new AudioFormat(source.SampleRate, source.BitDepth, source.Channels, encoding);
        var cfg = new AudioStreamConfig(source.BufferFrameSize, source.ExclusiveMode, source.SampleRate, source.BitDepth, source.Channels);

        AudioNode copyDomain = source.NodeType switch
        {
            AudioNodeType.InputDevice => new InputDeviceNode(newId, $"{source.Name} (Копия)", source.DeviceId, source.DeviceDisplayName, fmt, cfg)
            {
                BufferMode = source.BufferMode,
                ManualBufferFrameSize = source.ManualBufferFrameSize
            },
            AudioNodeType.OutputDevice => new OutputDeviceNode(newId, $"{source.Name} (Копия)", source.DeviceId, source.DeviceDisplayName, fmt, cfg)
            {
                BufferMode = source.BufferMode,
                ManualBufferFrameSize = source.ManualBufferFrameSize
            },
            _ => new AudioMixerNode(newId, $"{source.Name} (Копия)", source.Channels, fmt)
            {
                QualityMode = source.QualityMode,
                EnableSafetyLimiter = source.EnableLimiter,
                EnableKeepAlive = source.EnableKeepAlive
            }
        };

        copyDomain.PositionX = source.X + 40;
        copyDomain.PositionY = source.Y + VerticalNodeSpacing;
        copyDomain.Volume = source.Volume;
        copyDomain.IsMuted = source.IsMuted;

        _stateStore.AddNode(copyDomain);
        ExpandCanvasToFitNodes();
        StatusMessage = $"Создана копия узла '{source.Name}'.";
        return Nodes.First(n => string.Equals(n.Id, newId, StringComparison.OrdinalIgnoreCase));
    }

    public void DisconnectAllNodeLinks(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        int count = _stateStore.DisconnectAllNodeLinks(node.Id);
        StatusMessage = $"Все связи узла '{node.Name}' отключены ({count}).";
    }

    public void RemoveConnection(ConnectionViewModel conn)
    {
        ArgumentNullException.ThrowIfNull(conn);
        if (_stateStore.Disconnect(conn.Id))
        {
            StatusMessage = "Соединение удалено.";
        }
    }

    public void RemoveNode(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        string name = node.Name;
        if (_stateStore.RemoveNode(node.Id))
        {
            UpdateDefaultRouteSelections();
            StatusMessage = $"Узел '{name}' удален.";
        }
    }

    public void AddRouteFromTable()
    {
        if (SelectedNewRouteSource == null || SelectedNewRouteTarget == null)
        {
            StatusMessage = "Выберите узел-источник и узел-назначение для создания маршрута.";
            return;
        }

        var outPin = SelectedNewRouteSource.OutputPins.FirstOrDefault(p => !p.IsConnected)
                     ?? SelectedNewRouteSource.OutputPins.LastOrDefault()
                     ?? SelectedNewRouteSource.OutputPins.FirstOrDefault();
        var inPin = SelectedNewRouteTarget.InputPins.FirstOrDefault(p => !p.IsConnected)
                    ?? SelectedNewRouteTarget.InputPins.LastOrDefault()
                    ?? SelectedNewRouteTarget.InputPins.FirstOrDefault();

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

        string srcId = outPin.OwnerNode.Id;
        string tgtId = inPin.OwnerNode.Id;

        if (_autoCreateRepeaterOnDirectConnect &&
            outPin.OwnerNode.IsInputDevice &&
            inPin.OwnerNode.IsOutputDevice)
        {
            var existingBridge = _stateStore.Graph.Nodes
                .OfType<AudioMixerNode>()
                .FirstOrDefault(m =>
                    _stateStore.Graph.GetIncomingLinks(m.Id).Any(l => string.Equals(l.SourceNodeId, srcId, StringComparison.OrdinalIgnoreCase)) &&
                    _stateStore.Graph.GetOutgoingLinks(m.Id).Any(l => string.Equals(l.TargetNodeId, tgtId, StringComparison.OrdinalIgnoreCase)));

            if (existingBridge != null)
            {
                return false;
            }

            int repIndex = _stateStore.Graph.Nodes.Count(n => n.NodeType == AudioNodeType.Mixer) + 1;
            string repId = $"repeater-{repIndex}";
            while (_stateStore.Graph.GetNode(repId) != null)
            {
                repId = $"repeater-{++repIndex}";
            }

            double midX = (outPin.OwnerNode.X + inPin.OwnerNode.X) * 0.5;
            double midY = (outPin.OwnerNode.Y + inPin.OwnerNode.Y) * 0.5;

            var blockingUnconnected = _stateStore.Graph.Nodes
                .OfType<AudioMixerNode>()
                .FirstOrDefault(n =>
                    !_stateStore.Graph.GetIncomingLinks(n.Id).Any() &&
                    !_stateStore.Graph.GetOutgoingLinks(n.Id).Any() &&
                    Math.Abs(n.PositionX - midX) < 240 && Math.Abs(n.PositionY - midY) < 280);

            if (blockingUnconnected != null)
            {
                blockingUnconnected.PositionY += VerticalNodeSpacing;
            }

            while (_stateStore.Graph.Nodes.Any(n => Math.Abs(n.PositionX - midX) < 240 && Math.Abs(n.PositionY - midY) < 280))
            {
                midY += VerticalNodeSpacing;
            }

            bool prevSync = _isSyncing;
            _isSyncing = true;
            try
            {
                var autoRepeater = new AudioMixerNode(repId, $"Повторитель {repIndex}", 2, AudioFormat.StandardStereo48k)
                {
                    PositionX = midX,
                    PositionY = midY,
                    QualityMode = QualityMode.AutoBestSource,
                    EnableSafetyLimiter = true,
                    EnableKeepAlive = false,
                    Volume = 1.0f
                };

                _stateStore.Graph.AddNode(autoRepeater);
                _stateStore.Graph.Connect(srcId, outPin.PinId, autoRepeater.Id, autoRepeater.DefaultInputPin.Id);
                _stateStore.Graph.Connect(autoRepeater.Id, autoRepeater.DefaultOutputPin.Id, tgtId, inPin.PinId);
                _stateStore.RecalculateGraphState();
            }
            finally
            {
                _isSyncing = prevSync;
            }

            SyncProjectionsFromStore();
            ApplyGraphToEngine();
            if (!_isRestoringHistory)
            {
                RecordUndoCheckpoint("Соединение через авто-повторитель");
            }
            StatusMessage = $"Автоматически создан узел-повторитель для связи '{outPin.OwnerNode.Name}' -> '{inPin.OwnerNode.Name}'.";
            return true;
        }

        if (!_stateStore.Graph.CanConnect(srcId, tgtId, out _))
            return false;

        try
        {
            _stateStore.Connect(srcId, outPin.PinId, tgtId, inPin.PinId);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void DeleteSelected()
    {
        var selectedLinks = Connections.Where(c => c.IsSelected).Select(c => c.Id).ToList();
        var selectedNodeIds = Nodes.Where(n => n.IsSelected).Select(n => n.Id).ToList();
        if (selectedLinks.Count == 0 && selectedNodeIds.Count == 0)
            return;

        bool prevSync = _isSyncing;
        _isSyncing = true;
        try
        {
            foreach (string linkId in selectedLinks)
            {
                _stateStore.Graph.Disconnect(linkId);
            }
            foreach (string nodeId in selectedNodeIds)
            {
                _stateStore.Graph.RemoveNode(nodeId);
            }
            _stateStore.RecalculateGraphState();
        }
        finally
        {
            _isSyncing = prevSync;
        }

        SyncProjectionsFromStore();
        UpdateDefaultRouteSelections();
        ApplyGraphToEngine();
        if (!_isRestoringHistory)
        {
            RecordUndoCheckpoint("Удаление выделенных элементов");
        }
        StatusMessage = $"Удалено узлов: {selectedNodeIds.Count}, связей: {selectedLinks.Count}.";
    }

    public void ClearGraph()
    {
        StopEngine();
        PendingConnectionSource = null;
        _isAllSystemDevicesShown = false;
        OnPropertyChanged(nameof(IsAllSystemDevicesShown));
        OnPropertyChanged(nameof(PopulateSystemDevicesButtonText));
        _stateStore.Clear();
        UpdateDefaultRouteSelections();
    }

    private void PushNodeViewModelToStore(NodeViewModel n, bool notify = true)
    {
        int effectiveBuffer = n.IsAutoBufferAdjusted
            ? n.BufferFrameSize
            : ResolveEffectiveNodeBufferFrames(n);

        if (n.IsDeviceNode && n.BufferFrameSize != effectiveBuffer && !n.IsAutoBufferAdjusted)
        {
            n.ApplyResolvedBufferFromContext(effectiveBuffer, _isGlobalAutoBuffer);
        }

        _stateStore.UpdateNodeFromViewModel(
            n.Id,
            n.Name,
            n.X,
            n.Y,
            n.Volume,
            n.IsMuted,
            n.SampleRate,
            n.BitDepth,
            n.Channels,
            effectiveBuffer,
            n.ExclusiveMode,
            n.DeviceId,
            n.DeviceDisplayName,
            n.QualityMode,
            n.EnableLimiter,
            n.EnableKeepAlive,
            notify,
            n.IsDeviceNode ? n.BufferMode : null,
            n.IsDeviceNode ? n.ManualBufferFrameSize : null);
    }

    public void SyncProjectionsFromStore()
    {
        if (_isSyncing) return;
        _isSyncing = true;
        try
        {
            var graph = _stateStore.Graph;
            var domainNodes = graph.Nodes;
            var domainLinks = graph.Links;
            var domainNodeIds = new HashSet<string>(domainNodes.Select(n => n.Id), StringComparer.OrdinalIgnoreCase);

            for (int i = Nodes.Count - 1; i >= 0; i--)
            {
                if (!domainNodeIds.Contains(Nodes[i].Id))
                {
                    Nodes.RemoveAt(i);
                }
            }

            foreach (var dn in domainNodes)
            {
                var incoming = graph.GetIncomingLinks(dn.Id).ToList();
                var outgoing = graph.GetOutgoingLinks(dn.Id).ToList();

                var vm = Nodes.FirstOrDefault(n => string.Equals(n.Id, dn.Id, StringComparison.OrdinalIgnoreCase));
                if (vm == null)
                {
                    vm = new NodeViewModel(dn.Id, dn.Name, dn.NodeType, dn.PositionX, dn.PositionY)
                    {
                        BufferFrameSize = _masterBufferFrameSize
                    };
                    vm.SyncAvailableDevices(AvailableCaptureDevices, AvailableRenderDevices);
                    NodeViewModel capturedVm = vm;
                    vm.OnChanged = () => OnNodeViewModelMutated(capturedVm);
                    vm.OnDuplicateRequested = n => DuplicateNode(n);
                    vm.OnDisconnectAllRequested = DisconnectAllNodeLinks;
                    vm.OnDeleteRequested = RemoveNode;
                    vm.OnRestartRequested = n => RestartNode(n);
                    vm.OnResetAutoBufferRequested = n => ResetNodeAutoBuffer(n);
                    vm.SyncFromDomain(dn, incoming, outgoing, _isGlobalAutoBuffer);
                    Nodes.Add(vm);
                }
                else
                {
                    vm.SyncFromDomain(dn, incoming, outgoing, _isGlobalAutoBuffer);
                }
            }

            var domainLinkIds = new HashSet<string>(domainLinks.Select(l => l.Id), StringComparer.OrdinalIgnoreCase);
            for (int i = Connections.Count - 1; i >= 0; i--)
            {
                if (!domainLinkIds.Contains(Connections[i].Id))
                {
                    Connections[i].DetachPinListeners();
                    Connections.RemoveAt(i);
                }
            }

            foreach (var link in domainLinks)
            {
                var srcVm = Nodes.FirstOrDefault(n => string.Equals(n.Id, link.SourceNodeId, StringComparison.OrdinalIgnoreCase));
                var tgtVm = Nodes.FirstOrDefault(n => string.Equals(n.Id, link.TargetNodeId, StringComparison.OrdinalIgnoreCase));
                if (srcVm == null || tgtVm == null) continue;

                var srcPin = srcVm.OutputPins.FirstOrDefault(p => string.Equals(p.PinId, link.SourcePortId, StringComparison.OrdinalIgnoreCase))
                             ?? srcVm.OutputPins.FirstOrDefault();
                var tgtPin = tgtVm.InputPins.FirstOrDefault(p => string.Equals(p.PinId, link.TargetPortId, StringComparison.OrdinalIgnoreCase))
                             ?? tgtVm.InputPins.FirstOrDefault();

                if (srcPin == null || tgtPin == null) continue;

                var connVm = Connections.FirstOrDefault(c => string.Equals(c.Id, link.Id, StringComparison.OrdinalIgnoreCase));
                if (connVm == null)
                {
                    connVm = new ConnectionViewModel(link.Id, srcPin, tgtPin);
                    connVm.SyncFromDomain(link.Volume, link.IsMuted, srcPin, tgtPin);
                    ConnectionViewModel capturedConn = connVm;
                    connVm.OnChanged = () =>
                    {
                        _pendingUndoCoalesceKey = $"link:{capturedConn.Id}";
                        try
                        {
                            _stateStore.UpdateLinkParameters(capturedConn.Id, capturedConn.Volume, capturedConn.IsMuted);
                        }
                        finally
                        {
                            _pendingUndoCoalesceKey = null;
                        }
                    };
                    Connections.Add(connVm);
                }
                else
                {
                    connVm.SyncFromDomain(link.Volume, link.IsMuted, srcPin, tgtPin);
                }
            }

            for (int i = RouteRows.Count - 1; i >= 0; i--)
            {
                if (!domainLinkIds.Contains(RouteRows[i].ConnectionId))
                {
                    RouteRows.RemoveAt(i);
                }
            }

            foreach (var link in domainLinks)
            {
                var srcVm = Nodes.FirstOrDefault(n => string.Equals(n.Id, link.SourceNodeId, StringComparison.OrdinalIgnoreCase));
                var tgtVm = Nodes.FirstOrDefault(n => string.Equals(n.Id, link.TargetNodeId, StringComparison.OrdinalIgnoreCase));
                if (srcVm == null || tgtVm == null) continue;

                var row = RouteRows.FirstOrDefault(r => string.Equals(r.ConnectionId, link.Id, StringComparison.OrdinalIgnoreCase));
                if (row == null)
                {
                    row = new RouteRowViewModel(link.Id, srcVm.Id, srcVm.Name, tgtVm.Id, tgtVm.Name);
                    RouteRowViewModel capturedRow = row;
                    row.OnChanged = () =>
                    {
                        _pendingUndoCoalesceKey = $"link:{capturedRow.ConnectionId}";
                        try
                        {
                            _stateStore.UpdateLinkParameters(capturedRow.ConnectionId, capturedRow.Volume, capturedRow.IsMuted);
                        }
                        finally
                        {
                            _pendingUndoCoalesceKey = null;
                        }
                    };
                    row.OnDeleteRequested = r => _stateStore.Disconnect(r.ConnectionId);
                    row.SyncFromDomain(
                        srcVm.Name,
                        tgtVm.Name,
                        link.Volume,
                        link.IsMuted,
                        tgtVm.SampleRate,
                        tgtVm.BitDepth,
                        tgtVm.Channels,
                        tgtVm.DisplayBufferFrames,
                        tgtVm.NodeType,
                        tgtVm.QualityMode);
                    RouteRows.Add(row);
                }
                else
                {
                    row.SyncFromDomain(
                        srcVm.Name,
                        tgtVm.Name,
                        link.Volume,
                        link.IsMuted,
                        tgtVm.SampleRate,
                        tgtVm.BitDepth,
                        tgtVm.Channels,
                        tgtVm.DisplayBufferFrames,
                        tgtVm.NodeType,
                        tgtVm.QualityMode);
                }
            }

            var positions = Nodes.ToDictionary(n => n.Id, n => (n.X, n.Y), StringComparer.OrdinalIgnoreCase);
            DslText = _dslService.FormatGraphToDsl(graph, positions);
            _hasUnappliedDslEdits = false;
            DslErrorMessage = null;

            OnPropertyChanged(nameof(ActiveRoutesCount));
            OnPropertyChanged(nameof(HasAnyAutoAdjustedNode));
            OnPropertyChanged(nameof(LatencyDisplay));
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void OnNodeViewModelMutated(NodeViewModel node)
    {
        if (_isSyncing) return;
        if (_isInteractiveDragging)
        {
            var domainNode = _stateStore.Graph.GetNode(node.Id);
            if (domainNode != null)
            {
                domainNode.PositionX = node.X;
                domainNode.PositionY = node.Y;
            }
            return;
        }

        _pendingUndoCoalesceKey = $"node:{node.Id}";
        try
        {
            PushNodeViewModelToStore(node, notify: true);
        }
        finally
        {
            _pendingUndoCoalesceKey = null;
        }
    }

    public AudioRoutingGraphModel BuildCoreGraphModel()
    {
        _stateStore.RecalculateGraphState();
        return _stateStore.Graph;
    }
}