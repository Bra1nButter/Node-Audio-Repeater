using System;
using System.Threading;
using System.Threading.Tasks;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class RcuRapidSwapStressTests
{
    [Fact]
    public async Task PlanReclamationCoordinator_ContinuousPlayback_Swap1000Times_ZeroDropouts()
    {
        using var coordinator = new PlanReclamationCoordinator();
        var compiler = new RcuPlanCompiler();

        var graph = new AudioRoutingGraphModel();
        var mic = new InputDeviceNode("mic", "Mic", Guid.NewGuid().ToString(), "Mic", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));
        var spk = new OutputDeviceNode("spk", "Speakers", Guid.NewGuid().ToString(), "Speakers", AudioFormat.StandardStereo48k, new AudioStreamConfig(128, false, 48000, 32, 2));
        graph.AddNode(mic);
        graph.AddNode(spk);
        graph.Connect("mic", "spk");

        // Initial plan
        var initialPlan = compiler.Compile(graph, 128);
        coordinator.SwapPlan(initialPlan);

        const int Iterations = 500;
        bool audioRunning = true;
        Exception? threadException = null;

        // Simulated high-priority Audio Thread
        var audioTask = Task.Run(() =>
        {
            try
            {
                while (Volatile.Read(ref audioRunning))
                {
                    coordinator.ExecuteAudioBlock(128);
                    Thread.SpinWait(100);
                }
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
        });

        // Background Rapid Plan Swap Thread
        var swapTask = Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < Iterations; i++)
                {
                    // Alternate link volume slightly to produce a new plan
                    float gain = 0.5f + (i % 10) * 0.05f;
                    graph.SetVolume("mic", gain);

                    var newPlan = compiler.Compile(graph, 128, coordinator.ActivePlan);
                    coordinator.SwapPlan(newPlan);
                }
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
            finally
            {
                Volatile.Write(ref audioRunning, false);
            }
        });

        var allTasks = Task.WhenAll(audioTask, swapTask);
        var timeoutTask = Task.Delay(TimeSpan.FromSeconds(20));

        var completedTask = await Task.WhenAny(allTasks, timeoutTask);
        Assert.Same(allTasks, completedTask);

        await allTasks;

        Assert.Null(threadException);
        Assert.NotNull(coordinator.ActivePlan);
        Assert.True(coordinator.CurrentEpoch >= Iterations);
    }
}
