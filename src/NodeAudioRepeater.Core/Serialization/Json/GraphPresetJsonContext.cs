using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using NodeAudioRepeater.Core.Serialization.Dtos;

namespace NodeAudioRepeater.Core.Serialization.Json;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true
)]
[JsonSerializable(typeof(GraphPresetDto))]
[JsonSerializable(typeof(EngineSettingsDto))]
[JsonSerializable(typeof(NodePresetDto))]
[JsonSerializable(typeof(NodePositionDto))]
[JsonSerializable(typeof(AudioFormatDto))]
[JsonSerializable(typeof(PortDto))]
[JsonSerializable(typeof(LinkPresetDto))]
[JsonSerializable(typeof(NodeBufferModeDto))]
[JsonSerializable(typeof(float[][]))]
[JsonSerializable(typeof(List<GraphPresetDto>))]
public sealed partial class GraphPresetJsonContext : JsonSerializerContext
{
}