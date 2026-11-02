using System;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class MainViewModel
{
    public void ResolveAutoQualityModes()
    {
        bool wasSyncing = _isSyncing;
        _isSyncing = true;
        try
        {
            foreach (var node in Nodes.Where(n => n.IsMixerNode))
            {
                if (node.QualityMode == QualityMode.Manual)
                    continue;

                var incomingSources = Connections
                    .Where(c => c.TargetPin.OwnerNode == node)
                    .Select(c => c.SourcePin.OwnerNode)
                    .ToList();

                if (incomingSources.Count == 0)
                    continue;

                var sourceFormats = incomingSources
                    .Select(s => new AudioFormat(
                        s.SampleRate,
                        s.BitDepth,
                        s.Channels,
                        s.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm))
                    .ToList();

                var fallback = new AudioFormat(
                    node.SampleRate,
                    node.BitDepth,
                    node.Channels,
                    node.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm);

                var resolved = _qualityModeResolver.Resolve(node.QualityMode, sourceFormats, fallback);
                node.SampleRate = resolved.SampleRate;
                node.BitDepth = resolved.BitDepth;
                node.Channels = resolved.Channels;
            }

            foreach (var node in Nodes.Where(n => n.IsOutputDevice))
            {
                if (node.QualityMode == QualityMode.Manual)
                    continue;

                var incomingSources = Connections
                    .Where(c => c.TargetPin.OwnerNode == node)
                    .Select(c => c.SourcePin.OwnerNode)
                    .ToList();

                if (incomingSources.Count == 0)
                    continue;

                var sourceFormats = incomingSources
                    .Select(s => new AudioFormat(
                        s.SampleRate,
                        s.BitDepth,
                        s.Channels,
                        s.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm))
                    .ToList();

                var fallback = new AudioFormat(
                    node.SampleRate,
                    node.BitDepth,
                    node.Channels,
                    node.BitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm);

                var resolved = _qualityModeResolver.Resolve(node.QualityMode, sourceFormats, fallback);
                node.SampleRate = resolved.SampleRate;
                node.BitDepth = resolved.BitDepth;
                node.Channels = resolved.Channels;
            }
        }
        finally
        {
            _isSyncing = wasSyncing;
        }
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

        _isSyncing = true;
        int addedInputs = 0;
        int addedOutputs = 0;

        try
        {
            foreach (var capDev in AvailableCaptureDevices)
            {
                var existing = Nodes.FirstOrDefault(n => n.IsInputDevice && string.Equals(n.DeviceId, capDev.Id, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    int idx = Nodes.Count(n => n.IsInputDevice) + 1;
                    string id = $"in-sys-{idx}";
                    while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)))
                        id = $"in-sys-{++idx}";

                    var inNode = new NodeViewModel(id, capDev.Name, AudioNodeType.InputDevice, InputColumnX, 50 + ((idx - 1) * VerticalNodeSpacing))
                    {
                        DeviceId = capDev.Id,
                        DeviceDisplayName = capDev.Name,
                        BufferFrameSize = _masterBufferFrameSize,
                        SampleRate = capDev.DefaultFormat.SampleRate,
                        BitDepth = capDev.DefaultFormat.BitDepth,
                        Channels = capDev.DefaultFormat.Channels,
                        ExclusiveMode = _enableExclusiveModeByDefault,
                        QualityMode = QualityMode.AutoBestSource,
                        Volume = 1.0f
                    };
                    AddNodeInternal(inNode);
                    addedInputs++;
                }
                else
                {
                    existing.Name = capDev.Name;
                    existing.DeviceDisplayName = capDev.Name;
                    existing.SampleRate = capDev.DefaultFormat.SampleRate;
                    existing.BitDepth = capDev.DefaultFormat.BitDepth;
                    existing.Channels = capDev.DefaultFormat.Channels;
                }
            }

            if (!Nodes.Any(n => n.IsMixerNode))
            {
                var mixer = new NodeViewModel("repeater-main", "Узел-Повторитель 1", AudioNodeType.Mixer, MixerColumnX, 50)
                {
                    BufferFrameSize = _masterBufferFrameSize,
                    SampleRate = 48000,
                    BitDepth = 32,
                    Channels = 2,
                    QualityMode = QualityMode.AutoBestSource,
                    EnableLimiter = true,
                    Volume = 1.0f
                };
                AddNodeInternal(mixer);
            }

            foreach (var renDev in AvailableRenderDevices)
            {
                var existing = Nodes.FirstOrDefault(n => n.IsOutputDevice && string.Equals(n.DeviceId, renDev.Id, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    int idx = Nodes.Count(n => n.IsOutputDevice) + 1;
                    string id = $"out-sys-{idx}";
                    while (Nodes.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase)))
                        id = $"out-sys-{++idx}";

                    var outNode = new NodeViewModel(id, renDev.Name, AudioNodeType.OutputDevice, OutputColumnX, 50 + ((idx - 1) * VerticalNodeSpacing))
                    {
                        DeviceId = renDev.Id,
                        DeviceDisplayName = renDev.Name,
                        BufferFrameSize = _masterBufferFrameSize,
                        SampleRate = renDev.DefaultFormat.SampleRate,
                        BitDepth = renDev.DefaultFormat.BitDepth,
                        Channels = renDev.DefaultFormat.Channels,
                        ExclusiveMode = _enableExclusiveModeByDefault,
                        QualityMode = QualityMode.Manual,
                        Volume = 1.0f
                    };
                    AddNodeInternal(outNode);
                    addedOutputs++;
                }
                else
                {
                    existing.Name = renDev.Name;
                    existing.DeviceDisplayName = renDev.Name;
                    existing.SampleRate = renDev.DefaultFormat.SampleRate;
                    existing.BitDepth = renDev.DefaultFormat.BitDepth;
                    existing.Channels = renDev.DefaultFormat.Channels;
                }
            }

            AutoLayoutNodesCore();
        }
        finally
        {
            _isSyncing = false;
        }

        ResolveAutoQualityModes();
        UpdateDefaultRouteSelections();
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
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

        _isSyncing = true;
        int removedCount = 0;
        try
        {
            var unconnectedNodes = Nodes
                .Where(n => !Connections.Any(c => c.SourcePin.OwnerNode == n || c.TargetPin.OwnerNode == n))
                .ToList();

            foreach (var node in unconnectedNodes)
            {
                Nodes.Remove(node);
                removedCount++;
            }

            AutoLayoutNodesCore();
        }
        finally
        {
            _isSyncing = false;
        }

        ResolveAutoQualityModes();
        UpdateDefaultRouteSelections();
        OnPropertyChanged(nameof(ActiveRoutesCount));
        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
        StatusMessage = $"Скрыты неиспользуемые устройства ({removedCount}). Активные узлы со связями сохранены.";
    }

    public void AutoLayoutNodes()
    {
        _isSyncing = true;
        try
        {
            AutoLayoutNodesCore();
        }
        finally
        {
            _isSyncing = false;
        }

        SyncGraphToDslAndTable();
        StatusMessage = "Узлы автоматически выровнены по колонкам без перекрытий.";
    }

    private void AutoLayoutNodesCore()
    {
        var inputs = Nodes.Where(n => n.IsInputDevice).ToList();
        var mixers = Nodes.Where(n => n.IsMixerNode).ToList();
        var outputs = Nodes.Where(n => n.IsOutputDevice).ToList();

        for (int i = 0; i < inputs.Count; i++)
        {
            inputs[i].X = InputColumnX;
            inputs[i].Y = 50.0 + (i * VerticalNodeSpacing);
        }

        for (int i = 0; i < outputs.Count; i++)
        {
            outputs[i].X = OutputColumnX;
            outputs[i].Y = 50.0 + (i * VerticalNodeSpacing);
        }

        var connectedMixers = mixers
            .Where(m => Connections.Any(c => c.SourcePin.OwnerNode == m || c.TargetPin.OwnerNode == m))
            .ToList();

        var unconnectedMixers = mixers
            .Where(m => !Connections.Any(c => c.SourcePin.OwnerNode == m || c.TargetPin.OwnerNode == m))
            .ToList();

        for (int pass = 0; pass < 3; pass++)
        {
            foreach (var mixer in connectedMixers)
            {
                var incomingNodes = Connections
                    .Where(c => c.TargetPin.OwnerNode == mixer)
                    .Select(c => c.SourcePin.OwnerNode)
                    .Distinct()
                    .ToList();

                var outgoingNodes = Connections
                    .Where(c => c.SourcePin.OwnerNode == mixer)
                    .Select(c => c.TargetPin.OwnerNode)
                    .Distinct()
                    .ToList();

                double targetX;
                double targetY;

                if (incomingNodes.Count > 0 && outgoingNodes.Count > 0)
                {
                    targetX = (incomingNodes.Average(n => n.X) + outgoingNodes.Average(n => n.X)) * 0.5;
                    targetY = (incomingNodes.Average(n => n.Y) + outgoingNodes.Average(n => n.Y)) * 0.5;
                }
                else if (incomingNodes.Count > 0)
                {
                    targetX = MixerColumnX;
                    targetY = incomingNodes.Average(n => n.Y);
                }
                else if (outgoingNodes.Count > 0)
                {
                    targetX = MixerColumnX;
                    targetY = outgoingNodes.Average(n => n.Y);
                }
                else
                {
                    targetX = MixerColumnX;
                    targetY = 50.0;
                }

                mixer.X = Math.Clamp(targetX, InputColumnX + 220.0, OutputColumnX - 220.0);
                mixer.Y = Math.Max(50.0, targetY);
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
                    if (Math.Abs(a.X - b.X) < 260.0)
                    {
                        double dist = b.Y - a.Y;
                        if (Math.Abs(dist) < VerticalNodeSpacing)
                        {
                            hadOverlap = true;
                            double overlap = VerticalNodeSpacing - Math.Abs(dist);
                            double shift = (overlap * 0.5) + 0.5;

                            if (dist >= 0)
                            {
                                a.Y -= shift;
                                b.Y += shift;
                            }
                            else
                            {
                                a.Y += shift;
                                b.Y -= shift;
                            }

                            if (a.Y < 50.0) a.Y = 50.0;
                            if (b.Y < 50.0) b.Y = 50.0;
                        }
                    }
                }
            }
            if (!hadOverlap) break;
        }

        double minY = connectedMixers.Select(m => m.Y).DefaultIfEmpty(50.0).Min();
        if (minY < 50.0)
        {
            double shiftDown = 50.0 - minY;
            foreach (var m in connectedMixers)
            {
                m.Y += shiftDown;
            }
        }

        double currentSlotY = 50.0;
        foreach (var unconnected in unconnectedMixers)
        {
            unconnected.X = MixerColumnX;
            while (connectedMixers.Any(m => Math.Abs(m.X - MixerColumnX) < 260.0 && Math.Abs(m.Y - currentSlotY) < VerticalNodeSpacing))
            {
                currentSlotY += VerticalNodeSpacing;
            }
            unconnected.Y = currentSlotY;
            currentSlotY += VerticalNodeSpacing;
        }

        foreach (var conn in Connections)
        {
            conn.UpdatePositions();
        }
    }
}