using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph.Steps;

namespace NodeAudioRepeater.Engine.Graph;

public sealed partial class RcuPlanCompiler
{
    private Dictionary<string, AudioFormat> ResolveNodeFormats(
        AudioRoutingGraphModel graph,
        IReadOnlyList<AudioNode> orderedNodes)
    {
        var resolvedNodeFormats = new Dictionary<string, AudioFormat>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in orderedNodes)
        {
            switch (node)
            {
                case InputDeviceNode inNode:
                    resolvedNodeFormats[node.Id] = inNode.DeviceFormat;
                    break;

                case OutputDeviceNode outNode:
                    var incomingOutSources = graph.GetIncomingLinks(outNode.Id)
                        .Select(l => resolvedNodeFormats.GetValueOrDefault(l.SourceNodeId))
                        .Where(f => f != null)
                        .Cast<AudioFormat>()
                        .ToList();

                    resolvedNodeFormats[node.Id] = _qualityResolver.Resolve(
                        outNode.QualityMode,
                        incomingOutSources,
                        outNode.DeviceFormat);
                    break;

                case AudioMixerNode mixerNode:
                    var incomingSourceFormats = graph.GetIncomingLinks(mixerNode.Id)
                        .Select(l => resolvedNodeFormats.GetValueOrDefault(l.SourceNodeId))
                        .Where(f => f != null)
                        .Cast<AudioFormat>()
                        .ToList();

                    resolvedNodeFormats[node.Id] = _qualityResolver.Resolve(
                        mixerNode.QualityMode,
                        incomingSourceFormats,
                        mixerNode.BusFormat ?? AudioFormat.StandardStereo48k);
                    break;

                default:
                    resolvedNodeFormats[node.Id] = AudioFormat.StandardStereo48k;
                    break;
            }
        }

        return resolvedNodeFormats;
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

        var freshController = new VolumeSmoother(
            initialGain: 0.0f,
            muted: isMuted,
            sampleRate: sampleRate);
        freshController.Gain = targetGain;
        return freshController;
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
}