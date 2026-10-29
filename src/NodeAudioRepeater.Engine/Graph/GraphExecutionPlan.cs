using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Engine.Graph.Steps;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Immutable, compiled real-time execution plan.
/// Executes sequentially on the audio thread with strictly ZERO locks, ZERO heap allocations,
/// and ZERO synchronization primitives.
/// </summary>
public sealed class GraphExecutionPlan : IDisposable
{
    private readonly IGraphExecutionStep[] _steps;
    private readonly GraphExecutionContext _context;
    private readonly List<IDisposable> _ownedDisposables;
    private readonly IReadOnlyDictionary<string, IVolumeController> _volumeControllers;
    private readonly IReadOnlyDictionary<string, ISincResampler> _resamplers;
    private readonly IReadOnlyDictionary<string, LockFreeSpscRingBuffer<float>> _captureBuffers;
    private readonly IReadOnlyDictionary<string, LockFreeSpscRingBuffer<float>> _renderBuffers;
    private readonly IReadOnlyDictionary<string, VolumeStep> _nodeVolumeSteps;

    private bool _disposed;

    public long Generation { get; }
    public DateTimeOffset CompiledAt { get; }
    public int MaxFramesPerBuffer { get; }
    public IReadOnlyList<IGraphExecutionStep> Steps => _steps;

    public GraphExecutionPlan(
        long generation,
        int maxFramesPerBuffer,
        IGraphExecutionStep[] steps,
        AudioScratchBufferPool pool,
        IReadOnlyDictionary<string, IVolumeController> volumeControllers,
        IReadOnlyDictionary<string, LockFreeSpscRingBuffer<float>> captureBuffers,
        IReadOnlyDictionary<string, LockFreeSpscRingBuffer<float>> renderBuffers,
        List<IDisposable> ownedDisposables,
        IReadOnlyDictionary<string, ISincResampler>? resamplers = null,
        IReadOnlyDictionary<string, VolumeStep>? nodeVolumeSteps = null)
    {
        Generation = generation;
        CompiledAt = DateTimeOffset.UtcNow;
        MaxFramesPerBuffer = maxFramesPerBuffer;
        _steps = steps ?? throw new ArgumentNullException(nameof(steps));
        _context = new GraphExecutionContext(pool ?? throw new ArgumentNullException(nameof(pool)));
        _volumeControllers = volumeControllers ?? new Dictionary<string, IVolumeController>();
        _resamplers = resamplers ?? new Dictionary<string, ISincResampler>();
        _captureBuffers = captureBuffers ?? new Dictionary<string, LockFreeSpscRingBuffer<float>>();
        _renderBuffers = renderBuffers ?? new Dictionary<string, LockFreeSpscRingBuffer<float>>();
        _ownedDisposables = ownedDisposables ?? [];
        _nodeVolumeSteps = nodeVolumeSteps ?? new Dictionary<string, VolumeStep>();
    }

    /// <summary>
    /// Executes the entire pipeline block sequentially.
    /// MUST be called ONLY by the designated audio processing thread.
    /// Strictly zero heap allocations, zero locks, zero blocking.
    /// </summary>
    public void Execute(int frameCount, float deltaSeconds = 0.001f)
    {
        if (_disposed) return;

        _context.FrameCount = frameCount;
        _context.DeltaTimeSeconds = deltaSeconds;

        for (int i = 0; i < _steps.Length; i++)
        {
            _steps[i].Execute(_context);
        }

        _context.SampleTimeFrames += frameCount;
    }

    /// <summary>
    /// Adjusts volume on an active controller in real time without recompiling the plan.
    /// </summary>
    public bool TrySetVolume(string entityId, float volume)
    {
        if (_volumeControllers.TryGetValue(entityId, out var controller))
        {
            controller.Gain = volume;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Adjusts mute state on an active controller in real time without recompiling the plan.
    /// </summary>
    public bool TrySetMute(string entityId, bool muted)
    {
        if (_volumeControllers.TryGetValue(entityId, out var controller))
        {
            controller.IsMuted = muted;
            return true;
        }
        return false;
    }

    public bool TryGetVolumeController(string entityId, out IVolumeController? controller) =>
        _volumeControllers.TryGetValue(entityId, out controller);

    public bool TryGetResampler(string entityId, out ISincResampler? resampler) =>
        _resamplers.TryGetValue(entityId, out resampler);

    public float GetNodePeakLevel(string nodeId) =>
        _nodeVolumeSteps.TryGetValue(nodeId, out var step) ? step.LastPeak : 0f;

    public LockFreeSpscRingBuffer<float>? GetCaptureBuffer(string nodeId) =>
        _captureBuffers.GetValueOrDefault(nodeId);

    public LockFreeSpscRingBuffer<float>? GetRenderBuffer(string nodeId) =>
        _renderBuffers.GetValueOrDefault(nodeId);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var item in _ownedDisposables)
        {
            try { item.Dispose(); } catch { }
        }
        _ownedDisposables.Clear();
    }
}