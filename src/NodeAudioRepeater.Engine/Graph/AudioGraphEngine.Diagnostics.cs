using System;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;

namespace NodeAudioRepeater.Engine.Graph;

public sealed partial class AudioGraphEngine
{
    public string? GetNodeError(string nodeId) =>
        _nodeErrors.TryGetValue(nodeId, out var err) ? err : null;

    public bool HasNodeError(string nodeId) =>
        _nodeErrors.ContainsKey(nodeId);

    public void ReportNodeError(string nodeId, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return;
        string msg = string.IsNullOrWhiteSpace(errorMessage) ? "Ошибка аудиоузла" : errorMessage;
        _nodeErrors[nodeId] = msg;
        NodeErrorChanged?.Invoke(this, (nodeId, msg));
    }

    public void ClearNodeError(string nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return;
        if (_nodeErrors.TryRemove(nodeId, out _))
        {
            NodeErrorChanged?.Invoke(this, (nodeId, null));
        }
    }

    public void ClearAllNodeErrors()
    {
        foreach (var key in _nodeErrors.Keys.ToList())
        {
            ClearNodeError(key);
        }
    }

    public (long Underruns, long Overruns) GetNodeXrunCounts(string nodeId)
    {
        var plan = _coordinator.ActivePlan;
        if (plan == null || string.IsNullOrWhiteSpace(nodeId))
            return (0, 0);

        long underruns = 0;
        long overruns = 0;

        var capBuf = plan.GetCaptureBuffer(nodeId);
        if (capBuf != null)
        {
            underruns += capBuf.UnderrunCount;
            overruns += capBuf.OverrunCount;
        }

        var renBuf = plan.GetRenderBuffer(nodeId);
        if (renBuf != null)
        {
            underruns += renBuf.UnderrunCount;
            overruns += renBuf.OverrunCount;
        }

        return (underruns, overruns);
    }

    public long GetNodeHardwareGlitchCount(string nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return 0;
        if (_activeClients.TryGetValue(nodeId, out var client) && client is WasapiStreamClient wasapi)
        {
            return wasapi.HardwareDiscontinuityCount;
        }
        return 0;
    }

    public int GetNodeActualPeriodFrames(string nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return 0;
        if (_activeClients.TryGetValue(nodeId, out var client))
        {
            return client is WasapiStreamClient wasapi ? wasapi.ActualPeriodFrames : client.ActualBufferFrameSize;
        }
        return 0;
    }

    public void ResetNodeXrunCounters(string nodeId)
    {
        var plan = _coordinator.ActivePlan;
        if (plan == null || string.IsNullOrWhiteSpace(nodeId)) return;
        plan.GetCaptureBuffer(nodeId)?.ResetCounters();
        plan.GetRenderBuffer(nodeId)?.ResetCounters();
        if (_activeClients.TryGetValue(nodeId, out var client) && client is WasapiStreamClient wasapi)
        {
            wasapi.ResetHardwareDiscontinuityCount();
        }
    }

    /// <summary>
    /// Isolated single-node hardware buffer reconfiguration (used by Tier B AutoBufferSupervisor).
    /// Restarts ONLY the target node while keeping all other active audio streams untouched.
    /// </summary>
    public bool ReconfigureNodeBuffer(string nodeId, int newBufferFrameSize)
    {
        if (string.IsNullOrWhiteSpace(nodeId) || _graph == null) return false;
        int safeBuf = Math.Clamp(newBufferFrameSize, 16, 8192);

        lock (_lock)
        {
            var node = _graph.GetNode(nodeId);
            if (node == null) return false;

            if (node is InputDeviceNode inNode)
            {
                inNode.StreamConfig = new AudioStreamConfig(
                    safeBuf,
                    inNode.StreamConfig.ExclusiveMode,
                    inNode.DeviceFormat.SampleRate,
                    inNode.DeviceFormat.BitDepth,
                    inNode.DeviceFormat.Channels);
            }
            else if (node is OutputDeviceNode outNode)
            {
                outNode.StreamConfig = new AudioStreamConfig(
                    safeBuf,
                    outNode.StreamConfig.ExclusiveMode,
                    outNode.DeviceFormat.SampleRate,
                    outNode.DeviceFormat.BitDepth,
                    outNode.DeviceFormat.Channels);
            }
            else
            {
                return false;
            }

            var currentPlan = _coordinator.ActivePlan;
            if (currentPlan == null || safeBuf * 2 > currentPlan.MaxFramesPerBuffer)
            {
                _compiler.EnableXrunProtection = _enableXrunProtection;
                var updatedPlan = _compiler.Compile(_graph, Math.Max(_bufferFrameSize, safeBuf), currentPlan);
                _coordinator.SwapPlan(updatedPlan);
            }

            if (_isRunning)
            {
                SynchronizeStreamClientsCore();
            }

            return true;
        }
    }

    public void RestartNode(string nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return;

        lock (_lock)
        {
            ClearNodeError(nodeId);
            ResetNodeXrunCounters(nodeId);
            _renderPlcStates.TryRemove(nodeId, out _);

            var plan = _coordinator.ActivePlan;
            plan?.GetCaptureBuffer(nodeId)?.Reset();
            plan?.GetRenderBuffer(nodeId)?.Reset();
            plan?.GetRenderAdapter(nodeId)?.Reset();
            plan?.ResetNodeJitterMargin(nodeId);

            if (_activeClients.TryRemove(nodeId, out var client))
            {
                try { client.Stop(); } catch { }
                try { client.Dispose(); } catch { }
            }

            if (_isRunning)
            {
                SynchronizeStreamClientsCore();
            }
        }
    }
}