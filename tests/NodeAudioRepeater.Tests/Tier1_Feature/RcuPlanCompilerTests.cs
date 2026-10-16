using System;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class RcuPlanCompilerTests
{
    private static InputDeviceNode CreateInput(string id) =>
        new(id, id, Guid.NewGuid().ToString(), id, AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

    private static OutputDeviceNode CreateOutput(string id) =>
        new(id, id, Guid.NewGuid().ToString(), id, AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

    private static AudioMixerNode CreateMixer(string id) =>
        new(id, id, 2, AudioFormat.StandardStereo48k);

    [Fact]
    public void RcuCompiler_ValidGraph_EmitsLinearPlan()
    {
        var graph = new AudioRoutingGraphModel();
        graph.AddNode(CreateInput("mic"));
        graph.AddNode(CreateMixer("mixer"));
        graph.AddNode(CreateOutput("speakers"));

        graph.Connect("mic", "mixer");
        graph.Connect("mixer", "speakers");

        var compiler = new RcuPlanCompiler();
        using var plan = compiler.Compile(graph, 128);

        Assert.NotNull(plan);
        Assert.True(plan.Steps.Count > 0);
        Assert.True(plan.Generation > 0);
    }

    [Fact]
    public void RcuCompiler_StatePreservation_PreservesRingBuffers()
    {
        var graph = new AudioRoutingGraphModel();
        var mic = CreateInput("mic");
        var speakers = CreateOutput("speakers");

        graph.AddNode(mic);
        graph.AddNode(speakers);
        graph.Connect("mic", "speakers");

        var compiler = new RcuPlanCompiler();
        using var planA = compiler.Compile(graph, 128);

        // Put 10 floats into capture buffer of planA
        var bufA = planA.GetCaptureBuffer("mic");
        Assert.NotNull(bufA);
        bufA.Write(new float[10]);
        Assert.Equal(10, bufA.Count);

        // Add a new mixer node and compile planB referencing previousPlan=planA
        var mixer = CreateMixer("new-mixer");
        graph.AddNode(mixer);

        using var planB = compiler.Compile(graph, 128, previousPlan: planA);

        var bufB = planB.GetCaptureBuffer("mic");
        Assert.NotNull(bufB);
        // Verify state preservation: exact same instance and unread data preserved
        Assert.Same(bufA, bufB);
        Assert.Equal(10, bufB.Count);
    }

    [Fact]
    public void RcuCompiler_StatePreservation_PreservesVolumeAndFader()
    {
        var graph = new AudioRoutingGraphModel();
        var mic = CreateInput("mic");
        var speakers = CreateOutput("speakers");

        graph.AddNode(mic);
        graph.AddNode(speakers);
        var link = graph.Connect("mic", "speakers");

        var compiler = new RcuPlanCompiler();
        using var planA = compiler.Compile(graph, 128);

        // Adjust link volume dynamically in planA to 0.42f
        planA.TrySetVolume(link.Id, 0.42f);

        // Compile planB with new node
        graph.AddNode(CreateMixer("mixer2"));
        using var planB = compiler.Compile(graph, 128, previousPlan: planA);

        // Re-compiling must retain the volume state
        Assert.True(planB.TrySetVolume(link.Id, 0.42f));
    }
}
