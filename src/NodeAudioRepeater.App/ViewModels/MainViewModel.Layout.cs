using System;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class MainViewModel
{
    public void ResolveAutoQualityModes()
    {
        _stateStore.RecalculateGraphState();
        SyncProjectionsFromStore();
    }

    public void ToggleAllSystemDevices()
    {
        if (_isAllSystemDevicesShown)
        {
            HideUnconnectedSystemDevices();
        }
        else
        {
            ShowAllSystemDevices();
        }
    }

    public void PopulateAllSystemDevices() => ToggleAllSystemDevices();

    public void ShowAllSystemDevices()
    {
        if (!_isAllSystemDevicesShown)
        {
            _isAllSystemDevicesShown = true;
            OnPropertyChanged(nameof(IsAllSystemDevicesShown));
            OnPropertyChanged(nameof(PopulateSystemDevicesButtonText));
        }

        RefreshDevices();

        bool prevSync = _isSyncing;
        _isSyncing = true;
        int addedInputs = 0;
        int addedOutputs = 0;

        try
        {
            var graph = _stateStore.Graph;

            foreach (var capDev in AvailableCaptureDevices)
            {
                var existing = graph.Nodes.OfType<InputDeviceNode>()
                    .FirstOrDefault(n => string.Equals(n.DeviceId, capDev.Id, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    int idx = graph.Nodes.Count(n => n.NodeType == AudioNodeType.InputDevice) + 1;
                    string id = $"in-sys-{idx}";
                    while (graph.GetNode(id) != null)
                        id = $"in-sys-{++idx}";

                    int buf = ResolveInitialBufferForDevice(capDev);
                    var cfg = new AudioStreamConfig(buf, _enableExclusiveModeByDefault, capDev.DefaultFormat.SampleRate, capDev.DefaultFormat.BitDepth, capDev.DefaultFormat.Channels);
                    var inNode = new InputDeviceNode(id, capDev.Name, capDev.Id, capDev.Name, capDev.DefaultFormat, cfg)
                    {
                        PositionX = InputColumnX,
                        PositionY = 50 + ((idx - 1) * VerticalNodeSpacing),
                        Volume = 1.0f,
                        BufferMode = NodeBufferMode.Global,
                        ManualBufferFrameSize = _masterBufferFrameSize
                    };
                    graph.AddNode(inNode);
                    addedInputs++;
                }
                else
                {
                    existing.AdapterName = capDev.Name;
                    existing.DeviceFormat = capDev.DefaultFormat;
                    existing.StreamConfig = new AudioStreamConfig(
                        existing.StreamConfig.BufferFrameSize,
                        existing.StreamConfig.ExclusiveMode,
                        capDev.DefaultFormat.SampleRate,
                        capDev.DefaultFormat.BitDepth,
                        capDev.DefaultFormat.Channels);
                }
            }

            if (!graph.Nodes.OfType<AudioMixerNode>().Any())
            {
                var mixer = new AudioMixerNode("repeater-main", "Узел-Повторитель 1", 2, AudioFormat.StandardStereo48k)
                {
                    PositionX = MixerColumnX,
                    PositionY = 50,
                    QualityMode = QualityMode.AutoBestSource,
                    EnableSafetyLimiter = true,
                    Volume = 1.0f
                };
                graph.AddNode(mixer);
            }

            foreach (var renDev in AvailableRenderDevices)
            {
                var existing = graph.Nodes.OfType<OutputDeviceNode>()
                    .FirstOrDefault(n => string.Equals(n.DeviceId, renDev.Id, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    int idx = graph.Nodes.Count(n => n.NodeType == AudioNodeType.OutputDevice) + 1;
                    string id = $"out-sys-{idx}";
                    while (graph.GetNode(id) != null)
                        id = $"out-sys-{++idx}";

                    int buf = ResolveInitialBufferForDevice(renDev);
                    var cfg = new AudioStreamConfig(buf, _enableExclusiveModeByDefault, renDev.DefaultFormat.SampleRate, renDev.DefaultFormat.BitDepth, renDev.DefaultFormat.Channels);
                    var outNode = new OutputDeviceNode(id, renDev.Name, renDev.Id, renDev.Name, renDev.DefaultFormat, cfg)
                    {
                        PositionX = OutputColumnX,
                        PositionY = 50 + ((idx - 1) * VerticalNodeSpacing),
                        Volume = 1.0f,
                        BufferMode = NodeBufferMode.Global,
                        ManualBufferFrameSize = _masterBufferFrameSize
                    };
                    graph.AddNode(outNode);
                    addedOutputs++;
                }
                else
                {
                    existing.AdapterName = renDev.Name;
                    existing.DeviceFormat = renDev.DefaultFormat;
                    existing.StreamConfig = new AudioStreamConfig(
                        existing.StreamConfig.BufferFrameSize,
                        existing.StreamConfig.ExclusiveMode,
                        renDev.DefaultFormat.SampleRate,
                        renDev.DefaultFormat.BitDepth,
                        renDev.DefaultFormat.Channels);
                }
            }

            AutoLayoutDomainNodesCore();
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
            RecordUndoCheckpoint("Отобразить все устройства");
        }
        StatusMessage = $"Отображены все аудиоустройства системы: входов {Nodes.Count(n => n.IsInputDevice)} (+{addedInputs}), выходов {Nodes.Count(n => n.IsOutputDevice)} (+{addedOutputs}).";
    }

    public void HideUnconnectedSystemDevices()
    {
        if (_isAllSystemDevicesShown)
        {
            _isAllSystemDevicesShown = false;
            OnPropertyChanged(nameof(IsAllSystemDevicesShown));
            OnPropertyChanged(nameof(PopulateSystemDevicesButtonText));
        }

        bool prevSync = _isSyncing;
        _isSyncing = true;
        int removedCount = 0;
        try
        {
            var graph = _stateStore.Graph;
            var unconnectedIds = graph.Nodes
                .Where(n => !graph.GetIncomingLinks(n.Id).Any() && !graph.GetOutgoingLinks(n.Id).Any())
                .Select(n => n.Id)
                .ToList();

            foreach (string id in unconnectedIds)
            {
                if (graph.RemoveNode(id))
                    removedCount++;
            }

            AutoLayoutDomainNodesCore();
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
            RecordUndoCheckpoint("Скрыть незадействованные устройства");
        }
        StatusMessage = $"Скрыты неиспользуемые устройства ({removedCount}). Активные узлы со связями сохранены.";
    }

    public void AutoLayoutNodes()
    {
        bool prevSync = _isSyncing;
        _isSyncing = true;
        try
        {
            AutoLayoutDomainNodesCore();
        }
        finally
        {
            _isSyncing = prevSync;
        }

        SyncProjectionsFromStore();
        ExpandCanvasToFitNodes();
        if (!_isRestoringHistory)
        {
            RecordUndoCheckpoint("Автораскладка узлов");
        }
        StatusMessage = "Узлы автоматически выровнены по колонкам без перекрытий.";
    }

    private void ExpandCanvasToFitNodes()
    {
        double maxY = Nodes.Select(n => n.Y).DefaultIfEmpty(50.0).Max();
        double maxX = Nodes.Select(n => n.X).DefaultIfEmpty(OutputColumnX).Max();
        CanvasHeight = Math.Max(LogicalCanvasHeight, maxY + 420.0);
        CanvasWidth = Math.Max(LogicalCanvasWidth, maxX + 450.0);
    }

    private void AutoLayoutDomainNodesCore()
    {
        var graph = _stateStore.Graph;
        var inputs = graph.Nodes.Where(n => n.NodeType == AudioNodeType.InputDevice).ToList();
        var mixers = graph.Nodes.Where(n => n.NodeType == AudioNodeType.Mixer).ToList();
        var outputs = graph.Nodes.Where(n => n.NodeType == AudioNodeType.OutputDevice).ToList();

        for (int i = 0; i < inputs.Count; i++)
        {
            inputs[i].PositionX = InputColumnX;
            inputs[i].PositionY = 50.0 + (i * VerticalNodeSpacing);
        }

        for (int i = 0; i < outputs.Count; i++)
        {
            outputs[i].PositionX = OutputColumnX;
            outputs[i].PositionY = 50.0 + (i * VerticalNodeSpacing);
        }

        var connectedMixers = mixers
            .Where(m => graph.GetIncomingLinks(m.Id).Any() || graph.GetOutgoingLinks(m.Id).Any())
            .ToList();

        var unconnectedMixers = mixers
            .Where(m => !graph.GetIncomingLinks(m.Id).Any() && !graph.GetOutgoingLinks(m.Id).Any())
            .ToList();

        for (int pass = 0; pass < 3; pass++)
        {
            foreach (var mixer in connectedMixers)
            {
                var incomingNodes = graph.GetIncomingLinks(mixer.Id)
                    .Select(l => graph.GetNode(l.SourceNodeId))
                    .Where(n => n != null)
                    .Cast<AudioNode>()
                    .Distinct()
                    .ToList();

                var outgoingNodes = graph.GetOutgoingLinks(mixer.Id)
                    .Select(l => graph.GetNode(l.TargetNodeId))
                    .Where(n => n != null)
                    .Cast<AudioNode>()
                    .Distinct()
                    .ToList();

                double targetX;
                double targetY;

                if (incomingNodes.Count > 0 && outgoingNodes.Count > 0)
                {
                    targetX = (incomingNodes.Average(n => n.PositionX) + outgoingNodes.Average(n => n.PositionX)) * 0.5;
                    targetY = (incomingNodes.Average(n => n.PositionY) + outgoingNodes.Average(n => n.PositionY)) * 0.5;
                }
                else if (incomingNodes.Count > 0)
                {
                    targetX = MixerColumnX;
                    targetY = incomingNodes.Average(n => n.PositionY);
                }
                else if (outgoingNodes.Count > 0)
                {
                    targetX = MixerColumnX;
                    targetY = outgoingNodes.Average(n => n.PositionY);
                }
                else
                {
                    targetX = MixerColumnX;
                    targetY = 50.0;
                }

                mixer.PositionX = Math.Clamp(targetX, InputColumnX + 220.0, OutputColumnX - 220.0);
                mixer.PositionY = Math.Max(50.0, targetY);
            }
        }

        for (int iter = 0; iter < 25; iter++)
        {
            bool hadOverlap = false;
            for (int i = 0; i < connectedMixers.Count; i++)
            {
                var a = connectedMixers[i];
                for (int j = i + 1; j < connectedMixers.Count; j++)
                {
                    var b = connectedMixers[j];
                    if (Math.Abs(a.PositionX - b.PositionX) < NodeViewModel.NodeCardWidth)
                    {
                        double dist = b.PositionY - a.PositionY;
                        if (Math.Abs(dist) < VerticalNodeSpacing)
                        {
                            hadOverlap = true;
                            double overlap = VerticalNodeSpacing - Math.Abs(dist);
                            double shift = (overlap * 0.5) + 0.5;

                            if (dist >= 0)
                            {
                                a.PositionY -= shift;
                                b.PositionY += shift;
                            }
                            else
                            {
                                a.PositionY += shift;
                                b.PositionY -= shift;
                            }

                            if (a.PositionY < 50.0) a.PositionY = 50.0;
                            if (b.PositionY < 50.0) b.PositionY = 50.0;
                        }
                    }
                }
            }
            if (!hadOverlap) break;
        }

        double minY = connectedMixers.Select(m => m.PositionY).DefaultIfEmpty(50.0).Min();
        if (minY < 50.0)
        {
            double shiftDown = 50.0 - minY;
            foreach (var m in connectedMixers)
            {
                m.PositionY += shiftDown;
            }
        }

        double currentSlotY = 50.0;
        foreach (var unconnected in unconnectedMixers)
        {
            unconnected.PositionX = MixerColumnX;
            while (connectedMixers.Any(m => Math.Abs(m.PositionX - MixerColumnX) < NodeViewModel.NodeCardWidth && Math.Abs(m.PositionY - currentSlotY) < VerticalNodeSpacing))
            {
                currentSlotY += VerticalNodeSpacing;
            }
            unconnected.PositionY = currentSlotY;
            currentSlotY += VerticalNodeSpacing;
        }
    }
}