using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.Services;

public sealed record DslParseResult(
    AudioRoutingGraphModel? Graph,
    Dictionary<string, (double X, double Y)> NodePositions,
    List<string> Errors)
{
    public bool Success => Errors.Count == 0 && Graph != null;
}

public sealed class StringDslService
{
    public string FormatGraphToDsl(AudioRoutingGraphModel graph, IReadOnlyDictionary<string, (double X, double Y)>? positions = null)
    {
        ArgumentNullException.ThrowIfNull(graph);

        var sb = new StringBuilder();
        sb.AppendLine("# ================================================================");
        sb.AppendLine("# Node Audio Repeater - Routing Map Script");
        sb.AppendLine("# You can edit this text directly; the node graph will sync instantly.");
        sb.AppendLine("# ================================================================");
        sb.AppendLine();
        sb.AppendLine("# --- NODES ---");

        foreach (var node in graph.Nodes)
        {
            sb.Append("NODE: ").Append(node.Id);
            sb.Append(" | Name=\"").Append(Escape(node.Name)).Append('\"');

            switch (node)
            {
                case InputDeviceNode inNode:
                    sb.Append(" | Type=Input");
                    sb.Append(" | DeviceId=\"").Append(Escape(inNode.DeviceId)).Append('\"');
                    sb.Append(" | Rate=").Append(inNode.DeviceFormat.SampleRate);
                    sb.Append(" | Bits=").Append(inNode.DeviceFormat.BitDepth);
                    sb.Append(" | Ch=").Append(inNode.DeviceFormat.Channels);
                    sb.Append(" | Buffer=").Append(inNode.StreamConfig.BufferFrameSize);
                    if (inNode.BufferMode != NodeBufferMode.Global)
                        sb.Append(" | BufferMode=").Append(FormatBufferMode(inNode.BufferMode));
                    if (inNode.StreamConfig.ExclusiveMode)
                        sb.Append(" | Excl=True");
                    break;

                case OutputDeviceNode outNode:
                    sb.Append(" | Type=Output");
                    sb.Append(" | DeviceId=\"").Append(Escape(outNode.DeviceId)).Append('\"');
                    sb.Append(" | Rate=").Append(outNode.DeviceFormat.SampleRate);
                    sb.Append(" | Bits=").Append(outNode.DeviceFormat.BitDepth);
                    sb.Append(" | Ch=").Append(outNode.DeviceFormat.Channels);
                    sb.Append(" | Buffer=").Append(outNode.StreamConfig.BufferFrameSize);
                    if (outNode.BufferMode != NodeBufferMode.Global)
                        sb.Append(" | BufferMode=").Append(FormatBufferMode(outNode.BufferMode));
                    if (outNode.StreamConfig.ExclusiveMode)
                        sb.Append(" | Excl=True");
                    break;

                case AudioMixerNode mixerNode:
                    sb.Append(" | Type=Mixer");
                    var format = mixerNode.BusFormat ?? AudioFormat.StandardStereo48k;
                    sb.Append(" | Rate=").Append(format.SampleRate);
                    sb.Append(" | Bits=").Append(format.BitDepth);
                    sb.Append(" | Ch=").Append(format.Channels);
                    sb.Append(" | Quality=").Append(FormatQualityMode(mixerNode.QualityMode));
                    sb.Append(" | Limiter=").Append(mixerNode.EnableSafetyLimiter ? "On" : "Off");
                    if (mixerNode.EnableKeepAlive)
                        sb.Append(" | KeepAlive=On");
                    break;
            }

            sb.Append(" | Vol=").Append((int)Math.Round(node.Volume * 100)).Append('%');
            if (node.IsMuted) sb.Append(" | Mute=True");

            if (positions != null && positions.TryGetValue(node.Id, out var pos))
            {
                sb.Append(" | Pos=(").Append((int)pos.X).Append(',').Append((int)pos.Y).Append(')');
            }
            else
            {
                sb.Append(" | Pos=(").Append((int)node.PositionX).Append(',').Append((int)node.PositionY).Append(')');
            }

            sb.AppendLine();
        }

        sb.AppendLine();
        sb.AppendLine("# --- ROUTES ---");

        foreach (var link in graph.Links)
        {
            sb.Append("ROUTE: ").Append(link.SourceNodeId).Append(" -> ").Append(link.TargetNodeId);
            sb.Append(" | Vol=").Append((int)Math.Round(link.Volume * 100)).Append('%');
            if (link.IsMuted) sb.Append(" | Mute=True");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public DslParseResult ParseDslToGraph(string dslText)
    {
        var errors = new List<string>();
        var positions = new Dictionary<string, (double X, double Y)>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(dslText))
        {
            errors.Add("DSL script is empty.");
            return new DslParseResult(null, positions, errors);
        }

        var graph = new AudioRoutingGraphModel();
        var lines = dslText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        var pendingRoutes = new List<(string SourceId, string TargetId, float Volume, bool Mute, int LineNum)>();

        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            string line = lines[lineIndex].Trim();
            int lineNum = lineIndex + 1;

            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//"))
                continue;

            try
            {
                if (line.StartsWith("NODE:", StringComparison.OrdinalIgnoreCase))
                {
                    ParseNodeLine(line["NODE:".Length..], lineNum, graph, positions, errors);
                }
                else if (line.StartsWith("ROUTE:", StringComparison.OrdinalIgnoreCase))
                {
                    ParseRouteLine(line["ROUTE:".Length..], lineNum, pendingRoutes, errors);
                }
                else if (line.Contains("->"))
                {
                    ParseRouteLine(line, lineNum, pendingRoutes, errors);
                }
                else
                {
                    errors.Add($"Line {lineNum}: Unrecognized command format. Expected NODE: or ROUTE: statement.");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Line {lineNum}: Error parsing statement: {ex.Message}");
            }
        }

        foreach (var (sourceId, targetId, vol, mute, lineNum) in pendingRoutes)
        {
            if (graph.GetNode(sourceId) == null)
            {
                errors.Add($"Line {lineNum}: Source node '{sourceId}' not found.");
                continue;
            }
            if (graph.GetNode(targetId) == null)
            {
                errors.Add($"Line {lineNum}: Target node '{targetId}' not found.");
                continue;
            }

            try
            {
                var link = graph.Connect(sourceId, targetId);
                link.Volume = vol;
                link.IsMuted = mute;
            }
            catch (Exception ex)
            {
                errors.Add($"Line {lineNum}: Could not connect '{sourceId}' -> '{targetId}': {ex.Message}");
            }
        }

        if (errors.Count > 0)
        {
            return new DslParseResult(null, positions, errors);
        }

        return new DslParseResult(graph, positions, errors);
    }

    private static void ParseNodeLine(
        string content,
        int lineNum,
        AudioRoutingGraphModel graph,
        Dictionary<string, (double X, double Y)> positions,
        List<string> errors)
    {
        var parts = content.Split('|');
        if (parts.Length == 0) return;

        string id = parts[0].Trim();
        if (string.IsNullOrEmpty(id))
        {
            errors.Add($"Line {lineNum}: Node ID cannot be empty.");
            return;
        }

        string name = id;
        string type = "Mixer";
        string deviceId = Guid.NewGuid().ToString();
        int rate = 48000;
        int bits = 32;
        int channels = 2;
        int buffer = 128;
        NodeBufferMode? explicitBufferMode = null;
        float volume = 1.0f;
        bool mute = false;
        bool exclusive = false;
        QualityMode? explicitQuality = null;
        bool limiter = false;
        bool keepAlive = false;
        double posX = 100;
        double posY = 100;

        for (int i = 1; i < parts.Length; i++)
        {
            string part = parts[i].Trim();
            int eqIdx = part.IndexOf('=');
            if (eqIdx <= 0) continue;

            string key = part[..eqIdx].Trim().ToLowerInvariant();
            string val = Unescape(part[(eqIdx + 1)..].Trim().Trim('\"', '\''));

            switch (key)
            {
                case "name": name = val; break;
                case "type": type = val; break;
                case "deviceid":
                case "device":
                    deviceId = val;
                    break;
                case "rate":
                case "samplerate":
                    int.TryParse(val, out rate);
                    break;
                case "bits":
                case "bitdepth":
                    int.TryParse(val, out bits);
                    break;
                case "ch":
                case "channels":
                    int.TryParse(val, out channels);
                    break;
                case "buffer":
                case "buffersize":
                    if (val.Equals("auto", StringComparison.OrdinalIgnoreCase) || val.Equals("авто", StringComparison.OrdinalIgnoreCase))
                    {
                        explicitBufferMode = NodeBufferMode.Auto;
                    }
                    else if (val.Equals("global", StringComparison.OrdinalIgnoreCase) || val.Equals("общий", StringComparison.OrdinalIgnoreCase))
                    {
                        explicitBufferMode = NodeBufferMode.Global;
                    }
                    else
                    {
                        int.TryParse(val, out buffer);
                    }
                    break;
                case "buffermode":
                    explicitBufferMode = ParseBufferMode(val);
                    break;
                case "excl":
                case "exclusive":
                    exclusive = val.Equals("on", StringComparison.OrdinalIgnoreCase) || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "vol":
                case "volume":
                    bool hasPercent = val.EndsWith('%');
                    val = val.TrimEnd('%');
                    if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                        volume = (hasPercent || v > 4.0f) ? v / 100.0f : v;
                    break;
                case "mute":
                    bool.TryParse(val, out mute);
                    break;
                case "quality":
                    explicitQuality = ParseQualityMode(val);
                    break;
                case "limiter":
                    limiter = val.Equals("on", StringComparison.OrdinalIgnoreCase) || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "keepalive":
                case "keep":
                    keepAlive = val.Equals("on", StringComparison.OrdinalIgnoreCase) || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "pos":
                    ParsePosition(val, out posX, out posY);
                    break;
            }
        }

        rate = Math.Clamp(rate, 8000, 384000);
        bits = (bits is 16 or 24 or 32) ? bits : 32;
        channels = Math.Clamp(channels, 1, 32);
        buffer = Math.Clamp(buffer, 16, 8192);

        var encoding = bits == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
        var format = new AudioFormat(rate, bits, channels, encoding);
        var config = new AudioStreamConfig(buffer, exclusive, rate, bits, channels);

        AudioNode node;
        if (type.Equals("Input", StringComparison.OrdinalIgnoreCase) || type.Equals("InputDevice", StringComparison.OrdinalIgnoreCase))
        {
            node = new InputDeviceNode(id, name, deviceId, name, format, config)
            {
                BufferMode = explicitBufferMode ?? NodeBufferMode.Global,
                ManualBufferFrameSize = buffer
            };
        }
        else if (type.Equals("Output", StringComparison.OrdinalIgnoreCase) || type.Equals("OutputDevice", StringComparison.OrdinalIgnoreCase))
        {
            node = new OutputDeviceNode(id, name, deviceId, name, format, config)
            {
                BufferMode = explicitBufferMode ?? NodeBufferMode.Global,
                ManualBufferFrameSize = buffer
            };
        }
        else
        {
            node = new AudioMixerNode(id, name, channels, format)
            {
                QualityMode = explicitQuality ?? QualityMode.Manual,
                EnableSafetyLimiter = limiter,
                EnableKeepAlive = keepAlive
            };
        }

        node.PositionX = posX;
        node.PositionY = posY;
        node.Volume = Math.Clamp(volume, 0.0f, node.MaxVolume);
        node.IsMuted = mute;

        graph.AddNode(node);
        positions[id] = (posX, posY);
    }

    private static void ParseRouteLine(
        string content,
        int lineNum,
        List<(string SourceId, string TargetId, float Volume, bool Mute, int LineNum)> pendingRoutes,
        List<string> errors)
    {
        var parts = content.Split('|');
        if (parts.Length == 0) return;

        string routeExpr = parts[0].Trim();
        string[] nodes = routeExpr.Split("->", StringSplitOptions.TrimEntries);
        if (nodes.Length != 2)
        {
            errors.Add($"Line {lineNum}: Invalid route syntax '{routeExpr}'. Expected 'SourceNode -> TargetNode'.");
            return;
        }

        string sourceId = nodes[0].Trim().Trim('[', ']');
        string targetId = nodes[1].Trim().Trim('[', ']');

        float volume = 1.0f;
        bool mute = false;

        for (int i = 1; i < parts.Length; i++)
        {
            string part = parts[i].Trim();
            int eqIdx = part.IndexOf('=');
            if (eqIdx <= 0) continue;

            string key = part[..eqIdx].Trim().ToLowerInvariant();
            string val = part[(eqIdx + 1)..].Trim().Trim('\"', '\'');

            if (key is "vol" or "volume")
            {
                val = val.TrimEnd('%');
                if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                    volume = v > 2.0f ? v / 100.0f : v;
            }
            else if (key is "mute")
            {
                bool.TryParse(val, out mute);
            }
        }

        pendingRoutes.Add((sourceId, targetId, Math.Clamp(volume, 0.0f, 2.0f), mute, lineNum));
    }

    private static void ParsePosition(string posStr, out double x, out double y)
    {
        x = 100;
        y = 100;
        posStr = posStr.Trim('(', ')');
        var coords = posStr.Split(',');
        if (coords.Length == 2)
        {
            double.TryParse(coords[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out x);
            double.TryParse(coords[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out y);
        }
    }

    private static string FormatQualityMode(QualityMode mode) => mode switch
    {
        QualityMode.AutoWorstSource => "AutoWorst",
        QualityMode.AutoBestSource => "AutoBest",
        _ => "Manual"
    };

    private static QualityMode ParseQualityMode(string str) => str.ToLowerInvariant() switch
    {
        "autoworst" or "auto (худший источник)" or "worst" => QualityMode.AutoWorstSource,
        "autobest" or "auto (лучший источник)" or "best" => QualityMode.AutoBestSource,
        _ => QualityMode.Manual
    };

    private static string FormatBufferMode(NodeBufferMode mode) => mode switch
    {
        NodeBufferMode.Auto => "Auto",
        NodeBufferMode.Manual => "Manual",
        _ => "Global"
    };

    private static NodeBufferMode ParseBufferMode(string str) => str.ToLowerInvariant() switch
    {
        "auto" or "авто" => NodeBufferMode.Auto,
        "manual" or "ручной" or "вручную" => NodeBufferMode.Manual,
        _ => NodeBufferMode.Global
    };

    private static string Escape(string text) => text.Replace("\"", "\\\"");
    private static string Unescape(string text) => text.Replace("\\\"", "\"");
}