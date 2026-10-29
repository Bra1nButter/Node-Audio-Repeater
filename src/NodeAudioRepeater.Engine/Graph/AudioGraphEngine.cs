using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Orchestrates capture devices, execution plan processing, and render devices.
/// Bridges physical/virtual WASAPI streaming endpoints with lock-free RCU execution plans.
/// </summary>
public sealed class AudioGraphEngine : IDisposable
{
    private readonly object _lock = new();
    private readonly PlanReclamationCoordinator _coordinator;
    private readonly RcuPlanCompiler _compiler;
    private readonly Func<AudioDeviceInfo, AudioStreamConfig, IAudioStreamClient>? _clientFactory;

    private readonly ConcurrentDictionary<string, IAudioStreamClient> _activeClients = new(StringComparer.OrdinalIgnoreCase);

    private AudioRoutingGraphModel? _graph;
    private int _bufferFrameSize = 128;
    private volatile string? _masterClockNodeId;
    private volatile bool _isRunning;
    private bool _disposed;

    public bool IsRunning => _isRunning;
    public int BufferFrameSize => _bufferFrameSize;
    public GraphExecutionPlan? ActivePlan => _coordinator.ActivePlan;
    public AudioRoutingGraphModel? Graph => _graph;
    public IReadOnlyDictionary<string, IAudioStreamClient> ActiveClients => _activeClients;

    public AudioGraphEngine(
        Func<AudioDeviceInfo, AudioStreamConfig, IAudioStreamClient>? clientFactory = null,
        PlanReclamationCoordinator? coordinator = null,
        RcuPlanCompiler? compiler = null)
    {
        _clientFactory = clientFactory;
        _coordinator = coordinator ?? new PlanReclamationCoordinator();
        _compiler = compiler ?? new RcuPlanCompiler();
    }

    public IAudioStreamClient? GetStreamClient(string nodeId) =>
        _activeClients.GetValueOrDefault(nodeId);

    public float GetNodePeakLevel(string nodeId) =>
        _coordinator.ActivePlan?.GetNodePeakLevel(nodeId) ?? 0f;

    /// <summary>
    /// Loads and compiles a new routing graph, dynamically swapping the active execution plan.
    /// Thread-safe and glitch-free during playback.
    /// </summary>
    public void SetGraph(AudioRoutingGraphModel graph, int bufferFrameSize = 128)
    {
        ArgumentNullException.ThrowIfNull(graph);
        lock (_lock)
        {
            _bufferFrameSize = bufferFrameSize > 0 ? bufferFrameSize : 128;
            _graph = graph;

            var newPlan = _compiler.Compile(_graph, _bufferFrameSize, _coordinator.ActivePlan);
            _coordinator.SwapPlan(newPlan);

            if (_isRunning)
            {
                SynchronizeStreamClientsCore();
            }
        }
    }

    /// <summary>
    /// Starts real-time audio routing.
    /// </summary>
    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isRunning) return;

            if (_graph == null)
                throw new InvalidOperationException("Cannot start audio engine without a loaded graph.");

            if (_coordinator.ActivePlan == null)
            {
                var plan = _compiler.Compile(_graph, _bufferFrameSize, null);
                _coordinator.SwapPlan(plan);
            }

            _isRunning = true;
            SynchronizeStreamClientsCore();
        }
    }

    /// <summary>
    /// Stops real-time audio routing.
    /// </summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (!_isRunning) return;
            _isRunning = false;

            foreach (var client in _activeClients.Values)
            {
                try { client.Stop(); } catch { }
            }
        }
    }

    /// <summary>
    /// Adjusts volume on an active node or link in real time.
    /// </summary>
    public void SetVolume(string entityId, float volume)
    {
        _coordinator.ActivePlan?.TrySetVolume(entityId, volume);
        _graph?.SetVolume(entityId, volume);
    }

    /// <summary>
    /// Adjusts mute state on an active node or link in real time.
    /// </summary>
    public void SetMute(string entityId, bool muted)
    {
        _coordinator.ActivePlan?.TrySetMute(entityId, muted);
        _graph?.SetMute(entityId, muted);
    }

    /// <summary>
    /// Manually triggers processing of an audio block (used in master-clock or test scenarios).
    /// </summary>
    public void ProcessAudioBlock(int frameCount, float deltaSeconds = 0.001f)
    {
        _coordinator.ExecuteAudioBlock(frameCount, deltaSeconds);
    }

    /// <summary>
    /// Callback attached to capture endpoints. Writes input frames into the capture ring buffer.
    /// Zero GC allocations.
    /// </summary>
    public void HandleCaptureCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount)
    {
        var plan = _coordinator.ActivePlan;
        if (plan == null) return;

        var ringBuffer = plan.GetCaptureBuffer(nodeId);
        ringBuffer?.Write(buffer);
    }

    /// <summary>
    /// Callback attached to render endpoints. Pulls frames from the render ring buffer.
    /// Zero GC allocations.
    /// </summary>
    public void HandleRenderCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount)
    {
        var plan = _coordinator.ActivePlan;
        if (plan == null)
        {
            buffer.Clear();
            return;
        }

        // If no master clock node has been designated yet, the first render node claiming it becomes master
        if (_masterClockNodeId == null)
        {
            Interlocked.CompareExchange(ref _masterClockNodeId, nodeId, null);
        }

        // Trigger master graph processing ONLY if this render node drives the clock
        if (string.Equals(nodeId, _masterClockNodeId, StringComparison.OrdinalIgnoreCase))
        {
            _coordinator.ExecuteAudioBlock(frameCount);
        }

        var ringBuffer = plan.GetRenderBuffer(nodeId);
        if (ringBuffer != null)
        {
            int read = ringBuffer.Read(buffer);
            if (read < buffer.Length)
            {
                buffer.Slice(read).Clear(); // Silence pad on underrun
            }
        }
        else
        {
            buffer.Clear();
        }
    }

    /// <summary>
    /// Synchronizes running WASAPI stream clients with the active graph nodes.
    /// Detects DeviceId, DeviceFormat, or StreamConfig changes on existing nodes and recreates
    /// mismatched stream clients dynamically without stopping unrelated routes.
    /// </summary>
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

        var requiredCaptureNodes = _graph.Nodes.OfType<InputDeviceNode>().ToList();
        var requiredRenderNodes = _graph.Nodes.OfType<OutputDeviceNode>().ToList();

        _masterClockNodeId = requiredRenderNodes.FirstOrDefault()?.Id;

        var requiredIds = new HashSet<string>(
            requiredCaptureNodes.Select(n => n.Id).Concat(requiredRenderNodes.Select(n => n.Id)),
            StringComparer.OrdinalIgnoreCase);

        // Stop and remove obsolete clients for deleted nodes
        foreach (var (id, client) in _activeClients.ToList())
        {
            if (!requiredIds.Contains(id))
            {
                try { client.Stop(); } catch { }
                try { client.Dispose(); } catch { }
                _activeClients.TryRemove(id, out _);
            }
        }

        // Synchronize capture clients
        foreach (var node in requiredCaptureNodes)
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
                _activeClients[node.Id] = client;
            }

            if (_isRunning && !client.IsRunning)
            {
                string nodeId = node.Id;
                client.Start((buf, frames, ch) => HandleCaptureCallback(nodeId, buf, frames, ch));
            }
        }

        // Synchronize render clients
        foreach (var node in requiredRenderNodes)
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
                _activeClients[node.Id] = client;
            }

            if (_isRunning && !client.IsRunning)
            {
                string nodeId = node.Id;
                client.Start((buf, frames, ch) => HandleRenderCallback(nodeId, buf, frames, ch));
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();

        foreach (var client in _activeClients.Values)
        {
            try { client.Dispose(); } catch { }
        }
        _activeClients.Clear();

        _coordinator.Dispose();
    }
}