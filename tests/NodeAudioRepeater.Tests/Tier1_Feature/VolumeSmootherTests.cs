using System;
using NodeAudioRepeater.Core.Dsp;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public sealed class VolumeSmootherTests
{
    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Volume")]
    public void VolumeSmoother_UnityGain_BitExactIdentity()
    {
        var fader = new VolumeSmoother(initialGain: 1.0f);
        float[] buffer = [0.1f, -0.2f, 0.5f, -0.8f, 1.0f];
        float[] copy = (float[])buffer.Clone();

        fader.Process(buffer, 5, 1);

        for (int i = 0; i < buffer.Length; i++)
        {
            Assert.Equal(copy[i], buffer[i]);
        }
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Volume")]
    public void VolumeSmoother_BufferLinearRamp_SmoothInterpolationWithoutJumps()
    {
        var fader = new VolumeSmoother(initialGain: 0.0f);
        fader.Gain = 2.0f; // Target gain +6dB

        int n = 100;
        float[] buffer = new float[n];
        Array.Fill(buffer, 1.0f);

        fader.Process(buffer, n, 1);

        // Frame n-1 should equal (n / 100) * 2.0 = 2.0
        Assert.Equal(2.0f, buffer[n - 1], precision: 4);

        // Consecutive step difference should be exactly delta = 2.0 / 100 = 0.02
        for (int i = 1; i < n; i++)
        {
            float step = buffer[i] - buffer[i - 1];
            Assert.Equal(0.02f, step, precision: 4);
        }

        Assert.Equal(2.0f, fader.CurrentGain, precision: 4);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Volume")]
    public void VolumeSmoother_MuteEnvelope_CosineRamp_ReachesSilenceAt5ms()
    {
        int sampleRate = 48000;
        float muteMs = 5.0f;
        int muteFrames = (int)(sampleRate * (muteMs / 1000.0f)); // 240 frames

        var fader = new VolumeSmoother(initialGain: 1.0f, sampleRate: sampleRate, muteDurationMs: muteMs);
        fader.IsMuted = true;

        float[] buffer = new float[muteFrames];
        Array.Fill(buffer, 1.0f);

        fader.Process(buffer, muteFrames, 1);

        // Frame 0 should be slightly below 1.0 due to start of cosine curve
        Assert.True(buffer[0] < 1.0f && buffer[0] > 0.99f);

        // Final frame should be 0.0f
        Assert.Equal(0.0f, buffer[muteFrames - 1], precision: 4);
        Assert.True(fader.IsFullyMuted);

        // Next buffer should be completely cleared by the fast path
        float[] nextBuffer = new float[128];
        Array.Fill(nextBuffer, 0.77f);
        fader.Process(nextBuffer, 128, 1);

        for (int i = 0; i < 128; i++)
        {
            Assert.Equal(0.0f, nextBuffer[i]);
        }
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Volume")]
    public void VolumeSmoother_UnmuteEnvelope_RestoresPreviousTargetGain()
    {
        int sampleRate = 48000;
        int muteFrames = 240;

        var fader = new VolumeSmoother(initialGain: 1.8f, muted: true, sampleRate: sampleRate, muteDurationMs: 5.0f);
        Assert.True(fader.IsFullyMuted);

        // Unmute
        fader.IsMuted = false;

        float[] buffer = new float[muteFrames];
        Array.Fill(buffer, 1.0f);

        fader.Process(buffer, muteFrames, 1);

        // End of 5ms transition should reach target gain of 1.8f
        Assert.Equal(1.8f, buffer[muteFrames - 1], precision: 3);
        Assert.False(fader.IsFullyMuted);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Volume")]
    public void VolumeSmoother_RapidMuteToggle_NoClicksOrDiscontinuities()
    {
        var fader = new VolumeSmoother(initialGain: 1.0f, sampleRate: 48000, muteDurationMs: 5.0f);

        // Toggle mute true and process partial buffer (64 frames of 240)
        fader.IsMuted = true;
        float[] buf1 = new float[64];
        Array.Fill(buf1, 1.0f);
        fader.Process(buf1, 64, 1);

        // Mid-ramp reversal: toggle mute false immediately
        fader.IsMuted = false;
        float[] buf2 = new float[64];
        Array.Fill(buf2, 1.0f);
        fader.Process(buf2, 64, 1);

        // Discontinuity across boundary between buf1 and buf2 must be smooth
        float boundaryDiff = MathF.Abs(buf2[0] - buf1[63]);
        Assert.True(boundaryDiff < 0.05f, $"Boundary jump was {boundaryDiff}, expected < 0.05");
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Volume")]
    public void VolumeSmoother_DecibelConversions_Accurate()
    {
        var fader = new VolumeSmoother();

        // 0 dB -> linear 1.0
        fader.GainDecibels = 0.0f;
        Assert.Equal(1.0f, fader.Gain, precision: 3);
        Assert.Equal(0.0f, fader.GainDecibels, precision: 1);

        // +6.02 dB -> linear 2.0
        fader.GainDecibels = 6.0206f;
        Assert.Equal(2.0f, fader.Gain, precision: 2);

        // -6.02 dB -> linear 0.5
        fader.GainDecibels = -6.0206f;
        Assert.Equal(0.5f, fader.Gain, precision: 2);

        // <= -96 dB -> linear 0.0
        fader.GainDecibels = -100.0f;
        Assert.Equal(0.0f, fader.Gain);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Volume")]
    public void VolumeSmoother_ZeroAllocationInvariant_NoHeapAllocations()
    {
        var fader = new VolumeSmoother(initialGain: 0.5f);
        fader.Gain = 1.5f;
        float[] buffer = new float[256];

        for (int i = 0; i < 20; i++)
        {
            fader.Process(buffer, 128, 2);
        }

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            fader.Process(buffer, 128, 2);
        }
        long end = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, end - start);
    }
}
