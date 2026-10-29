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
/// Features chunked quantum execution and active overrun/underrun protection for 64/128-sample low-latency buffers.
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
    private bool _enableXrunProtection = true;
    private float _lastRenderSampleL;
    private float _lastRenderSampleR;
    private bool _disposed;

    public bool IsRunning => _isRunning;
    public int BufferFrameSize => _bufferFrameSize;
    public GraphExecutionPlan? ActivePlan => _coordinator.ActivePlan;
    public AudioRoutingGraphModel? Graph => _graph;
    public IReadOnlyDictionary<string, IAudioStreamClient> ActiveClients => _activeClients;

    public bool EnableXrunProtection
    {
        get => _enableXrunProtection;
        set
        {
            _enableXrunProtection = value;
            _compiler.EnableXrunProtection = value;
        }
    }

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
            _compiler.EnableXrunProtection = _enableXrunProtection;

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
    /// Automatically chunks blocks larger than MaxFramesPerBuffer to prevent scratch buffer overflow.
    /// </summary>
    public void ProcessAudioBlock(int frameCount, float deltaSeconds = 0.001f)
    {
        var plan = _coordinator.ActivePlan;
        int maxQuantum = plan?.MaxFramesPerBuffer ?? Math.Max(_bufferFrameSize * 4, 4096);
        int remaining = frameCount;
        while (remaining > 0)
        {
            int chunk = Math.Min(remaining, maxQuantum);
            _coordinator.ExecuteAudioBlock(chunk, deltaSeconds);
            remaining -= chunk;
        }
    }

    /// <summary>
    /// Callback attached to capture endpoints. Writes input frames into the capture ring buffer.
    /// Includes overrun protection when the buffer approaches saturation or when no render clock is active.
    /// Zero GC allocations.
    /// </summary>
    public void HandleCaptureCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount)
    {
        var plan = _coordinator.ActivePlan;
        if (plan == null) return;

        var ringBuffer = plan.GetCaptureBuffer(nodeId);
        if (ringBuffer == null) return;

        // Overrun protection: if capture buffer does not have enough free space for incoming block
        // (e.g., render device hasn't started pulling yet or clock skew accumulated), discard oldest frames
        // so the capture write succeeds cleanly without incrementing OverrunCount or dropping new audio.
        if (_enableXrunProtection)
        {
            int freeFloats = ringBuffer.Capacity - ringBuffer.Count;
            if (freeFloats < buffer.Length)
            {
                int targetDrain = Math.Max(buffer.Length * 2, ringBuffer.Capacity / 4);
                int alignedDrain = (targetDrain / Math.Max(1, channelCount)) * Math.Max(1, channelCount);
                ringBuffer.DiscardOldest(alignedDrain);
            }

            // If no master render clock node exists in the graph, execute the plan on capture clock so meters and mixers work
            if (_masterClockNodeId == null)
            {
                ringBuffer.Write(buffer);
                ProcessAudioBlock(frameCount);
                return;
            }
        }

        ringBuffer.Write(buffer);
    }

    /// <summary>
    /// Callback attached to render endpoints. Pulls frames from the render ring buffer.
    /// Executes graph in safe quantum chunks to support 64/128-frame configurations under any hardware period.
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

        if (_masterClockNodeId == null)
        {
            Interlocked.CompareExchange(ref _masterClockNodeId, nodeId, null);
        }

        var ringBuffer = plan.GetRenderBuffer(nodeId);

        if (string.Equals(nodeId, _masterClockNodeId, StringComparison.OrdinalIgnoreCase))
        {
            // Execute enough quantum blocks to satisfy the requested frameCount
            int maxQuantum = Math.Min(_bufferFrameSize > 0 ? _bufferFrameSize : 128, plan.MaxFramesPerBuffer);
            if (maxQuantum <= 0) maxQuantum = 128;

            int neededFloats = frameCount * channelCount;
            int safetyIterations = 0;
            int maxIterations = Math.Max(16, (frameCount / maxQuantum) + 4);

            if (ringBuffer != null)
            {
                // If ringBuffer doesn't yet have enough samples for this render callback, run quantum blocks
                while (ringBuffer.Count < neededFloats && safetyIterations < maxIterations)
                {
                    int deficitFrames = (neededFloats - ringBuffer.Count + channelCount - 1) / Math.Max(1, channelCount);
                    int stepFrames = Math.Clamp(deficitFrames, 1, plan.MaxFramesPerBuffer);
                    _coordinator.ExecuteAudioBlock(stepFrames);
                    safetyIterations++;
                    if (stepFrames >= deficitFrames) break;
                }
            }
            else
            {
                ProcessAudioBlock(frameCount);
            }
        }

        if (ringBuffer != null)
        {
            int read = ringBuffer.Read(buffer);
            if (read > 0 && channelCount >= 1)
            {
                int lastFrameIdx = ((read / channelCount) - 1) * channelCount;
                if (lastFrameIdx >= 0)
                {
                    _lastRenderSampleL = buffer[lastFrameIdx];
                    _lastRenderSampleR = channelCount > 1 ? buffer[lastFrameIdx + 1] : _lastRenderSampleL;
                }
            }

            if (read < buffer.Length)
            {
                if (_enableXrunProtection)
                {
                    // Smooth exponential fade-out on underrun tail to prevent audible clicks
                    int startFrame = read / Math.Max(1, channelCount);
                    for (int f = startFrame; f < frameCount; f++)
                    {
                        _lastRenderSampleL *= 0.85f;
                        _lastRenderSampleR *= 0.85f;
                        if (MathF.Abs(_lastRenderSampleL) < 1e-5f) _lastRenderSampleL = 0f;
                        if (MathF.Abs(_lastRenderSampleR) < 1e-5f) _lastRenderSampleR = 0f;

                        int baseIdx = f * channelCount;
                        for (int ch = 0; ch < channelCount; ch++)
                        {
                            buffer[baseIdx + ch] = (ch == 0) ? _lastRenderSampleL : (ch == 1 ? _lastRenderSampleR : 0f);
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
            buffer.Clear();
        }
    }

    /// <summary>
    /// Synchronizes running WASAPI stream clients with the active graph nodes.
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