using System;
using System.Collections.Generic;
using System.Linq;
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
    private readonly AudioScratchBufferPool _pool;
    private readonly GraphExecutionContext _context;
    private readonly List<IDisposable> _ownedDisposables;
    private readonly IReadOnlyDictionary<string, IVolumeController> _volumeControllers;
    private readonly IReadOnlyDictionary<string, ISincResampler> _resamplers;
    private readonly IReadOnlyDictionary<string, LockFreeSpscRingBuffer<float>> _captureBuffers;
    private readonly IReadOnlyDictionary<string, LockFreeSpscRingBuffer<float>> _renderBuffers;
    private readonly IReadOnlyDictionary<string, VolumeStep> _nodeVolumeSteps;
    private readonly IReadOnlyDictionary<string, CaptureStep> _captureSteps;
    private readonly IReadOnlyDictionary<string, RenderOutputClockAdapter> _renderAdapters;
    private readonly LockFreeSpscRingBuffer<float>[] _allCaptureBuffers;
    private readonly LockFreeSpscRingBuffer<float>[] _allRenderBuffers;

    private bool _disposed;

    public long Generation { get; }
    public DateTimeOffset CompiledAt { get; }
    public int MaxFramesPerBuffer { get; }
    public int MasterSampleRate { get; }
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
        IReadOnlyDictionary<string, VolumeStep>? nodeVolumeSteps = null,
        IReadOnlyDictionary<string, CaptureStep>? captureSteps = null,
        int masterSampleRate = 48000,
        IReadOnlyDictionary<string, RenderOutputClockAdapter>? renderAdapters = null)
    {
        Generation = generation;
        CompiledAt = DateTimeOffset.UtcNow;
        MaxFramesPerBuffer = maxFramesPerBuffer;
        MasterSampleRate = masterSampleRate > 0 ? masterSampleRate : 48000;
        _steps = steps ?? throw new ArgumentNullException(nameof(steps));
        _pool = pool ?? throw new ArgumentNullException(nameof(pool));
        _context = new GraphExecutionContext(_pool);
        _volumeControllers = volumeControllers ?? new Dictionary<string, IVolumeController>();
        _resamplers = resamplers ?? new Dictionary<string, ISincResampler>();
        _captureBuffers = captureBuffers ?? new Dictionary<string, LockFreeSpscRingBuffer<float>>();
        _renderBuffers = renderBuffers ?? new Dictionary<string, LockFreeSpscRingBuffer<float>>();
        _ownedDisposables = ownedDisposables ?? [];
        _nodeVolumeSteps = nodeVolumeSteps ?? new Dictionary<string, VolumeStep>();
        _captureSteps = captureSteps ?? new Dictionary<string, CaptureStep>();
        _renderAdapters = renderAdapters ?? new Dictionary<string, RenderOutputClockAdapter>();
        _allCaptureBuffers = _captureBuffers.Values.ToArray();
        _allRenderBuffers = _renderBuffers.Values.ToArray();
    }

    public void Execute(int frameCount, float deltaSeconds = 0.001f)
    {
        if (_disposed) return;

        _context.FrameCount = frameCount;
        _context.DeltaTimeSeconds = deltaSeconds;
        _context.ResetSlotFrames();

        for (int i = 0; i < _steps.Length; i++)
        {
            _steps[i].Execute(_context);
        }

        _context.SampleTimeFrames += frameCount;
    }

    /// <summary>
    /// Pre-faults active audio ring buffers and scratch pool back into physical RAM on a background thread
    /// right after OS Working Set trimming, preventing page faults on WASAPI real-time audio threads.
    /// </summary>
    public void TouchHotAudioPages()
    {
        if (_disposed) return;

        try
        {
            _pool.TouchHotPages();

            for (int i = 0; i < _allCaptureBuffers.Length; i++)
            {
                _allCaptureBuffers[i].TouchHotPages();
            }

            for (int i = 0; i < _allRenderBuffers.Length; i++)
            {
                _allRenderBuffers[i].TouchHotPages();
            }
        }
        catch
        {
        }
    }

    public void NotifyCapturePacket(string nodeId, int frameCount)
    {
        if (_captureSteps.TryGetValue(nodeId, out var step))
        {
            step.NotifyCapturePacket(frameCount);
        }
    }

    public void SetCaptureHardwarePeriod(string nodeId, int periodFrames)
    {
        if (_captureSteps.TryGetValue(nodeId, out var step))
        {
            step.SetHardwarePeriodFrames(periodFrames);
        }
    }

    public void SetRenderHardwarePeriod(string nodeId, int periodFrames)
    {
        if (_renderAdapters.TryGetValue(nodeId, out var adapter))
        {
            adapter.SetHardwarePeriodFrames(periodFrames);
        }
    }

    public bool TryEscalateNodeJitterMarginMs(string nodeId, int extraMs)
    {
        bool changed = false;
        if (_captureSteps.TryGetValue(nodeId, out var cap))
        {
            changed |= cap.TrySetExtraJitterMarginMs(extraMs);
        }
        if (_renderAdapters.TryGetValue(nodeId, out var ren))
        {
            changed |= ren.TrySetExtraJitterMarginMs(extraMs);
        }
        return changed;
    }

    public void ResetNodeJitterMargin(string nodeId)
    {
        if (_captureSteps.TryGetValue(nodeId, out var cap))
        {
            cap.ResetExtraJitterMargin();
        }
        if (_renderAdapters.TryGetValue(nodeId, out var ren))
        {
            ren.ResetExtraJitterMargin();
        }
    }

    public RenderOutputClockAdapter? GetRenderAdapter(string nodeId) =>
        _renderAdapters.GetValueOrDefault(nodeId);

    public int GetRenderSampleRate(string nodeId) =>
        _renderAdapters.TryGetValue(nodeId, out var adapter) ? adapter.SampleRate : MasterSampleRate;

    public void GetTotalXrunCounts(out long underruns, out long overruns)
    {
        long u = 0;
        long o = 0;

        for (int i = 0; i < _allCaptureBuffers.Length; i++)
        {
            var buf = _allCaptureBuffers[i];
            u += buf.UnderrunCount;
            o += buf.OverrunCount;
        }

        for (int i = 0; i < _allRenderBuffers.Length; i++)
        {
            var buf = _allRenderBuffers[i];
            u += buf.UnderrunCount;
            o += buf.OverrunCount;
        }

        underruns = u;
        overruns = o;
    }

    public void ResetAllXrunCounters()
    {
        for (int i = 0; i < _allCaptureBuffers.Length; i++)
        {
            _allCaptureBuffers[i].ResetCounters();
        }
        for (int i = 0; i < _allRenderBuffers.Length; i++)
        {
            _allRenderBuffers[i].ResetCounters();
        }
    }

    public bool TrySetVolume(string entityId, float volume)
    {
        if (_volumeControllers.TryGetValue(entityId, out var controller))
        {
            controller.Gain = volume;
            return true;
        }
        return false;
    }

    public bool TrySetMute(string entityId, bool muted)
    {
        if (_volumeControllers.TryGetValue(entityId, out var controller))
        {
            controller.IsMuted = muted;
            return true;
        }
        return false;
    }

    public bool TrySetKeepAlive(string nodeId, bool enabled)
    {
        if (_nodeVolumeSteps.TryGetValue(nodeId, out var step))
        {
            step.EnableKeepAlive = enabled;
            return true;
        }
        return false;
    }

    public bool TryGetVolumeController(string entityId, out IVolumeController? controller) =>
        _volumeControllers.TryGetValue(entityId, out controller);

    public bool TryGetResampler(string entityId, out ISincResampler? resampler) =>
        _resamplers.TryGetValue(entityId, out resampler);

    public float GetNodePeakLevel(string nodeId) =>
        _nodeVolumeSteps.TryGetValue(nodeId, out var step) ? step.ConsumePeak() : 0f;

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