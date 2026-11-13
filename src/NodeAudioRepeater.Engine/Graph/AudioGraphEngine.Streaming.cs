using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Engine.Graph;

public sealed partial class AudioGraphEngine
{
    public void HandleCaptureCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount)
    {
        var plan = _coordinator.ActivePlan;
        if (plan == null) return;

        var ringBuffer = plan.GetCaptureBuffer(nodeId);
        if (ringBuffer == null) return;

        if (_enableXrunProtection)
        {
            int freeFloats = ringBuffer.Capacity - ringBuffer.Count;
            if (freeFloats < buffer.Length)
            {
                int safeChannels = Math.Max(1, channelCount);
                int targetDrain = Math.Max(buffer.Length * 2, ringBuffer.Capacity / 4);
                int alignedDrain = (targetDrain / safeChannels) * safeChannels;
                ringBuffer.DiscardOldest(alignedDrain);
            }
        }

        ringBuffer.Write(buffer);

        if (_masterClockNodeId == null)
        {
            ProcessAudioBlock(frameCount);
        }
    }

    public void HandleRenderCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount)
    {
        var plan = _coordinator.ActivePlan;
        if (plan == null)
        {
            buffer.Clear();
            return;
        }

        string? currentMaster = _masterClockNodeId;
        if (currentMaster == null ||
            !_activeClients.TryGetValue(currentMaster, out var masterClient) ||
            !masterClient.IsRunning)
        {
            _masterClockNodeId = nodeId;
            currentMaster = nodeId;
        }

        var ringBuffer = plan.GetRenderBuffer(nodeId);
        int safeChannels = Math.Max(1, channelCount);
        int neededFloats = frameCount * safeChannels;

        if (ringBuffer != null)
        {
            // Demand-driven synchronized pumping:
            // If ANY active render node needs frames not yet in its ring buffer (e.g. when multiple outputs
            // are connected to one repeater/input with slightly different callback phases or buffer sizes),
            // pump the graph under _audioExecutionLock until its deficit is satisfied.
            // Because one ExecuteAudioBlock pushes frames into ALL active render ring buffers simultaneously,
            // sibling outputs will find their buffers already populated when their callbacks wake up.
            if (ringBuffer.Count < neededFloats)
            {
                lock (_audioExecutionLock)
                {
                    int maxQuantum = Math.Min(_bufferFrameSize > 0 ? _bufferFrameSize : 128, plan.MaxFramesPerBuffer);
                    if (maxQuantum <= 0) maxQuantum = 128;

                    int safetyIterations = 0;
                    int maxIterations = Math.Max(16, (frameCount / maxQuantum) + 4);

                    while (ringBuffer.Count < neededFloats && safetyIterations < maxIterations)
                    {
                        int deficitFrames = (neededFloats - ringBuffer.Count + safeChannels - 1) / safeChannels;
                        int stepFrames = Math.Clamp(deficitFrames, 1, plan.MaxFramesPerBuffer);
                        _coordinator.ExecuteAudioBlock(stepFrames);
                        safetyIterations++;
                        if (stepFrames >= deficitFrames) break;
                    }
                }
            }

            int read = ringBuffer.Read(buffer);
            var lastSamples = GetOrCreateRenderPlcState(nodeId, safeChannels);

            if (read >= safeChannels)
            {
                int lastFrameIdx = ((read / safeChannels) - 1) * safeChannels;
                for (int ch = 0; ch < safeChannels; ch++)
                {
                    lastSamples[ch] = buffer[lastFrameIdx + ch];
                }
            }

            if (read < buffer.Length)
            {
                if (_enableXrunProtection)
                {
                    int startFrame = read / safeChannels;
                    for (int f = startFrame; f < frameCount; f++)
                    {
                        int baseIdx = f * safeChannels;
                        for (int ch = 0; ch < safeChannels; ch++)
                        {
                            float decayed = lastSamples[ch] * 0.85f;
                            if (MathF.Abs(decayed) < 1e-5f) decayed = 0f;
                            lastSamples[ch] = decayed;
                            buffer[baseIdx + ch] = decayed;
                        }
                    }
                }
                else
                {
                    buffer.Slice(read).Clear();
                }
            }
        }
        else
        {
            if (string.Equals(nodeId, currentMaster, StringComparison.OrdinalIgnoreCase))
            {
                ProcessAudioBlock(frameCount);
            }
            buffer.Clear();
        }
    }

    private float[] GetOrCreateRenderPlcState(string nodeId, int channels)
    {
        if (_renderPlcStates.TryGetValue(nodeId, out var state) && state.Length >= channels)
        {
            return state;
        }

        var created = new float[Math.Max(channels, 8)];
        _renderPlcStates[nodeId] = created;
        return created;
    }

    public void SynchronizeStreamClients()
    {
        lock (_lock)
        {
            SynchronizeStreamClientsCore();
        }
    }

    private void SynchronizeStreamClientsCore()
    {
        if (_clientFactory == null || _graph == null) return;

        bool hasLinks = _graph.Links.Count > 0;
        bool allowUnlinkedSingleNodeTest = !hasLinks && _graph.Nodes.Count <= 2 && !_graph.Nodes.OfType<AudioMixerNode>().Any();

        var requiredCaptureNodes = _graph.Nodes
            .OfType<InputDeviceNode>()
            .Where(n => allowUnlinkedSingleNodeTest || _graph.GetOutgoingLinks(n.Id).Any())
            .ToList();

        var requiredRenderNodes = _graph.Nodes
            .OfType<OutputDeviceNode>()
            .Where(n => allowUnlinkedSingleNodeTest || _graph.GetIncomingLinks(n.Id).Any())
            .ToList();

        var requiredIds = new HashSet<string>(
            requiredCaptureNodes.Select(n => n.Id).Concat(requiredRenderNodes.Select(n => n.Id)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var (id, client) in _activeClients.ToList())
        {
            if (!requiredIds.Contains(id))
            {
                try { client.Stop(); } catch { }
                try { client.Dispose(); } catch { }
                _activeClients.TryRemove(id, out _);
                _renderPlcStates.TryRemove(id, out _);
                ClearNodeError(id);
            }
        }

        foreach (var node in requiredCaptureNodes)
        {
            try
            {
                if (_activeClients.TryGetValue(node.Id, out var existingClient))
                {
                    bool deviceChanged = !string.Equals(existingClient.Device.Id, node.DeviceId, StringComparison.OrdinalIgnoreCase);
                    bool formatChanged = !Equals(existingClient.Device.DefaultFormat, node.DeviceFormat) ||
                                         !Equals(existingClient.Config.TargetFormat, node.DeviceFormat) ||
                                         existingClient.Config.BufferFrameSize != node.StreamConfig.BufferFrameSize ||
                                         existingClient.Config.ExclusiveMode != node.StreamConfig.ExclusiveMode;

                    if (deviceChanged || formatChanged)
                    {
                        try { existingClient.Stop(); } catch { }
                        try { existingClient.Dispose(); } catch { }
                        _activeClients.TryRemove(node.Id, out _);
                    }
                }

                if (!_activeClients.TryGetValue(node.Id, out var client))
                {
                    var devInfo = new AudioDeviceInfo(node.DeviceId, node.Name, node.AdapterName, true, node.DeviceFormat, node.StreamConfig.ExclusiveMode);
                    client = _clientFactory(devInfo, node.StreamConfig);

                    string capturedNodeId = node.Id;
                    client.StreamErrorOccurred += (_, ex) => ReportNodeError(capturedNodeId, ex.Message);
                    client.DeviceInvalidated += (_, _) => ReportNodeError(capturedNodeId, "Устройство отключено или недоступно.");

                    _activeClients[node.Id] = client;
                }

                if (_isRunning && !client.IsRunning)
                {
                    string nodeId = node.Id;
                    client.Start((buf, frames, ch) => HandleCaptureCallback(nodeId, buf, frames, ch));
                    ClearNodeError(node.Id);
                }
            }
            catch (Exception ex)
            {
                ReportNodeError(node.Id, ex.Message);
            }
        }

        string? selectedMasterClockId = null;

        foreach (var node in requiredRenderNodes)
        {
            try
            {
                if (_activeClients.TryGetValue(node.Id, out var existingClient))
                {
                    bool deviceChanged = !string.Equals(existingClient.Device.Id, node.DeviceId, StringComparison.OrdinalIgnoreCase);
                    bool formatChanged = !Equals(existingClient.Device.DefaultFormat, node.DeviceFormat) ||
                                         !Equals(existingClient.Config.TargetFormat, node.DeviceFormat) ||
                                         existingClient.Config.BufferFrameSize != node.StreamConfig.BufferFrameSize ||
                                         existingClient.Config.ExclusiveMode != node.StreamConfig.ExclusiveMode;

                    if (deviceChanged || formatChanged)
                    {
                        try { existingClient.Stop(); } catch { }
                        try { existingClient.Dispose(); } catch { }
                        _activeClients.TryRemove(node.Id, out _);
                    }
                }

                if (!_activeClients.TryGetValue(node.Id, out var client))
                {
                    var devInfo = new AudioDeviceInfo(node.DeviceId, node.Name, node.AdapterName, false, node.DeviceFormat, node.StreamConfig.ExclusiveMode);
                    client = _clientFactory(devInfo, node.StreamConfig);

                    string capturedNodeId = node.Id;
                    client.StreamErrorOccurred += (_, ex) => ReportNodeError(capturedNodeId, ex.Message);
                    client.DeviceInvalidated += (_, _) => ReportNodeError(capturedNodeId, "Устройство отключено или недоступно.");

                    _activeClients[node.Id] = client;
                }

                if (_isRunning && !client.IsRunning)
                {
                    string nodeId = node.Id;
                    client.Start((buf, frames, ch) => HandleRenderCallback(nodeId, buf, frames, ch));
                    ClearNodeError(node.Id);
                }

                if (selectedMasterClockId == null && client.IsRunning)
                {
                    selectedMasterClockId = node.Id;
                }
            }
            catch (Exception ex)
            {
                ReportNodeError(node.Id, ex.Message);
            }
        }

        _masterClockNodeId = selectedMasterClockId ?? requiredRenderNodes.FirstOrDefault()?.Id;
    }
}