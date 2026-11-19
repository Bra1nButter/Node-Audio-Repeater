using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph;
using NodeAudioRepeater.Engine.Wasapi;

namespace NodeAudioRepeater.App.Services;

public sealed record EngineStats(
    bool IsRunning,
    int BufferFrames,
    double LatencyMs,
    int SampleRate,
    int ActiveRoutes,
    long Underruns,
    long Overruns);

public sealed class DesktopAudioService : IDisposable
{
    private readonly IAudioDeviceEnumerator _deviceEnumerator;
    private readonly AudioGraphEngine _engine;
    private readonly AutoBufferSupervisor _autoBufferSupervisor = new();
    private readonly ConcurrentDictionary<string, float> _nodePeakLevels = new(StringComparer.OrdinalIgnoreCase);

    private int _bufferFrameSize = 128;
    private int _sampleRate = 48000;
    private int _activeRoutesCount;
    private bool _disposed;

    public IAudioDeviceEnumerator DeviceEnumerator => _deviceEnumerator;
    public AudioGraphEngine Engine => _engine;
    public AutoBufferSupervisor AutoBufferSupervisor => _autoBufferSupervisor;
    public bool IsRunning => _engine.IsRunning;
    public int BufferFrameSize => _bufferFrameSize;
    public string? MasterClockNodeId => _engine.MasterClockNodeId;

    public bool EnableXrunProtection
    {
        get => _engine.EnableXrunProtection;
        set => _engine.EnableXrunProtection = value;
    }

    public bool EnableRuntimeAutoBufferAdjustment
    {
        get => _autoBufferSupervisor.IsEnabled;
        set => _autoBufferSupervisor.IsEnabled = value;
    }

    public DesktopAudioService(IAudioDeviceEnumerator? deviceEnumerator = null)
    {
        _deviceEnumerator = deviceEnumerator ?? new DeviceEnumerator();

        _engine = new AudioGraphEngine(
            clientFactory: CreateStreamClient,
            coordinator: new PlanReclamationCoordinator(),
            compiler: new RcuPlanCompiler());
    }

    public List<AudioDeviceInfo> GetCaptureDevices()
    {
        try
        {
            return _deviceEnumerator.GetActiveDevices(capture: true).ToList();
        }
        catch
        {
            return [];
        }
    }

    public List<AudioDeviceInfo> GetRenderDevices()
    {
        try
        {
            return _deviceEnumerator.GetActiveDevices(capture: false).ToList();
        }
        catch
        {
            return [];
        }
    }

    public string? GetNodeError(string nodeId) => _engine.GetNodeError(nodeId);

    public bool HasNodeError(string nodeId) => _engine.HasNodeError(nodeId);

    public void ReportNodeError(string nodeId, string errorMessage) => _engine.ReportNodeError(nodeId, errorMessage);

    public void ClearNodeError(string nodeId) => _engine.ClearNodeError(nodeId);

    public void ClearAllNodeErrors() => _engine.ClearAllNodeErrors();

    public (long Underruns, long Overruns) GetNodeXrunCounts(string nodeId) => _engine.GetNodeXrunCounts(nodeId);

    public long GetNodeHardwareGlitchCount(string nodeId) => _engine.GetNodeHardwareGlitchCount(nodeId);

    public int GetNodeActualPeriodFrames(string nodeId) => _engine.GetNodeActualPeriodFrames(nodeId);

    public bool TrySetNodeJitterMarginMs(string nodeId, int extraMs) =>
        _engine.ActivePlan?.TryEscalateNodeJitterMarginMs(nodeId, extraMs) ?? false;

    public bool TryEscalateNodeJitterMarginMs(string nodeId, int extraMs) =>
        TrySetNodeJitterMarginMs(nodeId, extraMs);

    public void SeedNodeAutoBufferState(string nodeId, int baselineFrames, int learnedFrames, int learnedExtraCushionMs, DateTimeOffset now)
    {
        _autoBufferSupervisor.SeedLearnedState(nodeId, baselineFrames, learnedFrames, learnedExtraCushionMs, now);
        if (learnedExtraCushionMs > 0)
        {
            TrySetNodeJitterMarginMs(nodeId, learnedExtraCushionMs);
        }
    }

    public bool ReconfigureNodeBuffer(string nodeId, int newBufferFrameSize) =>
        _engine.ReconfigureNodeBuffer(nodeId, newBufferFrameSize);

    public void ResetNodeAutoBufferTuning(string nodeId)
    {
        _autoBufferSupervisor.ResetNode(nodeId);
        _engine.ActivePlan?.ResetNodeJitterMargin(nodeId);
    }

    public void ResetAllAutoBufferTuning() => _autoBufferSupervisor.ResetAll();

    public void TouchHotAudioPages() => _engine.ActivePlan?.TouchHotAudioPages();

    public void ResetNodeXrunCounters(string nodeId) => _engine.ResetNodeXrunCounters(nodeId);

    public void RestartNode(string nodeId)
    {
        _autoBufferSupervisor.ResetNode(nodeId);
        _engine.RestartNode(nodeId);
    }

    public void ApplyGraph(AudioRoutingGraphModel graph, int bufferFrameSize = 128)
    {
        ArgumentNullException.ThrowIfNull(graph);
        _bufferFrameSize = Math.Clamp(bufferFrameSize, 16, 4096);
        _activeRoutesCount = graph.Links.Count;

        var masterOutput = graph.Nodes
            .OfType<OutputDeviceNode>()
            .FirstOrDefault(n => !n.IsMuted && graph.GetIncomingLinks(n.Id).Any())
            ?? graph.Nodes.OfType<OutputDeviceNode>().FirstOrDefault(n => graph.GetIncomingLinks(n.Id).Any())
            ?? graph.Nodes.OfType<OutputDeviceNode>().FirstOrDefault();

        if (masterOutput != null)
        {
            _sampleRate = masterOutput.DeviceFormat.SampleRate;
        }
        else if (graph.Nodes.OfType<InputDeviceNode>().FirstOrDefault() is { } inNode)
        {
            _sampleRate = inNode.DeviceFormat.SampleRate;
        }
        else
        {
            _sampleRate = 48000;
        }

        _engine.SetGraph(graph, _bufferFrameSize);
    }

    public void Start()
    {
        if (_engine.Graph == null)
            throw new InvalidOperationException("No routing graph has been configured.");

        _autoBufferSupervisor.ResetAll();
        _engine.Start();
    }

    public void Stop()
    {
        _engine.Stop();
        _autoBufferSupervisor.ResetAll();
        _nodePeakLevels.Clear();
    }

    public void ResetXrunCounters()
    {
        _engine.ActivePlan?.ResetAllXrunCounters();
        foreach (var client in _engine.ActiveClients.Values)
        {
            if (client is WasapiStreamClient wasapi)
            {
                wasapi.ResetHardwareDiscontinuityCount();
            }
        }
    }

    public EngineStats GetStats()
    {
        double latencyMs = _sampleRate > 0 ? ((double)_bufferFrameSize / _sampleRate) * 1000.0 : 2.66;

        long underruns = 0;
        long overruns = 0;
        var plan = _engine.ActivePlan;
        plan?.GetTotalXrunCounts(out underruns, out overruns);

        return new EngineStats(
            IsRunning: _engine.IsRunning,
            BufferFrames: _bufferFrameSize,
            LatencyMs: Math.Round(latencyMs, 2),
            SampleRate: _sampleRate,
            ActiveRoutes: _activeRoutesCount,
            Underruns: underruns,
            Overruns: overruns);
    }

    public float GetPeakLevel(string nodeId)
    {
        float planPeak = _engine.GetNodePeakLevel(nodeId);
        if (planPeak > 0f)
            return planPeak;

        return _nodePeakLevels.GetValueOrDefault(nodeId, 0.0f);
    }

    private IAudioStreamClient CreateStreamClient(AudioDeviceInfo device, AudioStreamConfig config)
    {
        try
        {
            if (_deviceEnumerator is DeviceEnumerator devEnum)
            {
                var mmDevice = devEnum.GetMMDevice(device.Id);
                return new WasapiStreamClient(mmDevice, device, config);
            }
        }
        catch
        {
        }

        return new Core.Mocks.MockAudioStreamClient(device, config);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.Dispose();
        (_deviceEnumerator as IDisposable)?.Dispose();
    }
}