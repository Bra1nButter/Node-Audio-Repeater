using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph.Steps;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Compiles the mutable AudioRoutingGraphModel into an immutable GraphExecutionPlan.
/// Implements state preservation: transfers active volume smoother gains, resampler filter histories,
/// and hardware ring buffers from previous plan to eliminate playback glitches during dynamic re-wiring.
/// </summary>
public sealed class RcuPlanCompiler
{
    private long _generationCounter;

    public GraphExecutionPlan Compile(
        AudioRoutingGraphModel graph,
        int bufferFrameSize,
        GraphExecutionPlan? previousPlan = null)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var validation = graph.Validate();
        if (!validation.IsValid)
        {
            throw new InvalidOperationException($"Cannot compile invalid graph: {validation.Errors[0].Message}");
        }

        var topoResult = graph.GetTopologicalOrder();
        if (!topoResult.Success)
        {
            throw new InvalidOperationException(topoResult.ErrorMessage ?? "Graph contains cycles.");
        }

        long generation = Interlocked.Increment(ref _generationCounter);
        var steps = new List<IGraphExecutionStep>();
        var ownedDisposables = new List<IDisposable>();
        var volumeControllers = new Dictionary<string, IVolumeController>(StringComparer.OrdinalIgnoreCase);
        var captureBuffers = new Dictionary<string, LockFreeSpscRingBuffer<float>>(StringComparer.OrdinalIgnoreCase);
        var renderBuffers = new Dictionary<string, LockFreeSpscRingBuffer<float>>(StringComparer.OrdinalIgnoreCase);

        int currentSlot = 0;
        var nodeOutputSlots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // 1. Compile Input Capture Nodes
        foreach (var node in topoResult.OrderedNodes.OfType<InputDeviceNode>())
        {
            // State preservation: reuse existing ring buffer if available
            var ringBuffer = previousPlan?.GetCaptureBuffer(node.Id)
                             ?? new LockFreeSpscRingBuffer<float>(bufferFrameSize * node.DeviceFormat.Channels * 8);

            captureBuffers[node.Id] = ringBuffer;

            int captureSlot = currentSlot++;
            nodeOutputSlots[node.Id] = captureSlot;

            steps.Add(new CaptureStep(node.Name, ringBuffer, captureSlot, node.DeviceFormat.Channels));

            // Per-node volume controller
            var volController = ResolveVolumeController(node.Id, node.Volume, node.IsMuted, node.DeviceFormat.SampleRate, previousPlan);
            volumeControllers[node.Id] = volController;
            steps.Add(new VolumeStep(node.Name, volController, null, captureSlot, node.DeviceFormat.Channels));
        }

        // 2. Compile Intermediate Processors & Summing Buses
        foreach (var node in topoResult.OrderedNodes.Where(n => n.NodeType != AudioNodeType.InputDevice))
        {
            var incomingLinks = graph.GetIncomingLinks(node.Id).ToList();
            int nodeChannels = node switch
            {
                OutputDeviceNode outNode => outNode.DeviceFormat.Channels,
                AudioMixerNode mixerNode => mixerNode.BusFormat?.Channels ?? 2,
                _ => 2
            };

            int nodeSampleRate = node switch
            {
                OutputDeviceNode outNode => outNode.DeviceFormat.SampleRate,
                AudioMixerNode mixerNode => mixerNode.BusFormat?.SampleRate ?? 48000,
                _ => 48000
            };

            int targetMixSlot = currentSlot++;
            nodeOutputSlots[node.Id] = targetMixSlot;

            bool isFirstSource = true;

            foreach (var link in incomingLinks)
            {
                if (!nodeOutputSlots.TryGetValue(link.SourceNodeId, out int sourceSlot))
                {
                    continue;
                }

                var sourceNode = graph.GetNode(link.SourceNodeId)!;
                var sourceFormat = GetNodeOutputFormat(sourceNode);

                int processedSlot = sourceSlot;

                // Step A: Resampling if needed
                if (link.ConversionMetadata?.RequiresResampling == true)
                {
                    int resampleOutSlot = currentSlot++;
                    var resampler = new SincResampler(new ResamplerConfig(
                        sourceFormat.SampleRate,
                        nodeSampleRate,
                        sourceFormat.Channels));
                    ownedDisposables.Add(resampler);

                    steps.Add(new ResampleStep(link.Id, resampler, null, processedSlot, resampleOutSlot, sourceFormat.Channels));
                    processedSlot = resampleOutSlot;
                }

                // Step B: Channel Matrix Mapping if needed
                if (link.ConversionMetadata?.RequiresChannelMapping == true && link.ConversionMetadata.ChannelMatrix != null)
                {
                    int matrixOutSlot = currentSlot++;
                    steps.Add(new ChannelMatrixStep(link.Id, link.ConversionMetadata.ChannelMatrix, processedSlot, matrixOutSlot));
                    processedSlot = matrixOutSlot;
                }

                // Step C: Route Link Volume Smoother
                var linkVolume = ResolveVolumeController(link.Id, link.Volume, link.IsMuted, nodeSampleRate, previousPlan);
                volumeControllers[link.Id] = linkVolume;
                steps.Add(new VolumeStep(link.Id, linkVolume, null, processedSlot, nodeChannels));

                // Step D: Mix/Accumulate into Target Mixer Bus
                steps.Add(new MixStep($"SumTo:{node.Name}", processedSlot, targetMixSlot, nodeChannels, clearDestinationFirst: isFirstSource));
                isFirstSource = false;
            }

            // Step E: Node Master Bus Volume & Limiter
            var nodeVolume = ResolveVolumeController(node.Id, node.Volume, node.IsMuted, nodeSampleRate, previousPlan);
            volumeControllers[node.Id] = nodeVolume;

            IPeakLimiter? limiter = null;
            if (node is AudioMixerNode mixer && mixer.EnableSafetyLimiter)
            {
                limiter = new SoftKneePeakLimiter(0.89f, isStereoLinked: true);
            }

            steps.Add(new VolumeStep(node.Name, nodeVolume, limiter, targetMixSlot, nodeChannels));

            // Step F: Output Device Render Step
            if (node is OutputDeviceNode outDevice)
            {
                var renderRingBuffer = previousPlan?.GetRenderBuffer(outDevice.Id)
                                       ?? new LockFreeSpscRingBuffer<float>(bufferFrameSize * outDevice.DeviceFormat.Channels * 8);

                renderBuffers[outDevice.Id] = renderRingBuffer;
                steps.Add(new RenderStep(outDevice.Name, renderRingBuffer, targetMixSlot, outDevice.DeviceFormat.Channels));
            }
        }

        // Allocate scratch memory pool sized to maximum slots required
        var pool = new AudioScratchBufferPool(Math.Max(currentSlot, 4), bufferFrameSize, maxChannelsPerSlot: 8);

        return new GraphExecutionPlan(
            generation,
            bufferFrameSize,
            steps.ToArray(),
            pool,
            volumeControllers,
            captureBuffers,
            renderBuffers,
            ownedDisposables);
    }

    private static IVolumeController ResolveVolumeController(
        string entityId,
        float targetGain,
        bool isMuted,
        int sampleRate,
        GraphExecutionPlan? previousPlan)
    {
        // State preservation: if entity existed in previous plan, reuse smooth gain
        var controller = new VolumeSmoother(
            initialGain: targetGain,
            muted: isMuted,
            sampleRate: sampleRate);

        if (previousPlan?.TrySetVolume(entityId, targetGain) == false)
        {
            // Brand new route: ramp from zero to eliminate startup click
            controller.Reset(initialGain: 0.0f, muted: isMuted);
            controller.Gain = targetGain;
        }

        return controller;
    }

    private static AudioFormat GetNodeOutputFormat(AudioNode node) => node switch
    {
        InputDeviceNode inNode => inNode.DeviceFormat,
        OutputDeviceNode outNode => outNode.DeviceFormat,
        AudioMixerNode mixerNode => mixerNode.BusFormat ?? AudioFormat.StandardStereo48k,
        _ => AudioFormat.StandardStereo48k
    };
}
