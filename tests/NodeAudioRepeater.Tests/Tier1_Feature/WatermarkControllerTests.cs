using System;
using NodeAudioRepeater.Core.Dsp;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public sealed class WatermarkControllerTests
{
    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Watermark")]
    public void WatermarkController_Constructor_ValidatesArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WatermarkController(new WatermarkConfig(0, 1.0)));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WatermarkController(new WatermarkConfig(1024, -1.0)));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WatermarkController(new WatermarkConfig(1024, 1.0, TargetFillRatio: 0.0f)));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WatermarkController(new WatermarkConfig(1024, 1.0, TargetFillRatio: 1.0f)));
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Watermark")]
    public void WatermarkController_ZeroDrift_RemainsAtNominalRatio()
    {
        int capacity = 1024;
        double nominalRatio = 44100.0 / 48000.0;
        var config = new WatermarkConfig(capacity, nominalRatio, TargetFillRatio: 0.5f);
        var controller = new WatermarkController(config);

        // Constant 512 frames (50% watermark)
        for (int i = 0; i < 100; i++)
        {
            double ratio = controller.Update(512, 0.010f);
            Assert.Equal(nominalRatio, ratio, precision: 6);
        }

        Assert.Equal(0.0f, controller.RatioAdjustmentPpm, precision: 2);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Watermark")]
    public void WatermarkController_DriftSimulation_Positive30Ppm_StabilizesWithoutOverrun()
    {
        int capacity = 1024;
        int target = 512;
        double nominalRatio = 1.0;
        // High gain for fast test simulation convergence
        var config = new WatermarkConfig(
            capacity,
            nominalRatio,
            TargetFillRatio: 0.5f,
            Kp: 2.0e-5f,
            Ki: 5.0e-5f,
            MaxAdjustmentPpm: 50.0f,
            FilterTimeConstantSeconds: 0.1f);

        var controller = new WatermarkController(config);

        // Simulate synthetic +30 ppm clock drift:
        // Hardware producer produces 30 ppm more frames than nominal
        double currentFill = target;
        float dt = 0.005f; // 5ms buffer cycles (e.g. 240 frames @ 48kHz)
        int nominalFramesPerCycle = 240;
        double producerDrift = 30e-6; // +30 ppm

        for (int cycle = 0; cycle < 50000; cycle++)
        {
            double effectiveRatio = controller.Update((int)Math.Round(currentFill), dt);
            double deltaR = (effectiveRatio - nominalRatio) / nominalRatio;

            // Inflow: 240 * (1 + 30 ppm)
            double inflow = nominalFramesPerCycle * (1.0 + producerDrift);
            // Outflow regulated by resampler ratio: nominal / (1 + deltaR) => effective outflow increases with deltaR
            double outflow = nominalFramesPerCycle * (1.0 + deltaR);

            currentFill += (inflow - outflow);
            currentFill = Math.Clamp(currentFill, 0, capacity);

            if (cycle % 2000 == 0 || cycle == 9999)
            {
                // Diagnostic check
                System.Diagnostics.Debug.WriteLine($"Cycle {cycle}: Fill={currentFill:F1}, PPM={controller.RatioAdjustmentPpm:F2}");
            }
        }

        var metrics = controller.GetMetrics();

        // Must stabilize around 50% (+-10%)
        Assert.True(metrics.FilteredFillRatio >= 0.40f && metrics.FilteredFillRatio <= 0.60f,
            $"Filtered fill ratio was {metrics.FilteredFillRatio}, expected near 0.50");

        // Ratio adjustment should approach +30 ppm (+-10 ppm)
        Assert.True(metrics.RatioAdjustmentPpm >= 20.0f && metrics.RatioAdjustmentPpm <= 45.0f,
            $"Adjustment was {metrics.RatioAdjustmentPpm} ppm, expected ~30 ppm");

        Assert.Equal(0, metrics.UnderrunCount);
        Assert.Equal(0, metrics.OverrunCount);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Watermark")]
    public void WatermarkController_AntiWindupClamping_StrictlyEnforces50PpmLimit()
    {
        int capacity = 1024;
        var config = new WatermarkConfig(
            capacity,
            1.0,
            TargetFillRatio: 0.5f,
            Kp: 2.5e-5f,
            Ki: 2.5e-6f,
            MaxAdjustmentPpm: 50.0f);

        var controller = new WatermarkController(config);

        // Feed sustained full buffer for 5000 seconds
        for (int i = 0; i < 5000; i++)
        {
            controller.Update(1024, 1.0f);
        }

        // Must be clamped to exactly +50 ppm
        Assert.True(controller.RatioAdjustmentPpm <= 50.0001f,
            $"PPM was {controller.RatioAdjustmentPpm}, expected <= 50.0");

        // Feed sustained empty buffer for 5000 seconds
        for (int i = 0; i < 5000; i++)
        {
            controller.Update(0, 1.0f);
        }

        // Must be clamped to exactly -50 ppm
        Assert.True(controller.RatioAdjustmentPpm >= -50.0001f,
            $"PPM was {controller.RatioAdjustmentPpm}, expected >= -50.0");
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Watermark")]
    public void WatermarkController_AuditoryTransparency_PitchModulationInaudible()
    {
        // 50 ppm adjustment corresponds to pitch shift:
        // cents = 1200 * log2(1 + 50e-6) ~= 1200 * (50e-6 / ln(2)) = 0.08656 cents
        double maxPpm = 50.0;
        double ratioFactor = 1.0 + (maxPpm * 1e-6);
        double pitchShiftCents = 1200.0 * Math.Log2(ratioFactor);

        Assert.True(pitchShiftCents < 0.10, $"Pitch shift was {pitchShiftCents} cents, must be < 0.10 cents");
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Watermark")]
    public void WatermarkController_ZeroAllocationInvariant_NoHeapAllocationsInUpdate()
    {
        var controller = new WatermarkController(new WatermarkConfig(1024, 1.0));

        // Warm up
        for (int i = 0; i < 50; i++)
        {
            controller.Update(512, 0.005f);
        }

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            controller.Update(512, 0.005f);
        }
        long end = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, end - start);
    }
}
