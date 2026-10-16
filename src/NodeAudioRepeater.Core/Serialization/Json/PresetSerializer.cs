using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using NodeAudioRepeater.Core.Serialization.Dtos;

namespace NodeAudioRepeater.Core.Serialization.Json;

public static class PresetSerializer
{
    public static string Serialize(GraphPresetDto preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return JsonSerializer.Serialize(preset, typeof(GraphPresetDto), GraphPresetJsonContext.Default);
    }

    public static void Serialize(Stream stream, GraphPresetDto preset)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(preset);
        JsonSerializer.Serialize(stream, preset, typeof(GraphPresetDto), GraphPresetJsonContext.Default);
    }

    public static byte[] SerializeToUtf8Bytes(GraphPresetDto preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return JsonSerializer.SerializeToUtf8Bytes(preset, typeof(GraphPresetDto), GraphPresetJsonContext.Default);
    }

    public static GraphPresetDto Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var result = JsonSerializer.Deserialize(json, typeof(GraphPresetDto), GraphPresetJsonContext.Default);
        return (GraphPresetDto?)result ?? throw new JsonException("Deserialized preset resulted in null object.");
    }

    public static GraphPresetDto Deserialize(ReadOnlySpan<byte> utf8Json)
    {
        var result = JsonSerializer.Deserialize(utf8Json, typeof(GraphPresetDto), GraphPresetJsonContext.Default);
        return (GraphPresetDto?)result ?? throw new JsonException("Deserialized preset resulted in null object.");
    }

    public static GraphPresetDto Deserialize(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var result = JsonSerializer.Deserialize(stream, typeof(GraphPresetDto), GraphPresetJsonContext.Default);
        return (GraphPresetDto?)result ?? throw new JsonException("Deserialized preset resulted in null object.");
    }

    public static bool TryDeserialize(
        string json,
        [NotNullWhen(true)] out GraphPresetDto? preset,
        [NotNullWhen(false)] out string? errorMessage)
    {
        try
        {
            preset = Deserialize(json);
            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            preset = null;
            errorMessage = ex.Message;
            return false;
        }
    }
}
