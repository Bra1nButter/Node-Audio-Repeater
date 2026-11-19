using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Orchestrates capture devices, execution plan processing, and render devices.
/// Split across partial files:
/// - AudioGraphEngine.cs (Core lifecycle & graph management)
/// - AudioGraphEngine.Streaming.cs (Single Master Clock scheduling, secondary render micro-ASRC, failover & WASAPI sync)
/// - AudioGraphEngine.Diagnostics.cs (Per-node errors, XRun counters & isolated node restart)
/// </summary>
public sealed partial class AudioGraphEngine : IDisposable
{
    private readonly object _lock = new();
    private readonly object _audioExecutionLock = new();
    private readonly PlanReclamationCoordinator _coordinator;
    private readonly RcuPlanCompiler _compiler;
    private readonly Func<AudioDeviceInfo, AudioStreamConfig, IAudioStreamClient>? _clientFactory;

    private readonly ConcurrentDictionary<string, IAudioStreamClient> _activeClients = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _nodeErrors = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, float[]> _renderPlcStates = new(StringComparer.OrdinalIgnoreCase);

    private AudioRoutingGraphModel? _graph;
    private int _bufferFrameSize = 128;
    private volatile string? _masterClockNodeId;
    private long _lastMasterTickTimestamp;
    private long _engineStartTimestamp;
    private int _masterPeriodFrames = 128;
    private volatile bool _isRunning;
    private bool _enableXrunProtection = true;
    private bool _disposed;

    public event EventHandler<(string NodeId, string? ErrorMessage)>? NodeErrorChanged;

    public bool IsRunning => _isRunning;
    public int BufferFrameSize => _bufferFrameSize;
    public string? MasterClockNodeId => _masterClockNodeId;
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

    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isRunning) return;

            if (_graph == null)
                throw new InvalidOperationException("Cannot start audio engine without a loaded graph.");

            ClearAllNodeErrors();

            if (_coordinator.ActivePlan == null)
            {
                var plan = _compiler.Compile(_graph, _bufferFrameSize, null);
                _coordinator.SwapPlan(plan);
            }

            Volatile.Write(ref _lastMasterTickTimestamp, 0);
            Volatile.Write(ref _engineStartTimestamp, Stopwatch.GetTimestamp());
            _isRunning = true;
            SynchronizeStreamClientsCore();
        }
    }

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

            Volatile.Write(ref _lastMasterTickTimestamp, 0);
            _renderPlcStates.Clear();
            ClearAllNodeErrors();
        }
    }

    public void SetVolume(string entityId, float volume)
    {
        _coordinator.ActivePlan?.TrySetVolume(entityId, volume);
        _graph?.SetVolume(entityId, volume);
    }

    public void SetMute(string entityId, bool muted)
    {
        _coordinator.ActivePlan?.TrySetMute(entityId, muted);
        _graph?.SetMute(entityId, muted);
    }

    public void ProcessAudioBlock(int frameCount, float deltaSeconds = 0.001f)
    {
        lock (_audioExecutionLock)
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
        _nodeErrors.Clear();
        _renderPlcStates.Clear();

        _coordinator.Dispose();
    }
}