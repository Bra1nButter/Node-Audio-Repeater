using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NodeAudioRepeater.Core.Serialization;
using NodeAudioRepeater.Core.Serialization.Dtos;
using NodeAudioRepeater.Core.Serialization.Json;

namespace NodeAudioRepeater.App.Services;

public sealed record AudioProfileInfo(
    string Id,
    string Name,
    string FilePath,
    DateTimeOffset UpdatedAt,
    bool IsStartupProfile = false)
{
    public bool IsDefaultTemplateOption => string.IsNullOrEmpty(Id);
    public string DisplayName => IsStartupProfile ? $"★ {Name}" : Name;
    public string UpdatedAtText => IsDefaultTemplateOption
        ? "Встроенный шаблон"
        : UpdatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}

/// <summary>
/// Manages persistent library of named routing profiles/presets stored as AOT-compatible JSON files.
/// </summary>
public sealed class ProfileLibraryService
{
    private readonly PresetManager _presetManager;
    private readonly string _profilesDirectory;

    public string ProfilesDirectory => _profilesDirectory;

    public ProfileLibraryService(PresetManager presetManager, string? profilesDirectory = null)
    {
        _presetManager = presetManager ?? throw new ArgumentNullException(nameof(presetManager));

        if (!string.IsNullOrWhiteSpace(profilesDirectory))
        {
            _profilesDirectory = profilesDirectory;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _profilesDirectory = Path.Combine(appData, "NodeAudioRepeater", "Profiles");
        }
    }

    public IReadOnlyList<AudioProfileInfo> GetAllProfiles(string? startupProfileId = null)
    {
        var list = new List<AudioProfileInfo>();
        if (!Directory.Exists(_profilesDirectory))
            return list;

        foreach (string file in Directory.EnumerateFiles(_profilesDirectory, "*.json"))
        {
            try
            {
                string json = File.ReadAllText(file);
                if (PresetSerializer.TryDeserialize(json, out var dto, out _))
                {
                    string id = string.IsNullOrWhiteSpace(dto.Id) ? Path.GetFileNameWithoutExtension(file) : dto.Id;
                    string name = string.IsNullOrWhiteSpace(dto.Name) ? Path.GetFileNameWithoutExtension(file) : dto.Name;
                    bool isStartup = !string.IsNullOrWhiteSpace(startupProfileId) &&
                                     string.Equals(id, startupProfileId, StringComparison.OrdinalIgnoreCase);

                    list.Add(new AudioProfileInfo(id, name, file, dto.UpdatedAt, isStartup));
                }
            }
            catch
            {
            }
        }

        return list
            .OrderByDescending(p => p.IsStartupProfile)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool ProfileExists(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return false;
        return FindProfileFilePath(profileId) != null;
    }

    public AudioProfileInfo SaveProfile(
        string name,
        GraphPresetDto preset,
        string? existingProfileId = null,
        string? startupProfileId = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        Directory.CreateDirectory(_profilesDirectory);

        string cleanName = string.IsNullOrWhiteSpace(name) ? "Новый профиль" : name.Trim();
        string id = !string.IsNullOrWhiteSpace(existingProfileId)
            ? existingProfileId.Trim()
            : Guid.NewGuid().ToString("N");

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var updatedDto = preset with
        {
            Id = id,
            Name = cleanName,
            UpdatedAt = now
        };

        string filePath = FindProfileFilePath(id) ?? Path.Combine(_profilesDirectory, $"{SanitizeId(id)}.json");
        _presetManager.SaveToFile(filePath, updatedDto);

        bool isStartup = !string.IsNullOrWhiteSpace(startupProfileId) &&
                         string.Equals(id, startupProfileId, StringComparison.OrdinalIgnoreCase);
        return new AudioProfileInfo(id, cleanName, filePath, now, isStartup);
    }

    public PresetLoadReport? LoadProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return null;
        string? filePath = FindProfileFilePath(profileId);
        if (filePath == null || !File.Exists(filePath)) return null;

        _presetManager.LoadFromFile(filePath, out var report);
        return report;
    }

    public AudioProfileInfo? RenameProfile(string profileId, string newName, string? startupProfileId = null)
    {
        if (string.IsNullOrWhiteSpace(profileId) || string.IsNullOrWhiteSpace(newName))
            return null;

        string? filePath = FindProfileFilePath(profileId);
        if (filePath == null || !File.Exists(filePath))
            return null;

        string json = File.ReadAllText(filePath);
        if (!PresetSerializer.TryDeserialize(json, out var dto, out _))
            return null;

        string cleanName = newName.Trim();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var updated = dto with
        {
            Name = cleanName,
            UpdatedAt = now
        };

        _presetManager.SaveToFile(filePath, updated);

        bool isStartup = !string.IsNullOrWhiteSpace(startupProfileId) &&
                         string.Equals(updated.Id, startupProfileId, StringComparison.OrdinalIgnoreCase);
        return new AudioProfileInfo(updated.Id, cleanName, filePath, now, isStartup);
    }

    public AudioProfileInfo? DuplicateProfile(string profileId, string? newName = null, string? startupProfileId = null)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return null;

        string? filePath = FindProfileFilePath(profileId);
        if (filePath == null || !File.Exists(filePath))
            return null;

        string json = File.ReadAllText(filePath);
        if (!PresetSerializer.TryDeserialize(json, out var dto, out _))
            return null;

        string copyName = string.IsNullOrWhiteSpace(newName) ? $"{dto.Name} (Копия)" : newName.Trim();
        string newId = Guid.NewGuid().ToString("N");
        DateTimeOffset now = DateTimeOffset.UtcNow;

        var copyDto = dto with
        {
            Id = newId,
            Name = copyName,
            CreatedAt = now,
            UpdatedAt = now
        };

        return SaveProfile(copyName, copyDto, newId, startupProfileId);
    }

    public bool DeleteProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return false;
        string? filePath = FindProfileFilePath(profileId);
        if (filePath == null || !File.Exists(filePath)) return false;

        try
        {
            File.Delete(filePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private string? FindProfileFilePath(string profileId)
    {
        if (!Directory.Exists(_profilesDirectory)) return null;

        string directPath = Path.Combine(_profilesDirectory, $"{SanitizeId(profileId)}.json");
        if (File.Exists(directPath))
            return directPath;

        foreach (string file in Directory.EnumerateFiles(_profilesDirectory, "*.json"))
        {
            try
            {
                string json = File.ReadAllText(file);
                if (PresetSerializer.TryDeserialize(json, out var dto, out _) &&
                    string.Equals(dto.Id, profileId, StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
            catch
            {
            }
        }

        return null;
    }

    private static string SanitizeId(string id)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return new string(id.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}