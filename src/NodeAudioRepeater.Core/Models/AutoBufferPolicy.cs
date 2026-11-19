using System;

namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Deterministic hardware-aware buffer sizing and runtime escalation policy for Auto buffer mode.
/// </summary>
public static class AutoBufferPolicy
{
    public static readonly int[] StandardBufferSizes = [64, 128, 256, 512, 1024, 2048];
    public const int MaxAutoBufferFrames = 2048;

    /// <summary>
    /// Computes the optimal starting hardware buffer size for a device node before streaming begins.
    /// - Shared Mode: targets ~5.3 ms aligned to hardware FundamentalPeriodInFrames (256@48k, 512@96k, 576@VAC MS=3, 1024@192k),
    ///   or exact DefaultPeriodFrames for legacy Shared Mode endpoints (e.g. 480@48k Voicemod, 960@96k VAC).
    /// - Exclusive Mode: targets ~2.7 ms (bypasses Windows Shared mixer overhead).
    /// </summary>
    public static int ResolveInitialAutoBuffer(
        int sampleRate,
        AudioDevicePeriodCapabilities? capabilities,
        bool exclusiveMode)
    {
        int safeRate = Math.Clamp(sampleRate > 0 ? sampleRate : 48000, 8000, 384000);

        if (exclusiveMode)
        {
            int exclusiveTarget = Math.Max(64, (int)Math.Ceiling(safeRate * 0.00265));
            return SnapUpToStandardSize(exclusiveTarget);
        }

        int sharedTarget = Math.Max(128, (int)Math.Ceiling(safeRate * 0.0053)); // ~5.3 ms

        if (capabilities == null)
        {
            return SnapUpToStandardSize(sharedTarget);
        }

        if (!capabilities.SupportsAudioClient3)
        {
            int legacyDefault = capabilities.DefaultPeriodFrames > 0
                ? capabilities.DefaultPeriodFrames
                : (int)Math.Round(safeRate * 0.010);
            return Math.Clamp(legacyDefault, 64, MaxAutoBufferFrames);
        }

        int minP = Math.Max(32, capabilities.MinPeriodFrames);
        int maxP = Math.Max(minP, capabilities.MaxPeriodFrames);
        int fund = Math.Max(1, capabilities.FundamentalPeriodFrames);

        int candidate = Math.Clamp(sharedTarget, minP, maxP);
        int rem = candidate % fund;
        if (rem != 0)
        {
            int up = candidate + (fund - rem);
            int down = candidate - rem;
            candidate = (up <= maxP) ? up : Math.Max(minP, down);
        }

        return Math.Clamp(candidate, 32, MaxAutoBufferFrames);
    }

    /// <summary>
    /// Computes the next larger safe buffer size rung when runtime AutoBufferSupervisor detects persistent glitches.
    /// Always advances monotonically strictly above <paramref name="currentFrames"/> up to <see cref="MaxAutoBufferFrames"/>.
    /// </summary>
    public static int GetNextEscalationBufferSize(
        int currentFrames,
        int sampleRate,
        AudioDevicePeriodCapabilities? capabilities,
        bool exclusiveMode)
    {
        int safeCurrent = Math.Clamp(currentFrames, 32, MaxAutoBufferFrames);
        if (safeCurrent >= MaxAutoBufferFrames)
        {
            return MaxAutoBufferFrames;
        }

        if (!exclusiveMode && capabilities != null && capabilities.SupportsAudioClient3)
        {
            int minP = Math.Max(32, capabilities.MinPeriodFrames);
            int maxP = Math.Max(minP, capabilities.MaxPeriodFrames);
            int fund = Math.Max(1, capabilities.FundamentalPeriodFrames);

            if (safeCurrent < maxP)
            {
                int doubled = safeCurrent * 2;
                int desired = Math.Clamp(doubled, minP, maxP);
                int rem = desired % fund;
                if (rem != 0)
                {
                    int up = desired + (fund - rem);
                    int down = desired - rem;
                    desired = (up <= maxP) ? up : Math.Max(minP, down);
                }

                if (desired > safeCurrent)
                {
                    return Math.Min(desired, MaxAutoBufferFrames);
                }

                if (maxP > safeCurrent)
                {
                    return Math.Min(maxP, MaxAutoBufferFrames);
                }
            }
        }

        foreach (int rung in StandardBufferSizes)
        {
            if (rung > safeCurrent)
            {
                return rung;
            }
        }

        return MaxAutoBufferFrames;
    }

    public static int SnapUpToStandardSize(int frames)
    {
        foreach (int rung in StandardBufferSizes)
        {
            if (rung >= frames)
                return rung;
        }
        return MaxAutoBufferFrames;
    }
}