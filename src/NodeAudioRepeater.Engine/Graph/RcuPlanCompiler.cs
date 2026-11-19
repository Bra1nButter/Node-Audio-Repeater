using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Engine.Graph.Steps;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Compiles the mutable AudioRoutingGraphModel into an immutable GraphExecutionPlan.
/// Sizes scratch slots and ring buffers safely from per-node buffer settings (up to 2048+ frames) and sample rates.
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

        bool hasLinks = graph.Links.Count > 0;
        bool includeUnlinkedNodes = !hasLinks && topoResult.OrderedNodes.Count <= 2;

        var activeNodes = topoResult.OrderedNodes
            .Where(n => includeUnlinkedNodes ||
                        graph.GetIncomingLinks(n.Id).Any() ||
                        graph.GetOutgoingLinks(n.Id).Any())
            .ToList();

        var resolvedNodeFormats = ResolveNodeFormats(graph, topoResult.OrderedNodes);

        var connectedOutNode = activeNodes
            .OfType<OutputDeviceNode>()
            .FirstOrDefault(n => !n.IsMuted && graph.GetIncomingLinks(n.Id).Any())
            ?? activeNodes.OfType<OutputDeviceNode>().FirstOrDefault(n => graph.GetIncomingLinks(n.Id).Any())
            ?? activeNodes.OfType<OutputDeviceNode>().FirstOrDefault();

        int masterSampleRate = (connectedOutNode != null && resolvedNodeFormats.TryGetValue(connectedOutNode.Id, out var masterOutFmt))
            ? masterOutFmt.SampleRate
            : activeNodes.OfType<InputDeviceNode>().FirstOrDefault()?.DeviceFormat.SampleRate
              ?? 48000;

        int maxNodeBufferFrames = activeNodes
            .Select(n => n switch
            {
                InputDeviceNode inN => inN.StreamConfig.BufferFrameSize,
                OutputDeviceNode outN => outN.StreamConfig.BufferFrameSize,
                _ => safeBufferFrames
            })
            .DefaultIfEmpty(safeBufferFrames)
            .Max();

        int effectiveMaxBuffer = Math.Max(safeBufferFrames, maxNodeBufferFrames);

        int maxSampleRate = activeNodes.Select(n => resolvedNodeFormats[n.Id].SampleRate).DefaultIfEmpty(48000).Max();
        int minSampleRate = activeNodes.Select(n => resolvedNodeFormats[n.Id].SampleRate).DefaultIfEmpty(48000).Min();
        int maxChannels = Math.Max(2, activeNodes.Select(n => resolvedNodeFormats[n.Id].Channels).DefaultIfEmpty(2).Max());
        double maxRateScale = Math.Max(1.0, (double)maxSampleRate / Math.Max(8000, Math.Min(masterSampleRate, minSampleRate)));

        int maxQuantumFrames = Math.Clamp(Math.Max(effectiveMaxBuffer * 2, safeBufferFrames * 4), 512, 4096);
        int maxScratchFramesPerBuffer = (int)Math.Ceiling(maxQuantumFrames * maxRateScale) + 32;

        long generation = Interlocked.Increment(ref _generationCounter);
        var steps = new List<IGraphExecutionStep>();
        var ownedDisposables = new List<IDisposable>();
        var volumeControllers = new Dictionary<string, IVolumeController>(StringComparer.OrdinalIgnoreCase);
        var resamplers = new Dictionary<string, ISincResampler>(StringComparer.OrdinalIgnoreCase);
        var captureBuffers = new Dictionary<string, LockFreeSpscRingBuffer<float>>(StringComparer.OrdinalIgnoreCase);
        var renderBuffers = new Dictionary<string, LockFreeSpscRingBuffer<float>>(StringComparer.OrdinalIgnoreCase);
        var nodeVolumeSteps = new Dictionary<string, VolumeStep>(StringComparer.OrdinalIgnoreCase);
        var captureSteps = new Dictionary<string, CaptureStep>(StringComparer.OrdinalIgnoreCase);
        var renderAdapters = new Dictionary<string, RenderOutputClockAdapter>(StringComparer.OrdinalIgnoreCase);

        int currentSlot = 0;
        var nodeOutputSlots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in activeNodes.OfType<InputDeviceNode>())
        {
            var inFormat = resolvedNodeFormats[node.Id];
            int nodeBuf = Math.Max(node.StreamConfig.BufferFrameSize, safeBufferFrames);
            int minCapFrames = Math.Max(8192, (int)Math.Ceiling(inFormat.SampleRate * 0.17));
            int requiredCapCapacity = Math.Max(nodeBuf * 8, minCapFrames) * inFormat.Channels;
            var prevCapBuffer = previousPlan?.GetCaptureBuffer(node.Id);
            var ringBuffer = (prevCapBuffer != null &&
                              prevCapBuffer.Capacity >= requiredCapCapacity &&
                              prevCapBuffer.Alignment == inFormat.Channels)
                ? prevCapBuffer
                : new LockFreeSpscRingBuffer<float>(requiredCapCapacity, inFormat.Channels);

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
                EnableXrunProtection = EnableXrunProtection,
                EnableDriftCompensation = EnableXrunProtection
            };
            captureSteps[node.Id] = captureStep;
            steps.Add(captureStep);

            var volController = ResolveVolumeController(node.Id, node.Volume, node.IsMuted, inFormat.SampleRate, previousPlan, node.MaxVolume);
            volumeControllers[node.Id] = volController;
            var volStep = new VolumeStep(node.Name, volController, null, captureSlot, inFormat.Channels);
            nodeVolumeSteps[node.Id] = volStep;
            steps.Add(volStep);
        }

        foreach (var node in activeNodes.Where(n => n.NodeType != AudioNodeType.InputDevice))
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

                if (sourceFormat.SampleRate != nodeSampleRate)
                {
                    int resampleOutSlot = currentSlot++;
                    ISincResampler resampler;
                    bool isFreshResampler;
                    if (previousPlan != null && previousPlan.TryGetResampler(link.Id, out var existingResampler) &&
                        existingResampler is SincResampler sinc &&
                        sinc.SourceSampleRate == sourceFormat.SampleRate &&
                        sinc.TargetSampleRate == nodeSampleRate &&
                        sinc.Channels == currentChannels)
                    {
                        resampler = sinc;
                        isFreshResampler = false;
                    }
                    else
                    {
                        resampler = new SincResampler(new ResamplerConfig(
                            sourceFormat.SampleRate,
                            nodeSampleRate,
                            currentChannels));
                        isFreshResampler = true;
                        ownedDisposables.Add(resampler);
                    }

                    resamplers[link.Id] = resampler;

                    steps.Add(new ResampleStep(
                        link.Id,
                        resampler,
                        null,
                        processedSlot,
                        resampleOutSlot,
                        currentChannels,
                        nodeSampleRate,
                        masterSampleRate,
                        isFreshResampler));
                    processedSlot = resampleOutSlot;
                }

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

                if (processedSlot == sourceSlot)
                {
                    int isolatedSlot = currentSlot++;
                    steps.Add(new MixStep($"Isolate:{link.Id}", sourceSlot, isolatedSlot, currentChannels, clearDestinationFirst: true));
                    processedSlot = isolatedSlot;
                }

                var linkVolume = ResolveVolumeController(link.Id, link.Volume, link.IsMuted, nodeSampleRate, previousPlan, 2.0f);
                volumeControllers[link.Id] = linkVolume;
                steps.Add(new VolumeStep(link.Id, linkVolume, null, processedSlot, nodeChannels));

                steps.Add(new MixStep($"SumTo:{node.Name}", processedSlot, targetMixSlot, nodeChannels, clearDestinationFirst: isFirstSource));
                isFirstSource = false;
            }

            if (isFirstSource)
            {
                steps.Add(new ClearSlotStep(node.Name, targetMixSlot, nodeChannels, nodeSampleRate, masterSampleRate));
            }

            var nodeVolume = ResolveVolumeController(node.Id, node.Volume, node.IsMuted, nodeSampleRate, previousPlan, node.MaxVolume);
            volumeControllers[node.Id] = nodeVolume;

            IPeakLimiter? limiter = null;
            bool enableKeepAlive = false;
            if (node is AudioMixerNode mixer)
            {
                if (mixer.EnableSafetyLimiter)
                {
                    limiter = new SoftKneePeakLimiter(0.89f, isStereoLinked: true);
                }
                enableKeepAlive = mixer.EnableKeepAlive;
            }
            else if (node is OutputDeviceNode && incomingLinks.Count > 1)
            {
                limiter = new SoftKneePeakLimiter(0.95f, isStereoLinked: true);
            }

            var nodeVolStep = new VolumeStep(node.Name, nodeVolume, limiter, targetMixSlot, nodeChannels, enableKeepAlive);
            nodeVolumeSteps[node.Id] = nodeVolStep;
            steps.Add(nodeVolStep);

            if (node is OutputDeviceNode outDevice)
            {
                int nodeBuf = Math.Max(outDevice.StreamConfig.BufferFrameSize, safeBufferFrames);
                int minRenFrames = Math.Max(8192, (int)Math.Ceiling(nodeSampleRate * 0.17));
                int requiredRenCapacity = Math.Max(nodeBuf * 8, minRenFrames) * nodeChannels;
                var prevRenBuffer = previousPlan?.GetRenderBuffer(outDevice.Id);
                var renderRingBuffer = (prevRenBuffer != null &&
                                        prevRenBuffer.Capacity >= requiredRenCapacity &&
                                        prevRenBuffer.Alignment == nodeChannels)
                    ? prevRenBuffer
                    : new LockFreeSpscRingBuffer<float>(requiredRenCapacity, nodeChannels);

                renderBuffers[outDevice.Id] = renderRingBuffer;
                renderAdapters[outDevice.Id] = new RenderOutputClockAdapter(
                    outDevice.Name,
                    renderRingBuffer,
                    nodeChannels,
                    nodeSampleRate,
                    masterSampleRate)
                {
                    EnableDriftCompensation = EnableXrunProtection
                };

                steps.Add(new RenderStep(outDevice.Name, renderRingBuffer, targetMixSlot, nodeChannels)
                {
                    EnableXrunProtection = EnableXrunProtection
                });
            }
        }

        var pool = new AudioScratchBufferPool(Math.Max(currentSlot, 2), maxScratchFramesPerBuffer, maxChannelsPerSlot: maxChannels);
        ownedDisposables.Add(pool);

        return new GraphExecutionPlan(
            generation,
            maxQuantumFrames,
            steps.ToArray(),
            pool,
            volumeControllers,
            captureBuffers,
            renderBuffers,
            ownedDisposables,
            resamplers,
            nodeVolumeSteps,
            captureSteps,
            masterSampleRate,
            renderAdapters);
    }
}