using System;
using System.Linq;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.Services;

public enum RoutingMutationKind
{
    TopologyOrFormatChanged = 0,
    GainOrMuteChanged = 1,
    MetadataOrLayoutChanged = 2
}

/// <summary>
/// Central hidden Single Source of Truth (SSoT) for the routing system.
/// Preserves per-node buffer modes (Global / Auto / Manual) and distinguishes structural mutations
/// from gain/mute/keep-alive or layout updates.
/// </summary>
public sealed class AudioRoutingStateStore
{
    private readonly QualityModeResolver _qualityModeResolver = new();
    private AudioRoutingGraphModel _graph = new();

    public event EventHandler<RoutingMutationKind>? StateChanged;

    public AudioRoutingGraphModel Graph => _graph;

    public void ReplaceGraph(AudioRoutingGraphModel newGraph)
    {
        ArgumentNullException.ThrowIfNull(newGraph);
        _graph = newGraph;
        RecalculateGraphState();
        NotifyStateChanged(RoutingMutationKind.TopologyOrFormatChanged);
    }

    public void Clear()
    {
        _graph.Clear();
        NotifyStateChanged(RoutingMutationKind.TopologyOrFormatChanged);
    }

    public void AddNode(AudioNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        _graph.AddNode(node);
        RecalculateGraphState();
        NotifyStateChanged(RoutingMutationKind.TopologyOrFormatChanged);
    }

    public bool RemoveNode(string nodeId)
    {
        if (_graph.RemoveNode(nodeId))
        {
            RecalculateGraphState();
            NotifyStateChanged(RoutingMutationKind.TopologyOrFormatChanged);
            return true;
        }
        return false;
    }

    public int DisconnectAllNodeLinks(string nodeId)
    {
        var links = _graph.GetIncomingLinks(nodeId)
            .Concat(_graph.GetOutgoingLinks(nodeId))
            .Select(l => l.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string linkId in links)
        {
            _graph.Disconnect(linkId);
        }

        if (links.Count > 0)
        {
            RecalculateGraphState();
            NotifyStateChanged(RoutingMutationKind.TopologyOrFormatChanged);
        }
        return links.Count;
    }

    public RouteLink? Connect(
        string sourceNodeId,
        string? sourcePortId,
        string targetNodeId,
        string? targetPortId,
        float volume = 1.0f,
        bool isMuted = false)
    {
        var parameters = new RouteParameters(Volume: volume, IsMuted: isMuted);
        RouteLink link;
        if (!string.IsNullOrWhiteSpace(sourcePortId) && !string.IsNullOrWhiteSpace(targetPortId))
        {
            link = _graph.Connect(sourceNodeId, sourcePortId, targetNodeId, targetPortId, parameters);
        }
        else
        {
            link = _graph.Connect(sourceNodeId, targetNodeId, parameters);
        }

        RecalculateGraphState();
        NotifyStateChanged(RoutingMutationKind.TopologyOrFormatChanged);
        return link;
    }

    public bool Disconnect(string linkId)
    {
        if (_graph.Disconnect(linkId))
        {
            RecalculateGraphState();
            NotifyStateChanged(RoutingMutationKind.TopologyOrFormatChanged);
            return true;
        }
        return false;
    }

    public RoutingMutationKind UpdateNodeFromViewModel(
        string nodeId,
        string name,
        double x,
        double y,
        float volume,
        bool isMuted,
        int sampleRate,
        int bitDepth,
        int channels,
        int bufferFrameSize,
        bool exclusiveMode,
        string deviceId,
        string deviceDisplayName,
        QualityMode qualityMode,
        bool enableLimiter,
        bool enableKeepAlive = false,
        bool notify = true,
        NodeBufferMode? bufferMode = null,
        int? manualBufferFrameSize = null)
    {
        var node = _graph.GetNode(nodeId);
        if (node == null) return RoutingMutationKind.MetadataOrLayoutChanged;

        float clampedVol = Math.Clamp(volume, 0.0f, node.MaxVolume);
        bool gainOrMuteChanged = Math.Abs(node.Volume - clampedVol) > 1e-5f || node.IsMuted != isMuted;

        node.Name = name;
        node.PositionX = x;
        node.PositionY = y;
        node.Volume = clampedVol;
        node.IsMuted = isMuted;

        int safeRate = sampleRate > 0 ? sampleRate : 48000;
        int safeBits = (bitDepth is 16 or 24 or 32) ? bitDepth : 32;
        int safeCh = Math.Clamp(channels, 1, 32);
        int safeBuf = Math.Clamp(bufferFrameSize, 16, 8192);
        int safeManualBuf = Math.Clamp(manualBufferFrameSize ?? safeBuf, 16, 8192);
        var encoding = safeBits == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
        var format = new AudioFormat(safeRate, safeBits, safeCh, encoding);

        bool formatOrHardwareChanged = false;

        switch (node)
        {
            case InputDeviceNode inNode:
                NodeBufferMode nextInMode = bufferMode ?? inNode.BufferMode;
                string newInAdapter = string.IsNullOrWhiteSpace(deviceDisplayName) ? name : deviceDisplayName;
                if (!string.Equals(inNode.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) ||
                    !Equals(inNode.DeviceFormat, format) ||
                    inNode.StreamConfig.BufferFrameSize != safeBuf ||
                    inNode.StreamConfig.ExclusiveMode != exclusiveMode ||
                    inNode.BufferMode != nextInMode)
                {
                    formatOrHardwareChanged = true;
                }
                inNode.DeviceId = deviceId;
                inNode.AdapterName = newInAdapter;
                inNode.DeviceFormat = format;
                inNode.BufferMode = nextInMode;
                inNode.ManualBufferFrameSize = safeManualBuf;
                inNode.StreamConfig = new AudioStreamConfig(safeBuf, exclusiveMode, safeRate, safeBits, safeCh);
                break;

            case OutputDeviceNode outNode:
                NodeBufferMode nextOutMode = bufferMode ?? outNode.BufferMode;
                string newOutAdapter = string.IsNullOrWhiteSpace(deviceDisplayName) ? name : deviceDisplayName;
                if (!string.Equals(outNode.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) ||
                    !Equals(outNode.DeviceFormat, format) ||
                    outNode.StreamConfig.BufferFrameSize != safeBuf ||
                    outNode.StreamConfig.ExclusiveMode != exclusiveMode ||
                    outNode.BufferMode != nextOutMode)
                {
                    formatOrHardwareChanged = true;
                }
                outNode.DeviceId = deviceId;
                outNode.AdapterName = newOutAdapter;
                outNode.DeviceFormat = format;
                outNode.BufferMode = nextOutMode;
                outNode.ManualBufferFrameSize = safeManualBuf;
                outNode.StreamConfig = new AudioStreamConfig(safeBuf, exclusiveMode, safeRate, safeBits, safeCh);
                break;

            case AudioMixerNode mixerNode:
                if (mixerNode.QualityMode != qualityMode ||
                    mixerNode.EnableSafetyLimiter != enableLimiter ||
                    !Equals(mixerNode.BusFormat, format))
                {
                    formatOrHardwareChanged = true;
                }
                if (mixerNode.EnableKeepAlive != enableKeepAlive)
                {
                    gainOrMuteChanged = true;
                }
                mixerNode.QualityMode = qualityMode;
                mixerNode.EnableSafetyLimiter = enableLimiter;
                mixerNode.EnableKeepAlive = enableKeepAlive;
                mixerNode.BusFormat = format;
                break;
        }

        if (formatOrHardwareChanged)
        {
            RecalculateGraphState();
        }

        var kind = formatOrHardwareChanged
            ? RoutingMutationKind.TopologyOrFormatChanged
            : (gainOrMuteChanged ? RoutingMutationKind.GainOrMuteChanged : RoutingMutationKind.MetadataOrLayoutChanged);

        if (notify)
        {
            NotifyStateChanged(kind);
        }

        return kind;
    }

    public void UpdateLinkParameters(string linkId, float volume, bool isMuted)
    {
        var link = _graph.GetLink(linkId);
        if (link == null) return;

        link.Volume = Math.Clamp(volume, 0.0f, 2.0f);
        link.IsMuted = isMuted;
        NotifyStateChanged(RoutingMutationKind.GainOrMuteChanged);
    }

    public void RecalculateGraphState()
    {
        var topo = _graph.GetTopologicalOrder();
        var orderedNodes = topo.Success ? topo.OrderedNodes : _graph.Nodes;

        foreach (var mixer in orderedNodes.OfType<AudioMixerNode>())
        {
            if (mixer.QualityMode == QualityMode.Manual)
                continue;

            var incomingFormats = _graph.GetIncomingLinks(mixer.Id)
                .Select(l => _graph.GetNode(l.SourceNodeId))
                .Where(n => n != null)
                .Select(n => GetNodeFormat(n!))
                .ToList();

            if (incomingFormats.Count == 0)
                continue;

            var fallback = mixer.BusFormat ?? AudioFormat.StandardStereo48k;
            var resolved = _qualityModeResolver.Resolve(mixer.QualityMode, incomingFormats, fallback);
            mixer.BusFormat = resolved;
        }

        _graph.SyncAllDynamicPins();
        _graph.RefreshConversionMetadata();
    }

    public static AudioFormat GetNodeFormat(AudioNode node) => node switch
    {
        InputDeviceNode inNode => inNode.DeviceFormat,
        OutputDeviceNode outNode => outNode.DeviceFormat,
        AudioMixerNode mixerNode => mixerNode.BusFormat ?? AudioFormat.StandardStereo48k,
        _ => AudioFormat.StandardStereo48k
    };

    public void NotifyStateChanged(RoutingMutationKind kind = RoutingMutationKind.TopologyOrFormatChanged)
    {
        StateChanged?.Invoke(this, kind);
    }
}