using System.Collections.Generic;

namespace NodeAudioRepeater.Core.Serialization.Validation;

public sealed record PresetValidationError(string PropertyPath, string Message, string? EntityId = null);
public sealed record PresetValidationWarning(string PropertyPath, string Message, string? EntityId = null);

public sealed class PresetValidationResult
{
    public bool IsValid => Errors.Count == 0;
    public List<PresetValidationError> Errors { get; } = [];
    public List<PresetValidationWarning> Warnings { get; } = [];

    public void AddError(string propertyPath, string message, string? entityId = null) =>
        Errors.Add(new PresetValidationError(propertyPath, message, entityId));

    public void AddWarning(string propertyPath, string message, string? entityId = null) =>
        Warnings.Add(new PresetValidationWarning(propertyPath, message, entityId));
}
