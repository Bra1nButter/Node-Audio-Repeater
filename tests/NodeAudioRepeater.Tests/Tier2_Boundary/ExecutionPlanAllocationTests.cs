using System;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class ExecutionPlanAllocationTests
{
    [Fact]
    public void ExecutionPlan_ZeroGCAllocations_OnAudioThread()
    {
        var graph = new AudioRoutingGraphModel();
        var inNode = new InputDeviceNode("in-1", "Mic", Guid.NewGuid().ToString(), "Mic", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));
        var mixer = new AudioMixerNode("mix-1", "Bus", 2, AudioFormat.StandardStereo48k);
        var outNode = new OutputDeviceNode("out-1", "Speakers", Guid.NewGuid().ToString(), "Speakers", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));

        graph.AddNode(inNode);
        graph.AddNode(mixer);
        graph.AddNode(outNode);

        graph.Connect("in-1", "mix-1");
        graph.Connect("mix-1", "out-1");

        var compiler = new RcuPlanCompiler();
        using var plan = compiler.Compile(graph, 128);

        // Pre-warm JIT and cache lines
        for (int i = 0; i < 50; i++)
        {
            plan.Execute(128);
        }

        // Measure allocations on current thread across 1,000 executions
        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 1000; i++)
        {
            plan.Execute(128);
        }

        long afterAlloc = GC.GetAllocatedBytesForCurrentThread();
        long diff = afterAlloc - beforeAlloc;

        Assert.Equal(0, diff);
    }
}
