using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime;
using System.Threading;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Orchestrates capture devices, execution plan processing, and render devices.
/// Enables GCLatencyMode.SustainedLowLatency while running so WPF UI activity (such as opening/closing tray windows)
/// never triggers blocking Gen2 Stop-The-World GC freezes on real-time WASAPI threads.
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
    private bool _hasSavedGcMode;
    private GCLatencyMode _savedGcLatencyMode = GCLatencyMode.Interactive;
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

    public void TouchHotAudioPages()
    {
        try
        {
            _coordinator.ActivePlan?.TouchHotAudioPages();
            foreach (var client in _activeClients.Values)
            {
                if (client is WasapiStreamClient wasapi)
                {
                    wasapi.TouchHotPages();
                }
            }
        }
        catch
        {
        }
    }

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

            EnterSustainedLowLatencyGc();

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

            RestoreGcLatencyMode();

            Volatile.Write(ref _lastMasterTickTimestamp, 0);
            _renderPlcStates.Clear();
            ClearAllNodeErrors();
        }
    }

    private void EnterSustainedLowLatencyGc()
    {
        try
        {
            if (!_hasSavedGcMode)
            {
                _savedGcLatencyMode = GCSettings.LatencyMode;
                _hasSavedGcMode = true;
            }
            if (GCSettings.LatencyMode != GCLatencyMode.SustainedLowLatency)
            {
                GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
            }
        }
        catch
        {
        }
    }

    private void RestoreGcLatencyMode()
    {
        try
        {
            if (_hasSavedGcMode)
            {
                GCSettings.LatencyMode = _savedGcLatencyMode;
                _hasSavedGcMode = false;
            }
        }
        catch
        {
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
        RestoreGcLatencyMode();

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