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

    public bool EnableXrunProtection { get; set; } = true;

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

        int safeBufferFrames = Math.Clamp(bufferFrameSize > 0 ? bufferFrameSize : 128, 16, 8192);
        // Ensure scratch pool can handle both the configured quantum and large WASAPI Shared Mode callbacks (up to 4096 frames)
        int maxScratchFramesPerBuffer = Math.Max(safeBufferFrames * 4, 4096);

        long generation = Interlocked.Increment(ref _generationCounter);
        var steps = new List<IGraphExecutionStep>();
        var ownedDisposables = new List<IDisposable>();
        var volumeControllers = new Dictionary<string, IVolumeController>(StringComparer.OrdinalIgnoreCase);
        var resamplers = new Dictionary<string, ISincResampler>(StringComparer.OrdinalIgnoreCase);
        var captureBuffers = new Dictionary<string, LockFreeSpscRingBuffer<float>>(StringComparer.OrdinalIgnoreCase);
        var renderBuffers = new Dictionary<string, LockFreeSpscRingBuffer<float>>(StringComparer.OrdinalIgnoreCase);
        var nodeVolumeSteps = new Dictionary<string, VolumeStep>(StringComparer.OrdinalIgnoreCase);

        int currentSlot = 0;
        var nodeOutputSlots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // 1. Compile Input Capture Nodes
        foreach (var node in topoResult.OrderedNodes.OfType<InputDeviceNode>())
        {
            // Ensure ring buffer is large enough for WASAPI Shared Mode bursts (at least 8192 frames per channel)
            int requiredCapCapacity = Math.Max(safeBufferFrames * 16, 8192) * node.DeviceFormat.Channels;
            var prevCapBuffer = previousPlan?.GetCaptureBuffer(node.Id);
            var ringBuffer = (prevCapBuffer != null && prevCapBuffer.Capacity >= requiredCapCapacity)
                ? prevCapBuffer
                : new LockFreeSpscRingBuffer<float>(requiredCapCapacity);

            captureBuffers[node.Id] = ringBuffer;

            int captureSlot = currentSlot++;
            nodeOutputSlots[node.Id] = captureSlot;

            var captureStep = new CaptureStep(node.Name, ringBuffer, captureSlot, node.DeviceFormat.Channels)
            {
                EnableXrunProtection = EnableXrunProtection
            };
            steps.Add(captureStep);

            // Per-node volume controller
            var volController = ResolveVolumeController(node.Id, node.Volume, node.IsMuted, node.DeviceFormat.SampleRate, previousPlan);
            volumeControllers[node.Id] = volController;
            var volStep = new VolumeStep(node.Name, volController, null, captureSlot, node.DeviceFormat.Channels);
            nodeVolumeSteps[node.Id] = volStep;
            steps.Add(volStep);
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
                    ISincResampler resampler;
                    if (previousPlan != null && previousPlan.TryGetResampler(link.Id, out var existingResampler) &&
                        existingResampler is SincResampler sinc &&
                        sinc.SourceSampleRate == sourceFormat.SampleRate &&
                        sinc.TargetSampleRate == nodeSampleRate &&
                        sinc.Channels == sourceFormat.Channels)
                    {
                        resampler = sinc;
                    }
                    else
                    {
                        resampler = new SincResampler(new ResamplerConfig(
                            sourceFormat.SampleRate,
                            nodeSampleRate,
                            sourceFormat.Channels));
                    }

                    resamplers[link.Id] = resampler;
                    ownedDisposables.Add((IDisposable)resampler);

                    IWatermarkController? watermark = null;
                    if (EnableXrunProtection)
                    {
                        double nominalRatio = (double)sourceFormat.SampleRate / nodeSampleRate;
                        watermark = new WatermarkController(new WatermarkConfig(
                            BufferCapacityFrames: Math.Max(safeBufferFrames * 16, 8192),
                            NominalRatio: nominalRatio));
                    }

                    steps.Add(new ResampleStep(link.Id, resampler, watermark, processedSlot, resampleOutSlot, sourceFormat.Channels));
                    processedSlot = resampleOutSlot;
                }

                // Step B: Channel Matrix Mapping if needed
                if (link.ConversionMetadata?.RequiresChannelMapping == true && link.ConversionMetadata.ChannelMatrix != null)
                {
                    int matrixOutSlot = currentSlot++;
                    steps.Add(new ChannelMatrixStep(link.Id, link.ConversionMetadata.ChannelMatrix, processedSlot, matrixOutSlot));
                    processedSlot = matrixOutSlot;
                }

                // Ensure dedicated link scratch slot (Fan-out isolation)
                if (processedSlot == sourceSlot)
                {
                    int isolatedSlot = currentSlot++;
                    steps.Add(new MixStep($"Isolate:{link.Id}", sourceSlot, isolatedSlot, sourceFormat.Channels, clearDestinationFirst: true));
                    processedSlot = isolatedSlot;
                }

                // Step C: Route Link Volume Smoother
                var linkVolume = ResolveVolumeController(link.Id, link.Volume, link.IsMuted, nodeSampleRate, previousPlan);
                volumeControllers[link.Id] = linkVolume;
                steps.Add(new VolumeStep(link.Id, linkVolume, null, processedSlot, nodeChannels));

                // Step D: Mix/Accumulate into Target Mixer Bus
                steps.Add(new MixStep($"SumTo:{node.Name}", processedSlot, targetMixSlot, nodeChannels, clearDestinationFirst: isFirstSource));
                isFirstSource = false;
            }

            // If a node has no incoming links, ensure its mix slot is cleared to silence
            if (isFirstSource)
            {
                steps.Add(new ClearSlotStep(node.Name, targetMixSlot, nodeChannels));
            }

            // Step E: Node Master Bus Volume & Limiter
            var nodeVolume = ResolveVolumeController(node.Id, node.Volume, node.IsMuted, nodeSampleRate, previousPlan);
            volumeControllers[node.Id] = nodeVolume;

            IPeakLimiter? limiter = null;
            if (node is AudioMixerNode mixer && mixer.EnableSafetyLimiter)
            {
                limiter = new SoftKneePeakLimiter(0.89f, isStereoLinked: true);
            }

            var nodeVolStep = new VolumeStep(node.Name, nodeVolume, limiter, targetMixSlot, nodeChannels);
            nodeVolumeSteps[node.Id] = nodeVolStep;
            steps.Add(nodeVolStep);

            // Step F: Output Device Render Step
            if (node is OutputDeviceNode outDevice)
            {
                int requiredRenCapacity = Math.Max(safeBufferFrames * 16, 8192) * outDevice.DeviceFormat.Channels;
                var prevRenBuffer = previousPlan?.GetRenderBuffer(outDevice.Id);
                var renderRingBuffer = (prevRenBuffer != null && prevRenBuffer.Capacity >= requiredRenCapacity)
                    ? prevRenBuffer
                    : new LockFreeSpscRingBuffer<float>(requiredRenCapacity);

                renderBuffers[outDevice.Id] = renderRingBuffer;
                steps.Add(new RenderStep(outDevice.Name, renderRingBuffer, targetMixSlot, outDevice.DeviceFormat.Channels));
            }
        }

        // Allocate scratch memory pool sized to maximum slots and safe frame quantum
        var pool = new AudioScratchBufferPool(Math.Max(currentSlot, 4), maxScratchFramesPerBuffer, maxChannelsPerSlot: 8);

        return new GraphExecutionPlan(
            generation,
            maxScratchFramesPerBuffer,
            steps.ToArray(),
            pool,
            volumeControllers,
            captureBuffers,
            renderBuffers,
            ownedDisposables,
            resamplers,
            nodeVolumeSteps);
    }

    private sealed class ClearSlotStep : IGraphExecutionStep
    {
        private readonly int _slot;
        private readonly int _channels;
        public string StepName { get; }

        public ClearSlotStep(string nodeName, int slot, int channels)
        {
            StepName = $"Clear:{nodeName}";
            _slot = slot;
            _channels = channels;
        }

        public void Execute(GraphExecutionContext context)
        {
            context.Pool.ClearSlot(_slot, context.FrameCount * _channels);
        }
    }

    private static IVolumeController ResolveVolumeController(
        string entityId,
        float targetGain,
        bool isMuted,
        int sampleRate,
        GraphExecutionPlan? previousPlan)
    {
        if (previousPlan != null && previousPlan.TryGetVolumeController(entityId, out var prevController) && prevController != null)
        {
            var controller = new VolumeSmoother(
                initialGain: prevController.CurrentGain,
                muted: isMuted,
                sampleRate: sampleRate);
            controller.Gain = targetGain;
            return controller;
        }
        else
        {
            var controller = new VolumeSmoother(
                initialGain: 0.0f,
                muted: isMuted,
                sampleRate: sampleRate);
            controller.Gain = targetGain;
            return controller;
        }
    }

    private static AudioFormat GetNodeOutputFormat(AudioNode node) => node switch
    {
        InputDeviceNode inNode => inNode.DeviceFormat,
        OutputDeviceNode outNode => outNode.DeviceFormat,
        AudioMixerNode mixerNode => mixerNode.BusFormat ?? AudioFormat.StandardStereo48k,
        _ => AudioFormat.StandardStereo48k
    };
}