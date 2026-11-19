using System;
using System.Linq;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization.Dtos;

namespace NodeAudioRepeater.Core.Serialization;

public static class PresetMappingExtensions
{
    public static GraphPresetDto ToPresetDto(
        this AudioRoutingGraphModel graph,
        string? presetName = null,
        EngineSettingsDto? engineSettings = null)
    {
        ArgumentNullException.ThrowIfNull(graph);

        int defaultBuffer = engineSettings?.DefaultLatency ?? 128;

        var preset = new GraphPresetDto
        {
            Name = presetName ?? "Current Graph",
            EngineSettings = engineSettings ?? new EngineSettingsDto(),
            Nodes = graph.Nodes.Select(node =>
            {
                var ports = node.InputPins.Select(p => new PortDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    Direction = PortDirectionDto.Input,
                    Channels = p.Channels
                }).Concat(node.OutputPins.Select(p => new PortDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    Direction = PortDirectionDto.Output,
                    Channels = p.Channels
                })).ToList();

                var (nodeType, devId, adapterName, devRole, format, bufSize, bufMode, excl, qMode, limiter, keepAlive) = node switch
                {
                    InputDeviceNode inNode => (
                        NodeTypeDto.InputDevice,
                        inNode.DeviceId,
                        inNode.AdapterName,
                        (string?)null,
                        AudioFormatDto.FromAudioFormat(inNode.DeviceFormat),
                        inNode.BufferMode == NodeBufferMode.Manual ? inNode.ManualBufferFrameSize : inNode.StreamConfig.BufferFrameSize,
                        (NodeBufferModeDto?)MapBufferModeToDto(inNode.BufferMode),
                        inNode.StreamConfig.ExclusiveMode,
                        QualityModeDto.Manual,
                        false,
                        false
                    ),
                    OutputDeviceNode outNode => (
                        NodeTypeDto.OutputDevice,
                        outNode.DeviceId,
                        outNode.AdapterName,
                        (string?)null,
                        AudioFormatDto.FromAudioFormat(outNode.DeviceFormat),
                        outNode.BufferMode == NodeBufferMode.Manual ? outNode.ManualBufferFrameSize : outNode.StreamConfig.BufferFrameSize,
                        (NodeBufferModeDto?)MapBufferModeToDto(outNode.BufferMode),
                        outNode.StreamConfig.ExclusiveMode,
                        QualityModeDto.Manual,
                        false,
                        false
                    ),
                    AudioMixerNode mixerNode => (
                        NodeTypeDto.Mixer,
                        (string?)null,
                        (string?)null,
                        (string?)null,
                        AudioFormatDto.FromAudioFormat(mixerNode.BusFormat ?? AudioFormat.StandardStereo48k),
                        defaultBuffer,
                        (NodeBufferModeDto?)null,
                        false,
                        MapQualityModeToDto(mixerNode.QualityMode),
                        mixerNode.EnableSafetyLimiter,
                        mixerNode.EnableKeepAlive
                    ),
                    _ => (
                        NodeTypeDto.Processing,
                        (string?)null,
                        (string?)null,
                        (string?)null,
                        new AudioFormatDto(),
                        defaultBuffer,
                        (NodeBufferModeDto?)null,
                        false,
                        QualityModeDto.Manual,
                        true,
                        false
                    )
                };

                return new NodePresetDto
                {
                    Id = node.Id,
                    Type = nodeType,
                    Name = node.Name,
                    AdapterName = adapterName,
                    Position = new NodePositionDto(node.PositionX, node.PositionY),
                    DeviceId = devId,
                    DeviceRole = devRole,
                    Format = format,
                    BufferSize = bufSize,
                    BufferMode = bufMode,
                    ExclusiveMode = excl,
                    QualityMode = qMode,
                    EnableLimiter = limiter,
                    EnableKeepAlive = keepAlive,
                    Volume = node.Volume,
                    IsMuted = node.IsMuted,
                    Ports = ports
                };
            }).ToList(),

            Links = graph.Links.Select(link =>
            {
                float[][]? matrixArray = null;
                if (link.ConversionMetadata?.ChannelMatrix != null)
                {
                    var cm = link.ConversionMetadata.ChannelMatrix;
                    matrixArray = new float[cm.OutputChannels][];
                    for (int r = 0; r < cm.OutputChannels; r++)
                    {
                        matrixArray[r] = new float[cm.InputChannels];
                        for (int c = 0; c < cm.InputChannels; c++)
                        {
                            matrixArray[r][c] = cm.GetWeight(r, c);
                        }
                    }
                }

                return new LinkPresetDto
                {
                    Id = link.Id,
                    SourceNodeId = link.SourceNodeId,
                    SourcePortId = link.SourcePortId,
                    TargetNodeId = link.TargetNodeId,
                    TargetPortId = link.TargetPortId,
                    Volume = link.Volume,
                    IsMuted = link.IsMuted,
                    ChannelMatrix = matrixArray
                };
            }).ToList()
        };

        return preset;
    }

    public static AudioRoutingGraphModel ToGraphModel(this GraphPresetDto preset)
    {
        ArgumentNullException.ThrowIfNull(preset);

        var graph = new AudioRoutingGraphModel();
        int globalDefaultLatency = preset.EngineSettings?.DefaultLatency ?? 128;

        foreach (var nodeDto in preset.Nodes)
        {
            var format = nodeDto.Format.ToAudioFormat();
            int safeBuf = Math.Clamp(nodeDto.BufferSize, 16, 8192);
            var streamConfig = new AudioStreamConfig(
                bufferFrameSize: safeBuf,
                exclusiveMode: nodeDto.ExclusiveMode,
                targetSampleRate: format.SampleRate,
                targetBitDepth: format.BitDepth,
                targetChannels: format.Channels
            );

            NodeBufferMode resolvedBufferMode = nodeDto.BufferMode.HasValue
                ? MapBufferModeFromDto(nodeDto.BufferMode.Value)
                : (safeBuf != globalDefaultLatency ? NodeBufferMode.Manual : NodeBufferMode.Global);

            string adapterName = string.IsNullOrWhiteSpace(nodeDto.AdapterName) ? nodeDto.Name : nodeDto.AdapterName;

            AudioNode node = nodeDto.Type switch
            {
                NodeTypeDto.InputDevice => new InputDeviceNode(
                    nodeDto.Id,
                    nodeDto.Name,
                    nodeDto.DeviceId ?? Guid.NewGuid().ToString(),
                    adapterName,
                    format,
                    streamConfig)
                {
                    BufferMode = resolvedBufferMode,
                    ManualBufferFrameSize = safeBuf
                },
                NodeTypeDto.OutputDevice => new OutputDeviceNode(
                    nodeDto.Id,
                    nodeDto.Name,
                    nodeDto.DeviceId ?? Guid.NewGuid().ToString(),
                    adapterName,
                    format,
                    streamConfig)
                {
                    BufferMode = resolvedBufferMode,
                    ManualBufferFrameSize = safeBuf
                },
                NodeTypeDto.Mixer => new AudioMixerNode(
                    nodeDto.Id,
                    nodeDto.Name,
                    format.Channels,
                    format)
                {
                    QualityMode = MapQualityModeFromDto(nodeDto.QualityMode),
                    EnableSafetyLimiter = nodeDto.EnableLimiter,
                    EnableKeepAlive = nodeDto.EnableKeepAlive
                },
                _ => new AudioMixerNode(nodeDto.Id, nodeDto.Name, format.Channels, format)
                {
                    EnableSafetyLimiter = nodeDto.EnableLimiter,
                    EnableKeepAlive = nodeDto.EnableKeepAlive
                }
            };

            node.PositionX = nodeDto.Position.X;
            node.PositionY = nodeDto.Position.Y;
            node.Volume = nodeDto.Volume;
            node.IsMuted = nodeDto.IsMuted;

            graph.AddNode(node);

            if (nodeDto.Ports != null)
            {
                foreach (var p in nodeDto.Ports)
                {
                    var dir = p.Direction == PortDirectionDto.Input ? PortDirection.Input : PortDirection.Output;
                    node.RegisterPresetPort(p.Id, p.Name, dir, p.Channels);
                }
            }
        }

        foreach (var linkDto in preset.Links)
        {
            ChannelMatrix? matrix = null;
            if (linkDto.ChannelMatrix != null && linkDto.ChannelMatrix.Length > 0)
            {
                int outChannels = linkDto.ChannelMatrix.Length;
                int inChannels = linkDto.ChannelMatrix[0].Length;
                float[] weights = new float[inChannels * outChannels];
                for (int r = 0; r < outChannels; r++)
                {
                    for (int c = 0; c < inChannels; c++)
                    {
                        weights[r * inChannels + c] = linkDto.ChannelMatrix[r][c];
                    }
                }
                matrix = new ChannelMatrix(inChannels, outChannels, weights);
            }

            var parameters = new RouteParameters(
                Volume: linkDto.Volume,
                IsMuted: linkDto.IsMuted,
                CustomChannelMatrix: matrix
            );

            graph.Connect(
                linkDto.SourceNodeId,
                linkDto.SourcePortId,
                linkDto.TargetNodeId,
                linkDto.TargetPortId,
                parameters);
        }

        graph.SyncAllDynamicPins();
        return graph;
    }

    private static QualityModeDto MapQualityModeToDto(QualityMode mode) => mode switch
    {
        QualityMode.AutoWorstSource => QualityModeDto.AutoWorstSource,
        QualityMode.AutoBestSource => QualityModeDto.AutoBestSource,
        _ => QualityModeDto.Manual
    };

    private static QualityMode MapQualityModeFromDto(QualityModeDto dto) => dto switch
    {
        QualityModeDto.AutoWorstSource => QualityMode.AutoWorstSource,
        QualityModeDto.AutoBestSource => QualityMode.AutoBestSource,
        _ => QualityMode.Manual
    };

    private static NodeBufferModeDto MapBufferModeToDto(NodeBufferMode mode) => mode switch
    {
        NodeBufferMode.Auto => NodeBufferModeDto.Auto,
        NodeBufferMode.Manual => NodeBufferModeDto.Manual,
        _ => NodeBufferModeDto.Global
    };

    private static NodeBufferMode MapBufferModeFromDto(NodeBufferModeDto dto) => dto switch
    {
        NodeBufferModeDto.Auto => NodeBufferMode.Auto,
        NodeBufferModeDto.Manual => NodeBufferMode.Manual,
        _ => NodeBufferMode.Global
    };
}