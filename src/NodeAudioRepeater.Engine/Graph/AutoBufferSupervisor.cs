using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Engine.Graph;

public sealed record AutoBufferEscalationAction(
    string NodeId,
    bool EscalatedCushion,
    bool EscalatedHardwareBuffer,
    int InitialBufferFrames,
    int PreviousBufferFrames,
    int NewBufferFrames,
    int ExtraCushionMs,
    string Reason);

/// <summary>
/// Closed-loop Variant-A runtime Auto-Buffer Supervisor.
/// Monitors per-node XRuns and WASAPI hardware discontinuities in a 5-second sliding window:
/// - Tier A (Zero-Click): expands adaptive ring-buffer jitter cushion (+3 -> +6 -> +10 ms) with 0 stream restarts;
/// - Tier B (Hardware Step-Up): steps up THAT node's hardware buffer size on persistent glitches with cooldown.
/// Holds the learned stable buffer until Stop/Start or explicit reset (never auto-steps down during playback).
/// </summary>
public sealed class AutoBufferSupervisor
{
    private static readonly int[] TierACushionStepsMs = [3, 6, 10];
    private static readonly TimeSpan StartupGracePeriod = TimeSpan.FromSeconds(2.0);
    private static readonly TimeSpan GlitchWindow = TimeSpan.FromSeconds(5.0);
    private static readonly TimeSpan TierACooldown = TimeSpan.FromSeconds(3.5);
    private static readonly TimeSpan TierBCooldown = TimeSpan.FromSeconds(12.0);

    private sealed class NodeMonitorState
    {
        public DateTimeOffset StartedAt;
        public DateTimeOffset LastAdjustmentAt = DateTimeOffset.MinValue;
        public long LastTotalGlitches;
        public int InitialBufferFrames;
        public int CurrentBufferFrames;
        public int TierAStepIndex;
        public int ExtraCushionMs;
        public bool IsAdjusted;
        public readonly Queue<DateTimeOffset> RecentGlitchTimes = new();
    }

    private readonly ConcurrentDictionary<string, NodeMonitorState> _states = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEnabled { get; set; } = true;

    public AutoBufferEscalationAction? EvaluateNode(
        string nodeId,
        bool isAutoMode,
        bool isMasterOutput,
        int currentBufferFrames,
        int sampleRate,
        AudioDevicePeriodCapabilities? capabilities,
        bool exclusiveMode,
        long totalGlitches,
        DateTimeOffset now)
    {
        if (!IsEnabled || !isAutoMode || string.IsNullOrWhiteSpace(nodeId))
        {
            return null;
        }

        var state = _states.GetOrAdd(nodeId, _ => new NodeMonitorState
        {
            StartedAt = now,
            LastTotalGlitches = Math.Max(0, totalGlitches),
            InitialBufferFrames = currentBufferFrames,
            CurrentBufferFrames = currentBufferFrames
        });

        state.CurrentBufferFrames = currentBufferFrames;

        if (totalGlitches < state.LastTotalGlitches)
        {
            // Counters were reset externally
            state.LastTotalGlitches = Math.Max(0, totalGlitches);
            state.RecentGlitchTimes.Clear();
            return null;
        }

        long delta = totalGlitches - state.LastTotalGlitches;
        state.LastTotalGlitches = totalGlitches;

        // Ignore startup stabilization grace period
        if ((now - state.StartedAt) < StartupGracePeriod)
        {
            return null;
        }

        if (delta > 0)
        {
            state.RecentGlitchTimes.Enqueue(now);
        }

        while (state.RecentGlitchTimes.Count > 0 && (now - state.RecentGlitchTimes.Peek()) > GlitchWindow)
        {
            state.RecentGlitchTimes.Dequeue();
        }

        int recentEvents = state.RecentGlitchTimes.Count;
        if (delta <= 0 || recentEvents < 2)
        {
            return null;
        }

        // Tier A: Zero-click dynamic ring cushion escalation for capture & secondary render endpoints
        if (!isMasterOutput && state.TierAStepIndex < TierACushionStepsMs.Length)
        {
            if ((now - state.LastAdjustmentAt) < TierACooldown)
            {
                return null;
            }

            int nextExtraMs = TierACushionStepsMs[state.TierAStepIndex++];
            state.ExtraCushionMs = nextExtraMs;
            state.LastAdjustmentAt = now;
            state.IsAdjusted = true;
            state.RecentGlitchTimes.Clear();

            return new AutoBufferEscalationAction(
                NodeId: nodeId,
                EscalatedCushion: true,
                EscalatedHardwareBuffer: false,
                InitialBufferFrames: state.InitialBufferFrames,
                PreviousBufferFrames: currentBufferFrames,
                NewBufferFrames: currentBufferFrames,
                ExtraCushionMs: nextExtraMs,
                Reason: $"Бесшовное расширение буфера-подушки (+{nextExtraMs} мс) из-за сбоев синхронизации");
        }

        // Tier B: Isolated hardware WASAPI buffer step-up when glitches persist
        if (recentEvents >= 3 || delta >= 4)
        {
            if ((now - state.LastAdjustmentAt) < TierBCooldown)
            {
                return null;
            }

            int nextFrames = AutoBufferPolicy.GetNextEscalationBufferSize(currentBufferFrames, sampleRate, capabilities, exclusiveMode);
            if (nextFrames <= currentBufferFrames)
            {
                return null;
            }

            int prevFrames = currentBufferFrames;
            state.CurrentBufferFrames = nextFrames;
            state.LastAdjustmentAt = now;
            state.IsAdjusted = true;
            state.RecentGlitchTimes.Clear();

            return new AutoBufferEscalationAction(
                NodeId: nodeId,
                EscalatedCushion: false,
                EscalatedHardwareBuffer: true,
                InitialBufferFrames: state.InitialBufferFrames,
                PreviousBufferFrames: prevFrames,
                NewBufferFrames: nextFrames,
                ExtraCushionMs: state.ExtraCushionMs,
                Reason: $"Автоувеличение буфера {prevFrames} -> {nextFrames} сэмплов из-за XRun");
        }

        return null;
    }

    public void ResetNode(string nodeId)
    {
        if (!string.IsNullOrWhiteSpace(nodeId))
        {
            _states.TryRemove(nodeId, out _);
        }
    }

    public void ResetAll() => _states.Clear();
}