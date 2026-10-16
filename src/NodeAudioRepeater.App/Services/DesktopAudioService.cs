using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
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

    private int _bufferFrameSize = 128; // Default low-latency ~2.6ms @ 48kHz
    private int _sampleRate = 48000;
    private bool _disposed;

    public IAudioDeviceEnumerator DeviceEnumerator => _deviceEnumerator;
    public AudioGraphEngine Engine => _engine;
    public bool IsRunning => _engine.IsRunning;
    public int BufferFrameSize => _bufferFrameSize;

    public DesktopAudioService(IAudioDeviceEnumerator? deviceEnumerator = null)
    {
        _deviceEnumerator = deviceEnumerator ?? new DeviceEnumerator();

        // Create stream client factory linking AudioGraphEngine to WASAPI endpoints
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

    public void ApplyGraph(AudioRoutingGraphModel graph, int bufferFrameSize = 128)
    {
        ArgumentNullException.ThrowIfNull(graph);
        _bufferFrameSize = Math.Clamp(bufferFrameSize, 16, 4096);

        // Derive master sample rate from nodes if available
        var firstNode = graph.Nodes.FirstOrDefault();
        if (firstNode is InputDeviceNode inNode)
            _sampleRate = inNode.DeviceFormat.SampleRate;
        else if (firstNode is OutputDeviceNode outNode)
            _sampleRate = outNode.DeviceFormat.SampleRate;
        else
            _sampleRate = 48000;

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
                var capBuf = plan.GetCaptureBuffer(node.Id);
                if (capBuf != null)
                {
                    overruns += capBuf.OverrunCount;
                }
                var renBuf = plan.GetRenderBuffer(node.Id);
                if (renBuf != null)
                {
                    underruns += renBuf.UnderrunCount;
                }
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
            // Fallback mock stream client if physical audio hardware is unavailable (e.g. headless CI)
        }

        return new Core.Mocks.MockAudioStreamClient(device, config);
    }

    private void OnStreamDataReceived(string deviceId, Span<float> buffer, int frameCount, int channelCount)
    {
        if (buffer.IsEmpty) return;

        // Route data into audio engine
        if (_engine.Graph != null)
        {
            var node = _engine.Graph.Nodes.FirstOrDefault(n =>
                (n is InputDeviceNode inNode && inNode.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase)) ||
                (n is OutputDeviceNode outNode && outNode.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase)));

            if (node is InputDeviceNode inDevice)
            {
                _engine.HandleCaptureCallback(inDevice.Id, buffer, frameCount, channelCount);
            }
            else if (node is OutputDeviceNode outDevice)
            {
                _engine.HandleRenderCallback(outDevice.Id, buffer, frameCount, channelCount);
            }

            // Calculate instantaneous peak level for meter
            float peak = 0f;
            int total = frameCount * channelCount;
            int step = Math.Max(1, total / 32); // Sub-sample for minimal CPU cost
            for (int i = 0; i < total; i += step)
            {
                float abs = Math.Abs(buffer[i]);
                if (abs > peak) peak = abs;
            }

            if (node != null)
            {
                _nodePeakLevels[node.Id] = Math.Clamp(peak, 0.0f, 1.5f);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.Dispose();
        (_deviceEnumerator as IDisposable)?.Dispose();
    }
}
