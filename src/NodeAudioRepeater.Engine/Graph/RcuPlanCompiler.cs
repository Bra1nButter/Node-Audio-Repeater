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
/// Split across:
/// - RcuPlanCompiler.cs (Core topological compilation pipeline)
/// - RcuPlanCompiler.Helpers.cs (ChannelMatrix factory, VolumeSmoother state handoff & ClearSlotStep)
/// </summary>
public sealed partial class RcuPlanCompiler
{
    private readonly QualityModeResolver _qualityResolver = new();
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

        var connectedOutNode = topoResult.OrderedNodes
            .OfType<OutputDeviceNode>()
            .FirstOrDefault(n => graph.GetIncomingLinks(n.Id).Any())
            ?? topoResult.OrderedNodes.OfType<OutputDeviceNode>().FirstOrDefault();

        int masterSampleRate = connectedOutNode?.DeviceFormat.SampleRate
            ?? topoResult.OrderedNodes.OfType<InputDeviceNode>().FirstOrDefault()?.DeviceFormat.SampleRate
            ?? 48000;

        var resolvedNodeFormats = ResolveNodeFormats(graph, topoResult.OrderedNodes);

        int maxSampleRate = resolvedNodeFormats.Values.Select(f => f.SampleRate).DefaultIfEmpty(48000).Max();
        int minSampleRate = resolvedNodeFormats.Values.Select(f => f.SampleRate).DefaultIfEmpty(48000).Min();
        double maxRateScale = Math.Max(1.0, (double)maxSampleRate / Math.Max(8000, Math.Min(masterSampleRate, minSampleRate)));

        int maxScratchFramesPerBuffer = (int)Math.Ceiling(Math.Max(safeBufferFrames * 4, 4096) * maxRateScale) + 64;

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
            var inFormat = resolvedNodeFormats[node.Id];
            int requiredCapCapacity = Math.Max(safeBufferFrames * 16, 16384) * inFormat.Channels;
            var prevCapBuffer = previousPlan?.GetCaptureBuffer(node.Id);
            var ringBuffer = (prevCapBuffer != null && prevCapBuffer.Capacity >= requiredCapCapacity)
                ? prevCapBuffer
                : new LockFreeSpscRingBuffer<float>(requiredCapCapacity);

            captureBuffers[node.Id] = ringBuffer;

            int captureSlot = currentSlot++;
            nodeOutputSlots[node.Id] = captureSlot;

            var captureStep = new CaptureStep(
                node.Name,
                ringBuffer,
                captureSlot,
                inFormat.Channels,
                inFormat.SampleRate,
                masterSampleRate)
            {
                EnableXrunProtection = EnableXrunProtection
            };
            steps.Add(captureStep);

            var volController = ResolveVolumeController(node.Id, node.Volume, node.IsMuted, inFormat.SampleRate, previousPlan);
            volumeControllers[node.Id] = volController;
            var volStep = new VolumeStep(node.Name, volController, null, captureSlot, inFormat.Channels);
            nodeVolumeSteps[node.Id] = volStep;
            steps.Add(volStep);
        }

        // 2. Compile Intermediate Processors & Summing Buses
        foreach (var node in topoResult.OrderedNodes.Where(n => n.NodeType != AudioNodeType.InputDevice))
        {
            var incomingLinks = graph.GetIncomingLinks(node.Id).ToList();
            var targetFormat = resolvedNodeFormats[node.Id];
            int nodeChannels = targetFormat.Channels;
            int nodeSampleRate = targetFormat.SampleRate;

            int targetMixSlot = currentSlot++;
            nodeOutputSlots[node.Id] = targetMixSlot;

            bool isFirstSource = true;

            foreach (var link in incomingLinks)
            {
                if (!nodeOutputSlots.TryGetValue(link.SourceNodeId, out int sourceSlot))
                {
                    continue;
                }

                var sourceFormat = resolvedNodeFormats[link.SourceNodeId];
                int processedSlot = sourceSlot;
                int currentChannels = sourceFormat.Channels;

                // Step A: Resampling whenever source sample rate != target node sample rate
                if (sourceFormat.SampleRate != nodeSampleRate)
                {
                    int resampleOutSlot = currentSlot++;
                    ISincResampler resampler;
                    if (previousPlan != null && previousPlan.TryGetResampler(link.Id, out var existingResampler) &&
                        existingResampler is SincResampler sinc &&
                        sinc.SourceSampleRate == sourceFormat.SampleRate &&
                        sinc.TargetSampleRate == nodeSampleRate &&
                        sinc.Channels == currentChannels)
                    {
                        resampler = sinc;
                    }
                    else
                    {
                        resampler = new SincResampler(new ResamplerConfig(
                            sourceFormat.SampleRate,
                            nodeSampleRate,
                            currentChannels));
                    }

                    resamplers[link.Id] = resampler;
                    ownedDisposables.Add((IDisposable)resampler);

                    steps.Add(new ResampleStep(
                        link.Id,
                        resampler,
                        null,
                        processedSlot,
                        resampleOutSlot,
                        currentChannels,
                        nodeSampleRate,
                        masterSampleRate));
                    processedSlot = resampleOutSlot;
                }

                // Step B: Channel Matrix Mapping
                bool needsChannelMap = currentChannels != nodeChannels || link.ConversionMetadata?.ChannelMatrix != null;
                if (needsChannelMap)
                {
                    var matrix = (link.ConversionMetadata?.ChannelMatrix != null &&
                                  link.ConversionMetadata.ChannelMatrix.InputChannels == currentChannels &&
                                  link.ConversionMetadata.ChannelMatrix.OutputChannels == nodeChannels)
                        ? link.ConversionMetadata.ChannelMatrix
                        : CreateChannelMatrix(currentChannels, nodeChannels);

                    int matrixOutSlot = currentSlot++;
                    steps.Add(new ChannelMatrixStep(link.Id, matrix, processedSlot, matrixOutSlot));
                    processedSlot = matrixOutSlot;
                    currentChannels = nodeChannels;
                }

                // Ensure dedicated link scratch slot (Fan-out isolation)
                if (processedSlot == sourceSlot)
                {
                    int isolatedSlot = currentSlot++;
                    steps.Add(new MixStep($"Isolate:{link.Id}", sourceSlot, isolatedSlot, currentChannels, clearDestinationFirst: true));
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

            if (isFirstSource)
            {
                steps.Add(new ClearSlotStep(node.Name, targetMixSlot, nodeChannels, nodeSampleRate, masterSampleRate));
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
                int requiredRenCapacity = Math.Max(safeBufferFrames * 16, 16384) * outDevice.DeviceFormat.Channels;
                var prevRenBuffer = previousPlan?.GetRenderBuffer(outDevice.Id);
                var renderRingBuffer = (prevRenBuffer != null && prevRenBuffer.Capacity >= requiredRenCapacity)
                    ? prevRenBuffer
                    : new LockFreeSpscRingBuffer<float>(requiredRenCapacity);

                renderBuffers[outDevice.Id] = renderRingBuffer;
                steps.Add(new RenderStep(outDevice.Name, renderRingBuffer, targetMixSlot, outDevice.DeviceFormat.Channels));
            }
        }

        var pool = new AudioScratchBufferPool(Math.Max(currentSlot, 4), maxScratchFramesPerBuffer, maxChannelsPerSlot: 8);

        return new GraphExecutionPlan(
            generation,
            safeBufferFrames * 4 < 4096 ? 4096 : safeBufferFrames * 4,
            steps.ToArray(),
            pool,
            volumeControllers,
            captureBuffers,
            renderBuffers,
            ownedDisposables,
            resamplers,
            nodeVolumeSteps);
    }
}