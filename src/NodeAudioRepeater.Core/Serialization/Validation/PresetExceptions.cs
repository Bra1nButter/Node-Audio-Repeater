using System;

namespace NodeAudioRepeater.Core.Serialization.Validation;

public class PresetValidationException : InvalidOperationException
{
    public PresetValidationResult ValidationResult { get; }

    public PresetValidationException(PresetValidationResult validationResult)
        : base($"Preset validation failed with {validationResult.Errors.Count} error(s): {string.Join("; ", validationResult.Errors)}")
    {
        ValidationResult = validationResult;
    }
}

public class UnsupportedSchemaVersionException : InvalidOperationException
{
    public int AttemptedVersion { get; }
    public int MaxSupportedVersion { get; }

    public UnsupportedSchemaVersionException(int attemptedVersion, int maxSupportedVersion)
        : base($"Preset schemaVersion '{attemptedVersion}' is unsupported. Maximum supported version is '{maxSupportedVersion}'.")
    {
        AttemptedVersion = attemptedVersion;
        MaxSupportedVersion = maxSupportedVersion;
    }
}
