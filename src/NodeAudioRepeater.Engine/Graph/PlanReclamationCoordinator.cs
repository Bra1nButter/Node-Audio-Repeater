using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Coordinates lock-free RCU plan swapping and safe epoch-based deferred reclamation.
/// Guarantees that:
/// 1. The audio thread never blocks, stutters, or executes locks.
/// 2. Active plans are swapped atomically via a single Interlocked.Exchange pointer swap.
/// 3. Retired plans are safely disposed in the background only after the audio thread has exited the retired epoch.
/// </summary>
public sealed class PlanReclamationCoordinator : IDisposable
{
    private sealed record RetiredPlanEntry(GraphExecutionPlan Plan, long RetireEpoch, long RetireTimestamp);

    private readonly ConcurrentQueue<RetiredPlanEntry> _retiredQueue = new();
    private readonly Timer _reclamationTimer;

    private GraphExecutionPlan? _activePlan;
    private long _globalEpoch;
    private long _activeAudioEpoch = -1; // -1 represents quiescent state (audio thread outside execute)
    private bool _disposed;

    public GraphExecutionPlan? ActivePlan => Volatile.Read(ref _activePlan);
    public long CurrentEpoch => Volatile.Read(ref _globalEpoch);

    public PlanReclamationCoordinator()
    {
        // Background reclamation runs every 50ms (well past any 1-5ms audio buffer period)
        _reclamationTimer = new Timer(_ => CollectRetiredPlans(), null, 50, 50);
    }

    /// <summary>
    /// Swaps the active plan atomically.
    /// Called from the UI or compiler thread.
    /// </summary>
    public void SwapPlan(GraphExecutionPlan newPlan)
    {
        ArgumentNullException.ThrowIfNull(newPlan);
        ObjectDisposedException.ThrowIf(_disposed, this);

        long newEpoch = Interlocked.Increment(ref _globalEpoch);
        var oldPlan = Interlocked.Exchange(ref _activePlan, newPlan);

        if (oldPlan != null)
        {
            _retiredQueue.Enqueue(new RetiredPlanEntry(oldPlan, newEpoch, Stopwatch.GetTimestamp()));
        }
    }

    /// <summary>
    /// Executes the active plan block on the real-time audio thread.
    /// Zero heap allocations, zero locks, zero CAS loops, zero blocking.
    /// </summary>
    public void ExecuteAudioBlock(int frameCount, float deltaSeconds = 0.001f)
    {
        // 1. Mark active entry into current epoch
        Volatile.Write(ref _activeAudioEpoch, Volatile.Read(ref _globalEpoch));

        try
        {
            var plan = Volatile.Read(ref _activePlan);
            plan?.Execute(frameCount, deltaSeconds);
        }
        finally
        {
            // 2. Mark quiescent exit state
            Volatile.Write(ref _activeAudioEpoch, -1);
        }
    }

    /// <summary>
    /// Background reclamation task safely disposing plans once all audio threads have exited their epoch.
    /// </summary>
    public void CollectRetiredPlans()
    {
        if (_disposed) return;

        long currentAudioEpoch = Volatile.Read(ref _activeAudioEpoch);
        long now = Stopwatch.GetTimestamp();
        double gracePeriodSeconds = 0.050; // 50ms safety margin

        while (_retiredQueue.TryPeek(out var entry))
        {
            double elapsedSeconds = (double)(now - entry.RetireTimestamp) / Stopwatch.Frequency;

            // Reclamation condition:
            // 1. Audio thread is quiescent (-1) OR has advanced to a strictly higher epoch.
            // 2. Safety grace period has elapsed.
            bool isSafeToReclaim = (currentAudioEpoch == -1 || currentAudioEpoch > entry.RetireEpoch) &&
                                   (elapsedSeconds >= gracePeriodSeconds);

            if (isSafeToReclaim)
            {
                if (_retiredQueue.TryDequeue(out var retired))
                {
                    retired.Plan.Dispose();
                }
            }
            else
            {
                // Older entries must be freed before newer entries
                break;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _reclamationTimer.Dispose();

        while (_retiredQueue.TryDequeue(out var entry))
        {
            entry.Plan.Dispose();
        }

        var plan = Interlocked.Exchange(ref _activePlan, null);
        plan?.Dispose();
    }
}
