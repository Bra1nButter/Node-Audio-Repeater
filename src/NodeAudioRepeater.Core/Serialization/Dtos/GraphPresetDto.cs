using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace NodeAudioRepeater.Core.Serialization.Dtos;

public sealed record GraphPresetDto
{
    [JsonPropertyName("$schema")]
    public string? Schema { get; init; }

    public int SchemaVersion { get; init; } = 1;
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public string Name { get; init; } = "Untitled Preset";
    public string? Description { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;

    public EngineSettingsDto EngineSettings { get; init; } = new();
    public List<NodePresetDto> Nodes { get; init; } = [];
    public List<LinkPresetDto> Links { get; init; } = [];
}
