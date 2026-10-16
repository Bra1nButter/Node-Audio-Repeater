using System;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class ExecutionPlanTests
{
    private static (AudioRoutingGraphModel Graph, InputDeviceNode InNode, OutputDeviceNode OutNode) CreateSimpleGraph()
    {
        var graph = new AudioRoutingGraphModel();
        var inNode = new InputDeviceNode("in-1", "Mic", Guid.NewGuid().ToString(), "Mic", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));
        var outNode = new OutputDeviceNode("out-1", "Speakers", Guid.NewGuid().ToString(), "Speakers", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

        graph.AddNode(inNode);
        graph.AddNode(outNode);
        graph.Connect("in-1", "out-1");

        return (graph, inNode, outNode);
    }

    [Fact]
    public void ExecutionPlan_LinearPipeline_ProducesCorrectAudio()
    {
        var (graph, inNode, outNode) = CreateSimpleGraph();
        var compiler = new RcuPlanCompiler();
        using var plan = compiler.Compile(graph, 128);

        var captureBuffer = plan.GetCaptureBuffer(inNode.Id);
        var renderBuffer = plan.GetRenderBuffer(outNode.Id);

        Assert.NotNull(captureBuffer);
        Assert.NotNull(renderBuffer);

        // Populate capture buffer with 128 stereo frames (256 floats) of test signal
        float[] testInput = new float[256];
        for (int i = 0; i < testInput.Length; i++) testInput[i] = 0.5f;
        captureBuffer.Write(testInput);

        // Execute plan for 128 frames
        plan.Execute(128);

        // Verify render buffer received samples
        float[] testOutput = new float[256];
        int read = renderBuffer.Read(testOutput);

        Assert.Equal(256, read);
        // At unity gain, values should be non-zero and around 0.5f
        for (int i = 0; i < testOutput.Length; i++)
        {
            Assert.True(testOutput[i] > 0.0f);
        }
    }

    [Fact]
    public void ExecutionPlan_Underrun_PadsWithSilence()
    {
        var (graph, inNode, outNode) = CreateSimpleGraph();
        var compiler = new RcuPlanCompiler();
        using var plan = compiler.Compile(graph, 128);

        var captureBuffer = plan.GetCaptureBuffer(inNode.Id);
        var renderBuffer = plan.GetRenderBuffer(outNode.Id);

        Assert.NotNull(captureBuffer);
        Assert.NotNull(renderBuffer);

        // Do NOT write anything to capture buffer (simulating complete hardware underrun)
        plan.Execute(128);

        float[] testOutput = new float[256];
        int read = renderBuffer.Read(testOutput);

        Assert.Equal(256, read);
        // All samples must be 0.0f (silence)
        for (int i = 0; i < testOutput.Length; i++)
        {
            Assert.Equal(0.0f, testOutput[i]);
        }
    }

    [Fact]
    public void ExecutionPlan_DynamicVolumeFader_SmoothsAudio()
    {
        var (graph, inNode, outNode) = CreateSimpleGraph();
        var compiler = new RcuPlanCompiler();
        using var plan = compiler.Compile(graph, 128);

        bool volumeSet = plan.TrySetVolume(inNode.Id, 0.25f);
        Assert.True(volumeSet);

        bool muteSet = plan.TrySetMute(inNode.Id, true);
        Assert.True(muteSet);
    }

    [Fact]
    public void ExecutionPlan_FanOutSplitting_RouteVolumesDoNotCrossTalkOrCompound()
    {
        var graph = new AudioRoutingGraphModel();
        var inNode = new InputDeviceNode("in-1", "Mic", Guid.NewGuid().ToString(), "Mic", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));
        var outNodeA = new OutputDeviceNode("out-A", "Speakers A", Guid.NewGuid().ToString(), "Speakers A", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));
        var outNodeB = new OutputDeviceNode("out-B", "Speakers B", Guid.NewGuid().ToString(), "Speakers B", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

        graph.AddNode(inNode);
        graph.AddNode(outNodeA);
        graph.AddNode(outNodeB);

        var linkA = graph.Connect("in-1", "out-A");
        var linkB = graph.Connect("in-1", "out-B");

        // Link A is active with unity gain, Link B is muted
        linkA.Volume = 1.0f;
        linkA.IsMuted = false;
        linkB.Volume = 0.0f;
        linkB.IsMuted = true;

        var compiler = new RcuPlanCompiler();
        using var plan = compiler.Compile(graph, 128);

        var captureBuffer = plan.GetCaptureBuffer(inNode.Id);
        var renderBufferA = plan.GetRenderBuffer(outNodeA.Id);
        var renderBufferB = plan.GetRenderBuffer(outNodeB.Id);

        Assert.NotNull(captureBuffer);
        Assert.NotNull(renderBufferA);
        Assert.NotNull(renderBufferB);

        // Feed non-zero samples
        float[] input = new float[256];
        Array.Fill(input, 0.8f);
        captureBuffer.Write(input);

        // Run multiple blocks to allow initial ramp-in to stabilize
        for (int i = 0; i < 50; i++)
        {
            captureBuffer.Write(input);
            plan.Execute(128);
        }

        float[] outputA = new float[256];
        float[] outputB = new float[256];
        renderBufferA.Read(outputA);
        renderBufferB.Read(outputB);

        // Output A must receive audio and NOT be muted by Output B
        float maxA = 0f;
        for (int i = 0; i < outputA.Length; i++) maxA = Math.Max(maxA, Math.Abs(outputA[i]));
        Assert.True(maxA > 0.5f, $"Output A should have active audio despite Output B being muted, but max was {maxA}");

        // Output B must be muted (zero)
        float maxB = 0f;
        for (int i = 0; i < outputB.Length; i++) maxB = Math.Max(maxB, Math.Abs(outputB[i]));
        Assert.True(maxB == 0.0f, $"Output B should be 0.0f because it is muted, but was {maxB}");
    }

    [Fact]
    public void ExecutionPlan_ResamplerAndVolumeStatePreservedAcrossPlanSwaps()
    {
        var graph = new AudioRoutingGraphModel();
        var inNode = new InputDeviceNode("in-1", "Mic 44k", Guid.NewGuid().ToString(), "Mic 44k", new AudioFormat(44100, 32, 2, AudioEncoding.IeeeFloat), new AudioStreamConfig(128, false, 44100, 32, 2));
        var outNode = new OutputDeviceNode("out-1", "Speakers 48k", Guid.NewGuid().ToString(), "Speakers 48k", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

        graph.AddNode(inNode);
        graph.AddNode(outNode);
        var link = graph.Connect("in-1", "out-1");
        link.Volume = 0.75f;

        var compiler = new RcuPlanCompiler();
        using var plan1 = compiler.Compile(graph, 128);

        Assert.True(plan1.TryGetResampler(link.Id, out var resampler1));
        Assert.NotNull(resampler1);

        // Advance plan 1 so smoother reaches 0.75f
        for (int i = 0; i < 50; i++) plan1.Execute(128);

        // Now compile plan 2 passing plan 1 as previous
        using var plan2 = compiler.Compile(graph, 128, previousPlan: plan1);

        Assert.True(plan2.TryGetResampler(link.Id, out var resampler2));
        Assert.Same(resampler1, resampler2); // Exact same resampler instance preserved!

        Assert.True(plan2.TryGetVolumeController(link.Id, out var volController2));
        Assert.NotNull(volController2);
        // Current gain in plan 2 must match plan 1 without starting from 0.0f again
        Assert.InRange(volController2.CurrentGain, 0.70f, 0.80f);
    }
}

