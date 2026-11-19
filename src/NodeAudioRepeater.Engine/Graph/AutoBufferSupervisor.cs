using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Engine.Graph;

public sealed record AutoBufferEscalationAction(
    string NodeId,
    bool EscalatedCushion,
    bool RelaxedCushion,
    bool EscalatedHardwareBuffer,
    int InitialBufferFrames,
    int PreviousBufferFrames,
    int NewBufferFrames,
    int ExtraCushionMs,
    string Reason);

/// <summary>
/// Closed-loop runtime Auto-Buffer Supervisor:
/// - Tier A (Zero-Click): expands adaptive ring cushion (+3 -> +6 -> +10 ms) on glitches,
///   and AUTOMATICALLY relaxes it back down (+10 -> +6 -> +3 -> 0 ms) after sustained glitch-free operation (default 20s) with 0 clicks;
/// - Tier B (Hardware Step-Up): monotonically steps up THAT node's configured hardware buffer (never looping on fixed legacy Shared periods),
///   holding the stable hardware buffer until Stop/Start or reset (unless persisted via PersistAutoBufferAdjustments).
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
        public DateTimeOffset LastGlitchAt = DateTimeOffset.MinValue;
        public long LastTotalGlitches;
        public int InitialBufferFrames;
        public int CurrentConfiguredBufferFrames;
        public int TierAStepIndex;
        public int ExtraCushionMs;
        public bool IsAdjusted;
        public readonly Queue<DateTimeOffset> RecentGlitchTimes = new();
    }

    private readonly ConcurrentDictionary<string, NodeMonitorState> _states = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Clean glitch-free duration required before relaxing the software jitter cushion one step downward (0 clicks).
    /// </summary>
    public TimeSpan CushionRelaxInterval { get; set; } = TimeSpan.FromSeconds(20.0);

    /// <summary>
    /// Seeds a node with persisted learned calibration (from AppSettingsModel.LearnedAutoBuffers) on engine start.
    /// </summary>
    public void SeedLearnedState(
        string nodeId,
        int baselineBufferFrames,
        int learnedBufferFrames,
        int learnedExtraCushionMs,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(nodeId)) return;

        int tierAIdx = 0;
        for (int i = 0; i < TierACushionStepsMs.Length; i++)
        {
            if (learnedExtraCushionMs >= TierACushionStepsMs[i])
                tierAIdx = i + 1;
        }

        int effectiveCushion = tierAIdx > 0 ? TierACushionStepsMs[tierAIdx - 1] : 0;
        int effectiveBuf = Math.Max(baselineBufferFrames, learnedBufferFrames);

        _states[nodeId] = new NodeMonitorState
        {
            StartedAt = now,
            LastAdjustmentAt = now,
            LastGlitchAt = now,
            LastTotalGlitches = 0,
            InitialBufferFrames = baselineBufferFrames,
            CurrentConfiguredBufferFrames = effectiveBuf,
            TierAStepIndex = tierAIdx,
            ExtraCushionMs = effectiveCushion,
            IsAdjusted = effectiveCushion > 0 || effectiveBuf > baselineBufferFrames
        };
    }

    public AutoBufferEscalationAction? EvaluateNode(
        string nodeId,
        bool isAutoMode,
        bool isMasterOutput,
        int configuredBufferFrames,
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
            LastGlitchAt = now,
            LastTotalGlitches = Math.Max(0, totalGlitches),
            InitialBufferFrames = configuredBufferFrames,
            CurrentConfiguredBufferFrames = configuredBufferFrames
        });

        // Always track configured buffer monotonically so legacy Shared drivers reporting fixed 10ms ActualPeriodFrames never cause restart loops.
        if (configuredBufferFrames > state.CurrentConfiguredBufferFrames)
        {
            state.CurrentConfiguredBufferFrames = configuredBufferFrames;
        }

        if (totalGlitches < state.LastTotalGlitches)
        {
            state.LastTotalGlitches = Math.Max(0, totalGlitches);
            state.RecentGlitchTimes.Clear();
            return null;
        }

        long delta = totalGlitches - state.LastTotalGlitches;
        state.LastTotalGlitches = totalGlitches;

        if ((now - state.StartedAt) < StartupGracePeriod)
        {
            return null;
        }

        if (delta > 0)
        {
            state.LastGlitchAt = now;
            state.RecentGlitchTimes.Enqueue(now);
        }

        while (state.RecentGlitchTimes.Count > 0 && (now - state.RecentGlitchTimes.Peek()) > GlitchWindow)
        {
            state.RecentGlitchTimes.Dequeue();
        }

        // 1. Automatic Zero-Click Cushion Relaxation when no glitches have occurred for CushionRelaxInterval
        if (delta == 0 && state.TierAStepIndex > 0)
        {
            bool cleanLongEnough = (now - state.LastGlitchAt) >= CushionRelaxInterval &&
                                   (now - state.LastAdjustmentAt) >= CushionRelaxInterval;
            if (cleanLongEnough)
            {
                state.TierAStepIndex--;
                int nextExtraMs = state.TierAStepIndex > 0 ? TierACushionStepsMs[state.TierAStepIndex - 1] : 0;
                state.ExtraCushionMs = nextExtraMs;
                state.LastAdjustmentAt = now;
                state.IsAdjusted = state.ExtraCushionMs > 0 || state.CurrentConfiguredBufferFrames > state.InitialBufferFrames;

                string reason = nextExtraMs > 0
                    ? $"Плавное уменьшение буфера-подушки до +{nextExtraMs} мс (стабильная работа без сбоев)"
                    : "Буфер-подушка возвращена к минимуму (0 мс) после стабильной работы";

                return new AutoBufferEscalationAction(
                    NodeId: nodeId,
                    EscalatedCushion: false,
                    RelaxedCushion: true,
                    EscalatedHardwareBuffer: false,
                    InitialBufferFrames: state.InitialBufferFrames,
                    PreviousBufferFrames: state.CurrentConfiguredBufferFrames,
                    NewBufferFrames: state.CurrentConfiguredBufferFrames,
                    ExtraCushionMs: nextExtraMs,
                    Reason: reason);
            }
        }

        int recentEvents = state.RecentGlitchTimes.Count;
        if (delta <= 0 || recentEvents < 2)
        {
            return null;
        }

        // 2. Tier A: Zero-click dynamic ring cushion escalation for capture & secondary render endpoints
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
                RelaxedCushion: false,
                EscalatedHardwareBuffer: false,
                InitialBufferFrames: state.InitialBufferFrames,
                PreviousBufferFrames: state.CurrentConfiguredBufferFrames,
                NewBufferFrames: state.CurrentConfiguredBufferFrames,
                ExtraCushionMs: nextExtraMs,
                Reason: $"Бесшовное расширение буфера-подушки (+{nextExtraMs} мс) из-за сбоев синхронизации");
        }

        // 3. Tier B: Isolated hardware WASAPI buffer step-up when glitches persist
        if (recentEvents >= 3 || delta >= 4)
        {
            if ((now - state.LastAdjustmentAt) < TierBCooldown)
            {
                return null;
            }

            int currentCfg = state.CurrentConfiguredBufferFrames;
            int nextFrames = AutoBufferPolicy.GetNextEscalationBufferSize(currentCfg, sampleRate, capabilities, exclusiveMode);
            if (nextFrames <= currentCfg)
            {
                return null;
            }

            state.CurrentConfiguredBufferFrames = nextFrames;
            state.LastAdjustmentAt = now;
            state.IsAdjusted = true;
            state.RecentGlitchTimes.Clear();

            return new AutoBufferEscalationAction(
                NodeId: nodeId,
                EscalatedCushion: false,
                RelaxedCushion: false,
                EscalatedHardwareBuffer: true,
                InitialBufferFrames: state.InitialBufferFrames,
                PreviousBufferFrames: currentCfg,
                NewBufferFrames: nextFrames,
                ExtraCushionMs: state.ExtraCushionMs,
                Reason: $"Автоувеличение буфера {currentCfg} -> {nextFrames} сэмплов из-за стойких сбоев");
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