using System.Linq;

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

    public void ResetNodeXrunCounters(string nodeId)
    {
        var plan = _coordinator.ActivePlan;
        if (plan == null || string.IsNullOrWhiteSpace(nodeId)) return;
        plan.GetCaptureBuffer(nodeId)?.ResetCounters();
        plan.GetRenderBuffer(nodeId)?.ResetCounters();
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