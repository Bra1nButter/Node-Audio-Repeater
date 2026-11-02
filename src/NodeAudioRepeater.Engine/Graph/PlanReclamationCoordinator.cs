using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Coordinates lock-free RCU plan swapping and safe epoch-based deferred reclamation.
/// </summary>
public sealed class PlanReclamationCoordinator : IDisposable
{
    private sealed record RetiredPlanEntry(GraphExecutionPlan Plan, long RetireEpoch, long RetireTimestamp);

    private readonly ConcurrentQueue<RetiredPlanEntry> _retiredQueue = new();
    private readonly Timer _reclamationTimer;

    private GraphExecutionPlan? _activePlan;
    private long _globalEpoch;
    private long _activeAudioEpoch = -1;
    private bool _disposed;

    public GraphExecutionPlan? ActivePlan => Volatile.Read(ref _activePlan);
    public long CurrentEpoch => Volatile.Read(ref _globalEpoch);

    public PlanReclamationCoordinator()
    {
        _reclamationTimer = new Timer(_ => CollectRetiredPlans(), null, 50, 50);
    }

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

    public void ExecuteAudioBlock(int frameCount, float deltaSeconds = 0.001f)
    {
        Volatile.Write(ref _activeAudioEpoch, Volatile.Read(ref _globalEpoch));

        try
        {
            var plan = Volatile.Read(ref _activePlan);
            plan?.Execute(frameCount, deltaSeconds);
        }
        finally
        {
            Volatile.Write(ref _activeAudioEpoch, -1);
        }
    }

    public void CollectRetiredPlans()
    {
        if (_disposed) return;

        long currentAudioEpoch = Volatile.Read(ref _activeAudioEpoch);
        long now = Stopwatch.GetTimestamp();
        double gracePeriodSeconds = 0.050;

        while (_retiredQueue.TryPeek(out var entry))
        {
            double elapsedSeconds = (double)(now - entry.RetireTimestamp) / Stopwatch.Frequency;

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