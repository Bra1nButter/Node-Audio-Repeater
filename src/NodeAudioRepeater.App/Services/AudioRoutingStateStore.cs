using System;
using System.Collections.Generic;
using System.Linq;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.Services;

/// <summary>
/// Central hidden Single Source of Truth (SSoT) for the routing system.
/// Both the Node Graph Canvas View and the String/Table Studio View are reactive reflections of this store.
/// </summary>
public sealed class AudioRoutingStateStore
{
    private readonly QualityModeResolver _qualityModeResolver = new();
    private AudioRoutingGraphModel _graph = new();

    public event EventHandler? StateChanged;

    public AudioRoutingGraphModel Graph => _graph;

    public void ReplaceGraph(AudioRoutingGraphModel newGraph)
    {
        ArgumentNullException.ThrowIfNull(newGraph);
        _graph = newGraph;
        RecalculateGraphState();
        NotifyStateChanged();
    }

    public void Clear()
    {
        _graph.Clear();
        NotifyStateChanged();
    }

    public void AddNode(AudioNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        _graph.AddNode(node);
        RecalculateGraphState();
        NotifyStateChanged();
    }

    public bool RemoveNode(string nodeId)
    {
        if (_graph.RemoveNode(nodeId))
        {
            RecalculateGraphState();
            NotifyStateChanged();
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
            NotifyStateChanged();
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
        NotifyStateChanged();
        return link;
    }

    public bool Disconnect(string linkId)
    {
        if (_graph.Disconnect(linkId))
        {
            RecalculateGraphState();
            NotifyStateChanged();
            return true;
        }
        return false;
    }

    public void UpdateNodeFromViewModel(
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
        bool notify = true)
    {
        var node = _graph.GetNode(nodeId);
        if (node == null) return;

        node.Name = name;
        node.PositionX = x;
        node.PositionY = y;
        node.Volume = Math.Clamp(volume, 0.0f, 2.0f);
        node.IsMuted = isMuted;

        int safeRate = sampleRate > 0 ? sampleRate : 48000;
        int safeBits = (bitDepth is 16 or 24 or 32) ? bitDepth : 32;
        int safeCh = Math.Clamp(channels, 1, 32);
        int safeBuf = Math.Clamp(bufferFrameSize, 16, 8192);
        var encoding = safeBits == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
        var format = new AudioFormat(safeRate, safeBits, safeCh, encoding);

        switch (node)
        {
            case InputDeviceNode inNode:
                inNode.DeviceId = deviceId;
                inNode.AdapterName = string.IsNullOrWhiteSpace(deviceDisplayName) ? name : deviceDisplayName;
                inNode.DeviceFormat = format;
                inNode.StreamConfig = new AudioStreamConfig(safeBuf, exclusiveMode, safeRate, safeBits, safeCh);
                break;

            case OutputDeviceNode outNode:
                outNode.DeviceId = deviceId;
                outNode.AdapterName = string.IsNullOrWhiteSpace(deviceDisplayName) ? name : deviceDisplayName;
                outNode.DeviceFormat = format;
                outNode.StreamConfig = new AudioStreamConfig(safeBuf, exclusiveMode, safeRate, safeBits, safeCh);
                break;

            case AudioMixerNode mixerNode:
                mixerNode.QualityMode = qualityMode;
                mixerNode.EnableSafetyLimiter = enableLimiter;
                mixerNode.BusFormat = format;
                break;
        }

        RecalculateGraphState();
        if (notify)
        {
            NotifyStateChanged();
        }
    }

    public void UpdateLinkParameters(string linkId, float volume, bool isMuted)
    {
        var link = _graph.GetLink(linkId);
        if (link == null) return;

        link.Volume = Math.Clamp(volume, 0.0f, 2.0f);
        link.IsMuted = isMuted;
        NotifyStateChanged();
    }

    /// <summary>
    /// Resolves automatic quality modes ONLY for Repeater (AudioMixerNode) nodes in topological order,
    /// enforces dynamic (X occupied + 1 free) pins on Repeaters, and refreshes conversion metadata.
    /// </summary>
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

        _graph.SyncAllDynamicMixerPins();
        _graph.RefreshConversionMetadata();
    }

    public static AudioFormat GetNodeFormat(AudioNode node) => node switch
    {
        InputDeviceNode inNode => inNode.DeviceFormat,
        OutputDeviceNode outNode => outNode.DeviceFormat,
        AudioMixerNode mixerNode => mixerNode.BusFormat ?? AudioFormat.StandardStereo48k,
        _ => AudioFormat.StandardStereo48k
    };

    public void NotifyStateChanged()
    {
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}