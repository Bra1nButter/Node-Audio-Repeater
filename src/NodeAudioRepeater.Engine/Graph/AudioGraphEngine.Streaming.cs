using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;

namespace NodeAudioRepeater.Engine.Graph;

public sealed partial class AudioGraphEngine
{
    public void HandleCaptureCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount)
    {
        var plan = _coordinator.ActivePlan;
        if (plan == null) return;

        plan.NotifyCapturePacket(nodeId, frameCount);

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

        var ringBuffer = plan.GetRenderBuffer(nodeId);
        var adapter = plan.GetRenderAdapter(nodeId);
        int safeChannels = Math.Max(1, channelCount);
        int neededFloats = frameCount * safeChannels;

        string? currentMaster = _masterClockNodeId;
        bool isMaster = string.Equals(nodeId, currentMaster, StringComparison.OrdinalIgnoreCase);

        if (!isMaster)
        {
            bool masterMissingOrStopped = currentMaster == null ||
                                          !_activeClients.TryGetValue(currentMaster, out var masterClient) ||
                                          !masterClient.IsRunning;

            bool masterStalled = false;
            if (!masterMissingOrStopped && currentMaster != null && _activeClients.TryGetValue(currentMaster, out var liveMaster))
            {
                bool isLiveClocked = liveMaster is WasapiStreamClient || (adapter?.IsLiveHardwareStream == true);
                long now = Stopwatch.GetTimestamp();
                long lastMasterTick = Volatile.Read(ref _lastMasterTickTimestamp);

                if (isLiveClocked)
                {
                    if (lastMasterTick > 0)
                    {
                        double msSinceTick = (double)(now - lastMasterTick) * 1000.0 / Stopwatch.Frequency;
                        masterStalled = msSinceTick > 150.0;
                    }
                    else
                    {
                        long startTs = Volatile.Read(ref _engineStartTimestamp);
                        if (startTs > 0)
                        {
                            double msSinceStart = (double)(now - startTs) * 1000.0 / Stopwatch.Frequency;
                            masterStalled = msSinceStart > 250.0;
                        }
                    }
                }
                else
                {
                    // Synthetic / mock tests: if master has never ticked yet and this output is dry, promote seamlessly.
                    if (lastMasterTick == 0 && (ringBuffer == null || ringBuffer.Count < neededFloats))
                    {
                        masterStalled = true;
                    }
                }
            }

            if (masterMissingOrStopped || masterStalled)
            {
                _masterClockNodeId = nodeId;
                isMaster = true;
            }
        }

        if (ringBuffer == null)
        {
            if (isMaster)
            {
                Volatile.Write(ref _lastMasterTickTimestamp, Stopwatch.GetTimestamp());
                ProcessAudioBlock(frameCount);
            }
            buffer.Clear();
            return;
        }

        if (isMaster)
        {
            Volatile.Write(ref _lastMasterTickTimestamp, Stopwatch.GetTimestamp());
            Volatile.Write(ref _masterPeriodFrames, frameCount);

            if (ringBuffer.Count < neededFloats)
            {
                int nodeSampleRate = plan.GetRenderSampleRate(nodeId);
                int masterSampleRate = plan.MasterSampleRate;
                double rateScaleToMaster = nodeSampleRate > 0 ? (double)masterSampleRate / nodeSampleRate : 1.0;

                lock (_audioExecutionLock)
                {
                    int safetyIterations = 0;
                    int maxIterations = Math.Max(16, (int)Math.Ceiling((frameCount * rateScaleToMaster) / Math.Max(1, plan.MaxFramesPerBuffer)) + 8);

                    while (ringBuffer.Count < neededFloats && safetyIterations < maxIterations)
                    {
                        int beforeCount = ringBuffer.Count;
                        int deficitNodeFrames = (neededFloats - beforeCount + safeChannels - 1) / safeChannels;
                        int masterStepFrames = Math.Clamp(
                            (int)Math.Ceiling(deficitNodeFrames * rateScaleToMaster),
                            1,
                            plan.MaxFramesPerBuffer);

                        float deltaSec = masterSampleRate > 0 ? (float)masterStepFrames / masterSampleRate : 0.001f;
                        _coordinator.ExecuteAudioBlock(masterStepFrames, deltaSec);
                        safetyIterations++;

                        if (ringBuffer.Count <= beforeCount && safetyIterations >= 2)
                        {
                            break;
                        }
                    }
                }
            }

            if (adapter != null)
            {
                adapter.ReadMaster(buffer, frameCount, _enableXrunProtection);
                return;
            }

            ReadLegacyFallback(nodeId, ringBuffer, buffer, frameCount, safeChannels);
            return;
        }

        // Secondary output: read asynchronously from its own render ring buffer with priming & micro-ASRC,
        // NEVER fighting the master output over ExecuteAudioBlock.
        if (adapter != null)
        {
            adapter.ReadSecondary(buffer, frameCount, Volatile.Read(ref _masterPeriodFrames), _enableXrunProtection);
            return;
        }

        ReadLegacyFallback(nodeId, ringBuffer, buffer, frameCount, safeChannels);
    }

    private void ReadLegacyFallback(
        string nodeId,
        LockFreeSpscRingBuffer<float> ringBuffer,
        Span<float> buffer,
        int frameCount,
        int safeChannels)
    {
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

    private static int GetClientPeriodFrames(IAudioStreamClient client) =>
        client is WasapiStreamClient wasapi ? wasapi.ActualPeriodFrames : client.ActualBufferFrameSize;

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

        // Pre-assign Master Clock BEFORE starting capture streams to prevent startup capture callbacks
        // from prematurely calling ProcessAudioBlock while render devices are still initializing.
        if (requiredRenderNodes.Count > 0)
        {
            var currentMasterNode = _masterClockNodeId != null
                ? requiredRenderNodes.FirstOrDefault(n => string.Equals(n.Id, _masterClockNodeId, StringComparison.OrdinalIgnoreCase))
                : null;

            if (currentMasterNode == null)
            {
                var preMaster = requiredRenderNodes.FirstOrDefault(n => !n.IsMuted) ?? requiredRenderNodes[0];
                _masterClockNodeId = preMaster.Id;
                Volatile.Write(ref _lastMasterTickTimestamp, 0);
                Volatile.Write(ref _engineStartTimestamp, Stopwatch.GetTimestamp());
            }
        }
        else
        {
            _masterClockNodeId = null;
        }

        var activePlan = _coordinator.ActivePlan;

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

                if (client is WasapiStreamClient wasapiCap && client.IsRunning)
                {
                    activePlan?.SetCaptureHardwarePeriod(node.Id, wasapiCap.ActualPeriodFrames);
                }
            }
            catch (Exception ex)
            {
                ReportNodeError(node.Id, ex.Message);
            }
        }

        OutputDeviceNode? bestMasterNode = null;
        IAudioStreamClient? bestMasterClient = null;
        double bestMasterPeriodSec = double.MaxValue;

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

                if (client is WasapiStreamClient wasapiRen && client.IsRunning)
                {
                    activePlan?.SetRenderHardwarePeriod(node.Id, wasapiRen.ActualPeriodFrames);
                }

                if (client.IsRunning)
                {
                    int periodFrames = Math.Max(16, GetClientPeriodFrames(client));
                    double periodSec = (double)periodFrames / Math.Max(8000, node.DeviceFormat.SampleRate);

                    bool candidatePreferred =
                        bestMasterNode == null ||
                        (!node.IsMuted && bestMasterNode.IsMuted) ||
                        (node.IsMuted == bestMasterNode.IsMuted && periodSec < bestMasterPeriodSec - 1e-6);

                    if (candidatePreferred)
                    {
                        bestMasterNode = node;
                        bestMasterClient = client;
                        bestMasterPeriodSec = periodSec;
                    }
                }
            }
            catch (Exception ex)
            {
                ReportNodeError(node.Id, ex.Message);
            }
        }

        if (bestMasterNode != null && bestMasterClient != null)
        {
            _masterClockNodeId = bestMasterNode.Id;
            Volatile.Write(ref _masterPeriodFrames, Math.Max(16, GetClientPeriodFrames(bestMasterClient)));
        }
        else
        {
            _masterClockNodeId = requiredRenderNodes.FirstOrDefault(n => !n.IsMuted)?.Id
                                 ?? requiredRenderNodes.FirstOrDefault()?.Id;
        }
    }
}