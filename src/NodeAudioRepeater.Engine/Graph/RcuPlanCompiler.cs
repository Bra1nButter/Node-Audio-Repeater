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
/// Resolves QualityMode (AutoBestSource / AutoWorstSource / Manual) across nodes, dynamically inserts
/// SincResampler and ChannelMatrix steps whenever formats differ, and scales scratch buffer capacity
/// for multi-rate graphs up to 192kHz.
/// </summary>
public sealed class RcuPlanCompiler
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

        // Determine master clock sample rate from first connected OutputDeviceNode (or fallback to first node / 48000)
        var connectedOutNode = topoResult.OrderedNodes
            .OfType<OutputDeviceNode>()
            .FirstOrDefault(n => graph.GetIncomingLinks(n.Id).Any())
            ?? topoResult.OrderedNodes.OfType<OutputDeviceNode>().FirstOrDefault();

        int masterSampleRate = connectedOutNode?.DeviceFormat.SampleRate
            ?? topoResult.OrderedNodes.OfType<InputDeviceNode>().FirstOrDefault()?.DeviceFormat.SampleRate
            ?? 48000;

        // Pre-resolve effective AudioFormat for every node in topological order
        var resolvedNodeFormats = new Dictionary<string, AudioFormat>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in topoResult.OrderedNodes)
        {
            switch (node)
            {
                case InputDeviceNode inNode:
                    resolvedNodeFormats[node.Id] = inNode.DeviceFormat;
                    break;

                case OutputDeviceNode outNode:
                    resolvedNodeFormats[node.Id] = outNode.DeviceFormat;
                    break;

                case AudioMixerNode mixerNode:
                    var incomingSourceFormats = graph.GetIncomingLinks(mixerNode.Id)
                        .Select(l => resolvedNodeFormats.GetValueOrDefault(l.SourceNodeId))
                        .Where(f => f != null)
                        .Cast<AudioFormat>()
                        .ToList();

                    if (mixerNode.QualityMode != QualityMode.Manual && incomingSourceFormats.Count > 0 && mixerNode.BusFormat == null)
                    {
                        var resolved = _qualityResolver.Resolve(mixerNode.QualityMode, incomingSourceFormats, mixerNode.BusFormat);
                        resolvedNodeFormats[node.Id] = resolved;
                    }
                    else
                    {
                        resolvedNodeFormats[node.Id] = mixerNode.BusFormat ?? _qualityResolver.Resolve(mixerNode.QualityMode, incomingSourceFormats, AudioFormat.StandardStereo48k);
                    }
                    break;

                default:
                    resolvedNodeFormats[node.Id] = AudioFormat.StandardStereo48k;
                    break;
            }
        }

        int maxSampleRate = resolvedNodeFormats.Values.Select(f => f.SampleRate).DefaultIfEmpty(48000).Max();
        int minSampleRate = resolvedNodeFormats.Values.Select(f => f.SampleRate).DefaultIfEmpty(48000).Min();
        double maxRateScale = Math.Max(1.0, (double)maxSampleRate / Math.Max(8000, Math.Min(masterSampleRate, minSampleRate)));

        // Ensure scratch pool can hold scaled multi-rate frames (e.g. 192kHz relative to 44.1kHz) and WASAPI Shared Mode bursts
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

                // Step B: Channel Matrix Mapping whenever channel counts differ or a custom matrix is specified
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

    private static ChannelMatrix CreateChannelMatrix(int inCh, int outCh)
    {
        if (inCh == outCh) return ChannelMatrix.CreateIdentity(inCh);
        if (inCh == 2 && outCh == 1) return ChannelMatrix.CreateStereoToMono();
        if (inCh == 1 && outCh == 2) return ChannelMatrix.CreateMonoToStereo();
        if (inCh == 6 && outCh == 2) return ChannelMatrix.Create5Point1ToStereo();
        if (inCh == 8 && outCh == 2) return ChannelMatrix.Create7Point1ToStereo();
        if (inCh == 8 && outCh == 6) return ChannelMatrix.Create7Point1To5Point1();
        if (inCh == 2 && outCh == 6) return ChannelMatrix.CreateStereoTo5Point1(distributeSurrounds: true);

        float[] weights = new float[inCh * outCh];
        int min = Math.Min(inCh, outCh);
        for (int i = 0; i < min; i++) weights[i * inCh + i] = 1.0f;
        if (outCh > inCh && inCh == 1)
        {
            for (int r = 0; r < outCh; r++) weights[r] = 1.0f;
        }
        return new ChannelMatrix(inCh, outCh, weights);
    }

    private sealed class ClearSlotStep : IGraphExecutionStep
    {
        private readonly int _slot;
        private readonly int _channels;
        private readonly int _nodeSampleRate;
        private readonly int _masterSampleRate;
        public string StepName { get; }

        public ClearSlotStep(string nodeName, int slot, int channels, int nodeSampleRate, int masterSampleRate)
        {
            StepName = $"Clear:{nodeName}";
            _slot = slot;
            _channels = Math.Max(1, channels);
            _nodeSampleRate = nodeSampleRate > 0 ? nodeSampleRate : 48000;
            _masterSampleRate = masterSampleRate > 0 ? masterSampleRate : 48000;
        }

        public void Execute(GraphExecutionContext context)
        {
            int frames = (_nodeSampleRate == _masterSampleRate)
                ? context.FrameCount
                : Math.Max(1, (int)Math.Round(context.FrameCount * ((double)_nodeSampleRate / _masterSampleRate)));
            int maxFrames = context.Pool.SlotCapacityFloats / _channels;
            if (frames > maxFrames) frames = maxFrames;
            context.SetSlotFrames(_slot, frames);
            context.Pool.ClearSlot(_slot, frames * _channels);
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
}