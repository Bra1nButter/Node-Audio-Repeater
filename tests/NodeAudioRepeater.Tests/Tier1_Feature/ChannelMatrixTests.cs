using System;
using NodeAudioRepeater.Core.Dsp;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public sealed class ChannelMatrixTests
{
    private const float SqrtHalf = 0.7071067812f;

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Matrix")]
    public void ChannelMatrix_5Point1ToStereo_ItuRBs775Weights()
    {
        var matrix = ChannelMatrix.Create5Point1ToStereo(includeLfe: false);
        Assert.Equal(6, matrix.InputChannels);
        Assert.Equal(2, matrix.OutputChannels);

        // 5.1 input frame: [L, R, C, LFE, Ls, Rs]
        // Test 1: Only Center channel active (1.0)
        float[] inCenter = [0f, 0f, 1f, 0f, 0f, 0f];
        float[] outCenter = new float[2];
        matrix.Process(inCenter, outCenter, 1);

        Assert.Equal(SqrtHalf, outCenter[0], precision: 5); // Lt
        Assert.Equal(SqrtHalf, outCenter[1], precision: 5); // Rt

        // Test 2: Only Left Surround active (1.0)
        float[] inLs = [0f, 0f, 0f, 0f, 1f, 0f];
        float[] outLs = new float[2];
        matrix.Process(inLs, outLs, 1);

        Assert.Equal(SqrtHalf, outLs[0], precision: 5); // Lt
        Assert.Equal(0.0f, outLs[1], precision: 5);     // Rt

        // Test 3: Only Front Left active (1.0)
        float[] inL = [1f, 0f, 0f, 0f, 0f, 0f];
        float[] outL = new float[2];
        matrix.Process(inL, outL, 1);

        Assert.Equal(1.0f, outL[0], precision: 5);
        Assert.Equal(0.0f, outL[1], precision: 5);

        // Test 4: LFE is excluded by default
        float[] inLfe = [0f, 0f, 0f, 1f, 0f, 0f];
        float[] outLfe = new float[2];
        matrix.Process(inLfe, outLfe, 1);

        Assert.Equal(0.0f, outLfe[0]);
        Assert.Equal(0.0f, outLfe[1]);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Matrix")]
    public void ChannelMatrix_7Point1ToStereo_DownmixesAllSurrounds()
    {
        var matrix = ChannelMatrix.Create7Point1ToStereo(includeLfe: false);
        Assert.Equal(8, matrix.InputChannels);
        Assert.Equal(2, matrix.OutputChannels);

        // Channels: [L, R, C, LFE, Lb, Rb, Ls, Rs]
        // Test Back Left
        float[] inLb = [0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f];
        float[] outLb = new float[2];
        matrix.Process(inLb, outLb, 1);

        Assert.Equal(SqrtHalf, outLb[0], precision: 5);
        Assert.Equal(0.0f, outLb[1], precision: 5);

        // Test Side Right
        float[] inRs = [0f, 0f, 0f, 0f, 0f, 0f, 0f, 1f];
        float[] outRs = new float[2];
        matrix.Process(inRs, outRs, 1);

        Assert.Equal(0.0f, outRs[0], precision: 5);
        Assert.Equal(SqrtHalf, outRs[1], precision: 5);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Matrix")]
    public void ChannelMatrix_7Point1To5Point1_FoldsSurrounds()
    {
        var matrix = ChannelMatrix.Create7Point1To5Point1();
        Assert.Equal(8, matrix.InputChannels);
        Assert.Equal(6, matrix.OutputChannels);

        // Input with Lb = 1.0, Ls = 1.0
        // [L, R, C, LFE, Lb, Rb, Ls, Rs]
        float[] input = [1f, 0.5f, 0.8f, 0.2f, 1.0f, 0.0f, 1.0f, 0.0f];
        float[] output = new float[6];
        matrix.Process(input, output, 1);

        // Fronts pass through
        Assert.Equal(1.0f, output[0], precision: 5); // L
        Assert.Equal(0.5f, output[1], precision: 5); // R
        Assert.Equal(0.8f, output[2], precision: 5); // C
        Assert.Equal(0.2f, output[3], precision: 5); // LFE

        // Ls_5.1 = SqrtHalf * Lb + SqrtHalf * Ls = 2 * 0.7071068 = 1.4142136
        Assert.Equal(2.0f * SqrtHalf, output[4], precision: 5);
        Assert.Equal(0.0f, output[5], precision: 5);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Matrix")]
    public void ChannelMatrix_StereoToMono_CorrelatedAndAntiPhase()
    {
        var matrix = ChannelMatrix.CreateStereoToMono(equalEnergy: false);

        // Correlated [1.0, 1.0] -> 1.0
        float[] inCorrelated = [1.0f, 1.0f];
        float[] outMono = new float[1];
        matrix.Process(inCorrelated, outMono, 1);
        Assert.Equal(1.0f, outMono[0], precision: 5);

        // Anti-phase [1.0, -1.0] -> 0.0
        float[] inAntiPhase = [1.0f, -1.0f];
        matrix.Process(inAntiPhase, outMono, 1);
        Assert.Equal(0.0f, outMono[0], precision: 5);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Matrix")]
    public void ChannelMatrix_MonoToStereo_DuplicatesChannel()
    {
        var matrix = ChannelMatrix.CreateMonoToStereo();
        float[] inMono = [0.75f];
        float[] outStereo = new float[2];
        matrix.Process(inMono, outStereo, 1);

        Assert.Equal(0.75f, outStereo[0]);
        Assert.Equal(0.75f, outStereo[1]);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Matrix")]
    public void ChannelMatrix_Identity_BitExactPassThrough()
    {
        var matrix = ChannelMatrix.CreateIdentity(4);
        Assert.True(matrix.IsIdentity);

        float[] input = [0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f];
        float[] output = new float[8];
        matrix.Process(input, output, 2);

        for (int i = 0; i < input.Length; i++)
        {
            Assert.Equal(input[i], output[i]);
        }
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Matrix")]
    public void ChannelMatrix_GenericArbitrary_ProcessesCorrectly()
    {
        // 3 in, 2 out
        float[] weights = [
            0.5f, 0.3f, 0.2f,  // Out 0
            0.1f, 0.4f, 0.5f   // Out 1
        ];
        var matrix = new ChannelMatrix(3, 2, weights);

        float[] input = [1.0f, 2.0f, 3.0f];
        float[] output = new float[2];
        matrix.Process(input, output, 1);

        // Out 0: 1*0.5 + 2*0.3 + 3*0.2 = 0.5 + 0.6 + 0.6 = 1.7
        Assert.Equal(1.7f, output[0], precision: 5);
        // Out 1: 1*0.1 + 2*0.4 + 3*0.5 = 0.1 + 0.8 + 1.5 = 2.4
        Assert.Equal(2.4f, output[1], precision: 5);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Matrix")]
    public void ChannelMatrix_ZeroAllocationInvariant_NoHeapAllocations()
    {
        var matrix = ChannelMatrix.Create5Point1ToStereo();
        float[] input = new float[128 * 6];
        float[] output = new float[128 * 2];

        // Warmup
        for (int i = 0; i < 20; i++)
        {
            matrix.Process(input, output, 128);
        }

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            matrix.Process(input, output, 128);
        }
        long end = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, end - start);
    }
}
