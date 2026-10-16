using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Serialization.Devices;
using NodeAudioRepeater.Core.Serialization.Dtos;
using NodeAudioRepeater.Core.Serialization.Json;
using NodeAudioRepeater.Core.Serialization.Validation;

namespace NodeAudioRepeater.Core.Serialization;

public sealed record PresetLoadReport(
    GraphPresetDto Preset,
    PresetValidationResult Validation,
    PresetDeviceResolutionReport DeviceResolutions)
{
    public bool Success => Validation.IsValid;
}

public interface IPresetManager
{
    GraphPresetDto LoadFromFile(string filePath, out PresetLoadReport report);
    Task<PresetLoadReport> LoadFromFileAsync(string filePath, CancellationToken cancellationToken = default);
    PresetLoadReport ImportFromJson(string json);
    void SaveToFile(string filePath, GraphPresetDto preset);
    Task SaveToFileAsync(string filePath, GraphPresetDto preset, CancellationToken cancellationToken = default);
    string ExportToJson(GraphPresetDto preset);
}

public sealed class PresetManager : IPresetManager
{
    private readonly IPresetValidator _validator;
    private readonly IDeviceResolver _deviceResolver;
    private readonly IAudioDeviceEnumerator _deviceEnumerator;

    public PresetManager(
        IAudioDeviceEnumerator deviceEnumerator,
        IPresetValidator? validator = null,
        IDeviceResolver? deviceResolver = null)
    {
        _deviceEnumerator = deviceEnumerator ?? throw new ArgumentNullException(nameof(deviceEnumerator));
        _validator = validator ?? new PresetValidator();
        _deviceResolver = deviceResolver ?? new DeviceResolver();
    }

    public PresetLoadReport ImportFromJson(string json)
    {
        var preset = PresetSerializer.Deserialize(json);
        var validation = _validator.Validate(preset);

        var activeDevices = _deviceEnumerator.GetActiveDevices(capture: true)
            .Concat(_deviceEnumerator.GetActiveDevices(capture: false))
            .ToList();

        var defaultCapture = _deviceEnumerator.GetDefaultDevice(capture: true);
        var defaultRender = _deviceEnumerator.GetDefaultDevice(capture: false);

        var deviceResolutions = _deviceResolver.Resolve(preset, activeDevices, defaultCapture, defaultRender);

        return new PresetLoadReport(preset, validation, deviceResolutions);
    }

    public GraphPresetDto LoadFromFile(string filePath, out PresetLoadReport report)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        string json = File.ReadAllText(filePath);
        report = ImportFromJson(json);
        return report.Preset;
    }

    public async Task<PresetLoadReport> LoadFromFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        string json = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
        return ImportFromJson(json);
    }

    public void SaveToFile(string filePath, GraphPresetDto preset)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(preset);

        var validation = _validator.Validate(preset);
        if (!validation.IsValid)
            throw new InvalidOperationException($"Cannot save invalid preset: {validation.Errors[0].Message}");

        string json = PresetSerializer.Serialize(preset);
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllText(filePath, json);
    }

    public async Task SaveToFileAsync(string filePath, GraphPresetDto preset, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(preset);

        var validation = _validator.Validate(preset);
        if (!validation.IsValid)
            throw new InvalidOperationException($"Cannot save invalid preset: {validation.Errors[0].Message}");

        string json = PresetSerializer.Serialize(preset);
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        await File.WriteAllTextAsync(filePath, json, cancellationToken).ConfigureAwait(false);
    }

    public string ExportToJson(GraphPresetDto preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return PresetSerializer.Serialize(preset);
    }
}
