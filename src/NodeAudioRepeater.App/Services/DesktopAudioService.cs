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
    private readonly ConcurrentDictionary<string, float> _nodePeakLevels = new(StringComparer.OrdinalIgnoreCase);

    private int _bufferFrameSize = 128;
    private int _sampleRate = 48000;
    private bool _disposed;

    public IAudioDeviceEnumerator DeviceEnumerator => _deviceEnumerator;
    public AudioGraphEngine Engine => _engine;
    public bool IsRunning => _engine.IsRunning;
    public int BufferFrameSize => _bufferFrameSize;

    public bool EnableXrunProtection
    {
        get => _engine.EnableXrunProtection;
        set => _engine.EnableXrunProtection = value;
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

    public void ResetNodeXrunCounters(string nodeId) => _engine.ResetNodeXrunCounters(nodeId);

    public void RestartNode(string nodeId) => _engine.RestartNode(nodeId);

    public void ApplyGraph(AudioRoutingGraphModel graph, int bufferFrameSize = 128)
    {
        ArgumentNullException.ThrowIfNull(graph);
        _bufferFrameSize = Math.Clamp(bufferFrameSize, 16, 4096);

        var masterOutput = graph.Nodes
            .OfType<OutputDeviceNode>()
            .FirstOrDefault(n => graph.GetIncomingLinks(n.Id).Any())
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

        _engine.Start();
    }

    public void Stop()
    {
        _engine.Stop();
        _nodePeakLevels.Clear();
    }

    public void ResetXrunCounters()
    {
        var plan = _engine.ActivePlan;
        if (plan != null && _engine.Graph != null)
        {
            foreach (var node in _engine.Graph.Nodes)
            {
                plan.GetCaptureBuffer(node.Id)?.ResetCounters();
                plan.GetRenderBuffer(node.Id)?.ResetCounters();
            }
        }
    }

    public EngineStats GetStats()
    {
        double latencyMs = _sampleRate > 0 ? ((double)_bufferFrameSize / _sampleRate) * 1000.0 : 2.66;
        int activeRoutes = _engine.Graph?.Links.Count ?? 0;

        long underruns = 0;
        long overruns = 0;

        var plan = _engine.ActivePlan;
        if (plan != null && _engine.Graph != null)
        {
            foreach (var node in _engine.Graph.Nodes)
            {
                var (nodeUnderruns, nodeOverruns) = _engine.GetNodeXrunCounts(node.Id);
                underruns += nodeUnderruns;
                overruns += nodeOverruns;
            }
        }

        return new EngineStats(
            IsRunning: _engine.IsRunning,
            BufferFrames: _bufferFrameSize,
            LatencyMs: Math.Round(latencyMs, 2),
            SampleRate: _sampleRate,
            ActiveRoutes: activeRoutes,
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
            // Fallback mock stream client if physical audio hardware is unavailable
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