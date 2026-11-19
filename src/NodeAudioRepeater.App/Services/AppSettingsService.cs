using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace NodeAudioRepeater.App.Services;

public sealed class LearnedAutoBufferEntry
{
    public int BufferFrames { get; set; }
    public int ExtraCushionMs { get; set; }
}

public sealed class AppSettingsModel
{
    public bool AutoStartWithWindows { get; set; }
    public bool AutoStartEngineOnLaunch { get; set; }
    public bool StartMinimized { get; set; }
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool OptimizeMemoryInTrayMode { get; set; } = true;
    public int DefaultBufferFrameSize { get; set; } = 64;
    public bool GlobalAutoBufferMode { get; set; }
    public bool EnableRuntimeAutoBufferAdjustment { get; set; } = true;
    public bool PersistAutoBufferAdjustments { get; set; }
    public Dictionary<string, LearnedAutoBufferEntry> LearnedAutoBuffers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool EnableXrunProtection { get; set; } = true;
    public bool EnableExclusiveModeByDefault { get; set; }
    public bool ShowMinimap { get; set; } = true;
    public string? StartupProfileId { get; set; }
    public string? StartupProfileName { get; set; }
}

public sealed class AppSettingsService
{
    public const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string AppRegistryValueName = "NodeAudioRepeater";

    private readonly string _settingsFilePath;

    public string SettingsFilePath => _settingsFilePath;

    public AppSettingsService(string? customSettingsFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customSettingsFilePath))
        {
            _settingsFilePath = customSettingsFilePath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dir = Path.Combine(appData, "NodeAudioRepeater");
            _settingsFilePath = Path.Combine(dir, "app_settings.json");
        }
    }

    public AppSettingsModel Load()
    {
        AppSettingsModel model = new();
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                string json = File.ReadAllText(_settingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettingsModel>(json);
                if (loaded != null)
                {
                    model = loaded;
                    model.LearnedAutoBuffers ??= new Dictionary<string, LearnedAutoBufferEntry>(StringComparer.OrdinalIgnoreCase);
                }
            }
        }
        catch
        {
            model = new AppSettingsModel();
        }

        if (IsWindowsAutoStartConfigured())
        {
            model.AutoStartWithWindows = true;
        }

        return model;
    }

    public void Save(AppSettingsModel settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            string? dir = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsFilePath, json);
        }
        catch
        {
        }

        SetWindowsAutoStart(settings.AutoStartWithWindows);
    }

    public bool IsWindowsAutoStartConfigured()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            var val = key?.GetValue(AppRegistryValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public bool SetWindowsAutoStart(bool enable, string? customExecutablePath = null)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true);

            if (key == null) return false;

            if (enable)
            {
                string exePath = customExecutablePath
                                 ?? Environment.ProcessPath
                                 ?? Process.GetCurrentProcess().MainModule?.FileName
                                 ?? "NodeAudioRepeater.App.exe";
                key.SetValue(AppRegistryValueName, $"\"{exePath}\"");
            }
            else
            {
                if (key.GetValue(AppRegistryValueName) != null)
                {
                    key.DeleteValue(AppRegistryValueName, throwOnMissingValue: false);
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}