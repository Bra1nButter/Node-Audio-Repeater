using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Core.Serialization;
using NodeAudioRepeater.Core.Serialization.Devices;
using NodeAudioRepeater.Core.Serialization.Dtos;
using NodeAudioRepeater.Core.Serialization.Json;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class MainViewModel
{
    public void RefreshProfiles()
    {
        _isSyncingProfiles = true;
        try
        {
            var all = _profileLibrary.GetAllProfiles(_startupProfileId);

            Profiles.Clear();
            foreach (var p in all)
            {
                Profiles.Add(p);
            }

            StartupProfileOptions.Clear();
            var defaultOption = new AudioProfileInfo(
                string.Empty,
                "Стартовый шаблон по умолчанию",
                string.Empty,
                DateTimeOffset.MinValue,
                string.IsNullOrWhiteSpace(_startupProfileId));
            StartupProfileOptions.Add(defaultOption);
            foreach (var p in all)
            {
                StartupProfileOptions.Add(p);
            }

            _selectedProfile = !string.IsNullOrWhiteSpace(_activeProfileId)
                ? Profiles.FirstOrDefault(p => string.Equals(p.Id, _activeProfileId, StringComparison.OrdinalIgnoreCase))
                : null;
            OnPropertyChanged(nameof(SelectedProfile));
            OnPropertyChanged(nameof(ActiveProfileDisplayName));

            _selectedStartupProfileOption = !string.IsNullOrWhiteSpace(_startupProfileId)
                ? StartupProfileOptions.FirstOrDefault(p => string.Equals(p.Id, _startupProfileId, StringComparison.OrdinalIgnoreCase)) ?? defaultOption
                : defaultOption;
            OnPropertyChanged(nameof(SelectedStartupProfileOption));

            if (_managedSelectedProfile != null)
            {
                var updatedManaged = Profiles.FirstOrDefault(p => string.Equals(p.Id, _managedSelectedProfile.Id, StringComparison.OrdinalIgnoreCase));
                _managedSelectedProfile = updatedManaged ?? Profiles.FirstOrDefault();
                OnPropertyChanged(nameof(ManagedSelectedProfile));
                RenameProfileName = _managedSelectedProfile?.Name ?? string.Empty;
            }
            else if (Profiles.Count > 0)
            {
                _managedSelectedProfile = _selectedProfile ?? Profiles[0];
                OnPropertyChanged(nameof(ManagedSelectedProfile));
                RenameProfileName = _managedSelectedProfile?.Name ?? string.Empty;
            }
        }
        finally
        {
            _isSyncingProfiles = false;
        }
    }

    private void SetActiveProfileSelection(string? profileId)
    {
        _activeProfileId = profileId;
        _isSyncingProfiles = true;
        try
        {
            _selectedProfile = !string.IsNullOrWhiteSpace(profileId)
                ? Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase))
                : null;
            OnPropertyChanged(nameof(SelectedProfile));
            OnPropertyChanged(nameof(ActiveProfileDisplayName));
        }
        finally
        {
            _isSyncingProfiles = false;
        }
    }

    private void LoadStartupProfileOrDefault()
    {
        if (!string.IsNullOrWhiteSpace(_startupProfileId) && _profileLibrary.ProfileExists(_startupProfileId))
        {
            if (LoadProfileById(_startupProfileId, recordUndo: false))
            {
                StatusMessage = $"Загружен профиль автозапуска: '{ActiveProfileDisplayName}'.";
                return;
            }
        }

        LoadDefaultTemplate();
    }

    public AudioProfileInfo CreateProfileFromCurrent(string? profileName)
    {
        string name = string.IsNullOrWhiteSpace(profileName)
            ? GenerateUniqueProfileName("Профиль")
            : profileName.Trim();

        var dto = BuildPresetDto(name);
        var saved = _profileLibrary.SaveProfile(name, dto, existingProfileId: null, startupProfileId: _startupProfileId);
        _activeProfileId = saved.Id;
        NewProfileName = string.Empty;
        RefreshProfiles();
        StatusMessage = $"Создан и сохранён профиль '{saved.Name}'.";
        return saved;
    }

    public AudioProfileInfo CreateTemplateProfile(string? profileName)
    {
        LoadDefaultTemplate();
        return CreateProfileFromCurrent(profileName);
    }

    public AudioProfileInfo SaveCurrentProfile()
    {
        if (!string.IsNullOrWhiteSpace(_activeProfileId) && _selectedProfile != null)
        {
            return SaveCurrentToProfile(_activeProfileId, _selectedProfile.Name);
        }

        return CreateProfileFromCurrent(string.IsNullOrWhiteSpace(NewProfileName) ? null : NewProfileName);
    }

    public AudioProfileInfo SaveCurrentToProfile(string profileId, string profileName)
    {
        var dto = BuildPresetDto(profileName);
        var saved = _profileLibrary.SaveProfile(profileName, dto, existingProfileId: profileId, startupProfileId: _startupProfileId);
        _activeProfileId = saved.Id;
        RefreshProfiles();
        StatusMessage = $"Профиль '{saved.Name}' сохранён.";
        return saved;
    }

    public bool LoadProfileById(string profileId, bool recordUndo = true)
    {
        try
        {
            var report = _profileLibrary.LoadProfile(profileId);
            if (report == null || !report.Success)
            {
                StatusMessage = "Не удалось загрузить выбранный профиль.";
                return false;
            }

            bool prevSuppress = _suppressUndoRecording;
            if (!recordUndo) _suppressUndoRecording = true;
            try
            {
                ApplyPresetReport(report);
            }
            finally
            {
                _suppressUndoRecording = prevSuppress;
            }

            SetActiveProfileSelection(report.Preset.Id);
            RefreshProfiles();
            StatusMessage = $"Загружен профиль '{report.Preset.Name}'.";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка загрузки профиля: {ex.Message}";
            return false;
        }
    }

    public AudioProfileInfo? RenameProfile(string profileId, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            StatusMessage = "Укажите новое название профиля.";
            return null;
        }

        var renamed = _profileLibrary.RenameProfile(profileId, newName, _startupProfileId);
        if (renamed == null)
        {
            StatusMessage = "Не удалось переименовать профиль.";
            return null;
        }

        if (string.Equals(_startupProfileId, renamed.Id, StringComparison.OrdinalIgnoreCase))
        {
            _startupProfileName = renamed.Name;
            SaveAppSettings();
        }

        RefreshProfiles();
        StatusMessage = $"Профиль переименован в '{renamed.Name}'.";
        return renamed;
    }

    public AudioProfileInfo? DuplicateProfile(string profileId)
    {
        var copy = _profileLibrary.DuplicateProfile(profileId, null, _startupProfileId);
        if (copy == null)
        {
            StatusMessage = "Не удалось дублировать профиль.";
            return null;
        }

        RefreshProfiles();
        StatusMessage = $"Создана копия профиля: '{copy.Name}'.";
        return copy;
    }

    public bool DeleteProfile(string profileId)
    {
        if (!_profileLibrary.DeleteProfile(profileId))
            return false;

        if (string.Equals(_activeProfileId, profileId, StringComparison.OrdinalIgnoreCase))
        {
            _activeProfileId = null;
        }

        if (string.Equals(_startupProfileId, profileId, StringComparison.OrdinalIgnoreCase))
        {
            _startupProfileId = null;
            _startupProfileName = null;
            SaveAppSettings();
        }

        RefreshProfiles();
        StatusMessage = "Профиль удалён.";
        return true;
    }

    public void SetStartupProfile(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            _startupProfileId = null;
            _startupProfileName = null;
            SaveAppSettings();
            RefreshProfiles();
            OnPropertyChanged(nameof(StartupProfileId));
            StatusMessage = "Автозапуск сброшен на стартовый шаблон по умолчанию.";
            return;
        }

        var match = Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase))
                    ?? _profileLibrary.GetAllProfiles().FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));

        if (match == null)
            return;

        _startupProfileId = match.Id;
        _startupProfileName = match.Name;
        SaveAppSettings();
        RefreshProfiles();
        OnPropertyChanged(nameof(StartupProfileId));
        StatusMessage = $"Профиль '{match.Name}' назначен для запуска при старте программы.";
    }

    private string GenerateUniqueProfileName(string baseName)
    {
        int i = Profiles.Count + 1;
        string candidate = $"{baseName} {i}";
        while (Profiles.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{baseName} {++i}";
        }
        return candidate;
    }

    private GraphPresetDto BuildPresetDto(string presetName)
    {
        var graph = BuildCoreGraphModel();
        var engineSettings = new EngineSettingsDto
        {
            DefaultLatency = _masterBufferFrameSize,
            AutoBufferMode = _isGlobalAutoBuffer
        };
        return graph.ToPresetDto(presetName, engineSettings);
    }

    private void InitializeUndoHistory()
    {
        _undoRedo.Initialize(CaptureUndoSnapshot("Начальное состояние"));
        NotifyUndoRedoChanged();
    }

    private UndoRedoSnapshot CaptureUndoSnapshot(string description)
    {
        string json = ExportPresetToJson("UndoSnapshot");
        return new UndoRedoSnapshot(json, _masterBufferFrameSize, _isAllSystemDevicesShown, description, _isGlobalAutoBuffer);
    }

    private void RecordUndoCheckpoint(string description, string? coalesceKey = null)
    {
        if (_isRestoringHistory || _suppressUndoRecording)
            return;

        var snapshot = CaptureUndoSnapshot(description);
        _undoRedo.RecordChange(snapshot, coalesceKey, Clock());
        NotifyUndoRedoChanged();
    }

    public bool Undo()
    {
        if (!_undoRedo.TryUndo(out var targetSnapshot) || targetSnapshot == null)
            return false;

        RestoreUndoSnapshot(targetSnapshot);
        StatusMessage = $"Отменено ({UndoCount} в истории, доступно повторов: {RedoCount}).";
        return true;
    }

    public bool Redo()
    {
        if (!_undoRedo.TryRedo(out var targetSnapshot) || targetSnapshot == null)
            return false;

        RestoreUndoSnapshot(targetSnapshot);
        StatusMessage = $"Повторено ({UndoCount} в истории, доступно повторов: {RedoCount}).";
        return true;
    }

    private void RestoreUndoSnapshot(UndoRedoSnapshot snapshot)
    {
        _isRestoringHistory = true;
        bool prevSync = _isSyncing;
        _isSyncing = true;
        try
        {
            var dto = PresetSerializer.Deserialize(snapshot.PresetJson);
            var graph = dto.ToGraphModel();

            _masterBufferFrameSize = Math.Clamp(snapshot.MasterBufferFrameSize, 16, 4096);
            _isGlobalAutoBuffer = snapshot.IsGlobalAutoBuffer;
            OnPropertyChanged(nameof(MasterBufferFrameSize));
            OnPropertyChanged(nameof(IsGlobalAutoBuffer));
            SyncGlobalBufferOptionInternal();
            UpdateLatencyDisplay();

            _isAllSystemDevicesShown = snapshot.IsAllSystemDevicesShown;
            OnPropertyChanged(nameof(IsAllSystemDevicesShown));
            OnPropertyChanged(nameof(PopulateSystemDevicesButtonText));

            PendingConnectionSource = null;
            _stateStore.ReplaceGraph(graph);
        }
        finally
        {
            _isSyncing = prevSync;
        }

        try
        {
            SyncProjectionsFromStore();
            ExpandCanvasToFitNodes();
            UpdateDefaultRouteSelections();
            ApplyGraphToEngine();
        }
        finally
        {
            _isRestoringHistory = false;
            NotifyUndoRedoChanged();
        }
    }

    private void NotifyUndoRedoChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoCount));
        OnPropertyChanged(nameof(RedoCount));
        UndoCommand.RaiseCanExecuteChanged();
        RedoCommand.RaiseCanExecuteChanged();
    }

    private void LoadAppSettings()
    {
        var s = _settingsService.Load();
        _autoStartWithWindows = s.AutoStartWithWindows;
        _autoStartEngineOnLaunch = s.AutoStartEngineOnLaunch;
        _startMinimized = s.StartMinimized;
        _minimizeToTrayOnClose = s.MinimizeToTrayOnClose;
        _optimizeMemoryInTrayMode = s.OptimizeMemoryInTrayMode;
        _masterBufferFrameSize = Math.Clamp(s.DefaultBufferFrameSize > 0 ? s.DefaultBufferFrameSize : 64, 16, 4096);
        _isGlobalAutoBuffer = s.GlobalAutoBufferMode;
        _enableRuntimeAutoBufferAdjustment = s.EnableRuntimeAutoBufferAdjustment;
        _persistAutoBufferAdjustments = s.PersistAutoBufferAdjustments;
        _learnedAutoBuffers.Clear();
        if (s.LearnedAutoBuffers != null)
        {
            foreach (var (devId, entry) in s.LearnedAutoBuffers)
            {
                if (!string.IsNullOrWhiteSpace(devId) && entry != null && entry.BufferFrames > 0)
                {
                    _learnedAutoBuffers[devId] = new LearnedAutoBufferEntry
                    {
                        BufferFrames = Math.Clamp(entry.BufferFrames, 32, AutoBufferPolicy.MaxAutoBufferFrames),
                        ExtraCushionMs = Math.Clamp(entry.ExtraCushionMs, 0, 20)
                    };
                }
            }
        }
        _enableXrunProtection = s.EnableXrunProtection;
        _enableExclusiveModeByDefault = s.EnableExclusiveModeByDefault;
        _showMinimap = s.ShowMinimap;
        _startupProfileId = s.StartupProfileId;
        _startupProfileName = s.StartupProfileName;
        _audioService.EnableXrunProtection = _enableXrunProtection;
        _audioService.EnableRuntimeAutoBufferAdjustment = _enableRuntimeAutoBufferAdjustment;
        SyncGlobalBufferOptionInternal();
        UpdateLatencyDisplay();
    }

    public void SaveAppSettings()
    {
        var learnedCopy = new Dictionary<string, LearnedAutoBufferEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (devId, entry) in _learnedAutoBuffers)
        {
            learnedCopy[devId] = new LearnedAutoBufferEntry
            {
                BufferFrames = entry.BufferFrames,
                ExtraCushionMs = entry.ExtraCushionMs
            };
        }

        var model = new AppSettingsModel
        {
            AutoStartWithWindows = _autoStartWithWindows,
            AutoStartEngineOnLaunch = _autoStartEngineOnLaunch,
            StartMinimized = _startMinimized,
            MinimizeToTrayOnClose = _minimizeToTrayOnClose,
            OptimizeMemoryInTrayMode = _optimizeMemoryInTrayMode,
            DefaultBufferFrameSize = _masterBufferFrameSize,
            GlobalAutoBufferMode = _isGlobalAutoBuffer,
            EnableRuntimeAutoBufferAdjustment = _enableRuntimeAutoBufferAdjustment,
            PersistAutoBufferAdjustments = _persistAutoBufferAdjustments,
            LearnedAutoBuffers = learnedCopy,
            EnableXrunProtection = _enableXrunProtection,
            EnableExclusiveModeByDefault = _enableExclusiveModeByDefault,
            ShowMinimap = _showMinimap,
            StartupProfileId = _startupProfileId,
            StartupProfileName = _startupProfileName
        };
        _settingsService.Save(model);
    }

    public void SyncGraphToDslAndTable()
    {
        SyncProjectionsFromStore();
    }

    public void ApplyDslText()
    {
        var result = _dslService.ParseDslToGraph(DslText);
        if (!result.Success || result.Graph == null)
        {
            DslErrorMessage = string.Join(Environment.NewLine, result.Errors);
            StatusMessage = "Ошибка в синтаксисе строки/скрипта!";
            return;
        }

        DslErrorMessage = null;
        _hasUnappliedDslEdits = false;

        foreach (var node in result.Graph.Nodes)
        {
            if (result.NodePositions.TryGetValue(node.Id, out var pos))
            {
                node.PositionX = pos.X;
                node.PositionY = pos.Y;
            }

            if (!_isGlobalAutoBuffer)
            {
                if (node is InputDeviceNode inN && inN.BufferMode == NodeBufferMode.Global && inN.StreamConfig.BufferFrameSize != _masterBufferFrameSize)
                {
                    inN.BufferMode = NodeBufferMode.Manual;
                    inN.ManualBufferFrameSize = inN.StreamConfig.BufferFrameSize;
                }
                else if (node is OutputDeviceNode outN && outN.BufferMode == NodeBufferMode.Global && outN.StreamConfig.BufferFrameSize != _masterBufferFrameSize)
                {
                    outN.BufferMode = NodeBufferMode.Manual;
                    outN.ManualBufferFrameSize = outN.StreamConfig.BufferFrameSize;
                }
            }
        }

        _stateStore.ReplaceGraph(result.Graph);
        UpdateDefaultRouteSelections();
        StatusMessage = "Карта маршрутизации и таблица успешно обновлены из строки DSL.";
    }

    public string ExportPresetToJson(string presetName = "MyPreset")
    {
        var presetDto = BuildPresetDto(presetName);
        return _presetManager.ExportToJson(presetDto);
    }

    public void SavePreset() => SavePreset(null);

    public void SavePreset(string? customFilePath)
    {
        try
        {
            var presetDto = BuildPresetDto(_selectedProfile?.Name ?? "MyPreset");
            string filePath = customFilePath ?? GetDefaultPresetFilePath();
            _presetManager.SaveToFile(filePath, presetDto);
            StatusMessage = $"Пресет сохранен: {filePath}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка сохранения пресета: {ex.Message}";
        }
    }

    public void LoadPreset() => LoadPreset(null);

    public void LoadPreset(string? customFilePath)
    {
        try
        {
            string filePath = customFilePath ?? GetDefaultPresetFilePath();

            if (!File.Exists(filePath))
            {
                StatusMessage = "Файл пресета не найден. Сначала сохраните пресет.";
                return;
            }

            _presetManager.LoadFromFile(filePath, out var report);
            ApplyPresetReport(report);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка загрузки пресета: {ex.Message}";
        }
    }

    public PresetLoadReport? LoadPresetFromJson(string json)
    {
        try
        {
            var report = _presetManager.ImportFromJson(json);
            ApplyPresetReport(report);
            return report;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка загрузки пресета: {ex.Message}";
            return null;
        }
    }

    public void ApplyPresetReport(PresetLoadReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (!report.Success)
        {
            StatusMessage = $"Ошибка валидации пресета: {report.Validation.Errors.FirstOrDefault()?.Message}";
            return;
        }

        LastDeviceResolutionReport = report.DeviceResolutions;
        RefreshDevices();

        var dto = report.Preset;
        var graph = dto.ToGraphModel();
        _masterBufferFrameSize = Math.Clamp(dto.EngineSettings?.DefaultLatency ?? 64, 16, 4096);
        _isGlobalAutoBuffer = dto.EngineSettings?.AutoBufferMode ?? false;
        OnPropertyChanged(nameof(MasterBufferFrameSize));
        OnPropertyChanged(nameof(IsGlobalAutoBuffer));
        SyncGlobalBufferOptionInternal();
        UpdateLatencyDisplay();

        foreach (var node in graph.Nodes)
        {
            var resolution = report.DeviceResolutions?.Resolutions
                .FirstOrDefault(r => string.Equals(r.NodeId, node.Id, StringComparison.OrdinalIgnoreCase));

            if (node is InputDeviceNode inDev)
            {
                if (resolution?.MatchedDevice != null)
                {
                    inDev.DeviceId = resolution.MatchedDevice.Id;
                    inDev.AdapterName = resolution.MatchedDevice.Name;
                }
                else if (resolution?.Status == DeviceResolutionStatus.MissingPlaceholder)
                {
                    inDev.AdapterName = $"{inDev.Name} (Отключено)";
                }

                if (inDev.BufferMode == NodeBufferMode.Auto || (inDev.BufferMode == NodeBufferMode.Global && _isGlobalAutoBuffer))
                {
                    var devInfo = AvailableCaptureDevices.FirstOrDefault(d => string.Equals(d.Id, inDev.DeviceId, StringComparison.OrdinalIgnoreCase));
                    int resolvedBuf = AutoBufferPolicy.ResolveInitialAutoBuffer(inDev.DeviceFormat.SampleRate, devInfo?.PeriodCapabilities, inDev.StreamConfig.ExclusiveMode);
                    if (_persistAutoBufferAdjustments && _learnedAutoBuffers.TryGetValue(inDev.DeviceId, out var learned) && learned.BufferFrames > resolvedBuf)
                    {
                        resolvedBuf = learned.BufferFrames;
                    }
                    inDev.StreamConfig = new AudioStreamConfig(resolvedBuf, inDev.StreamConfig.ExclusiveMode, inDev.DeviceFormat.SampleRate, inDev.DeviceFormat.BitDepth, inDev.DeviceFormat.Channels);
                }
                else if (inDev.BufferMode == NodeBufferMode.Global)
                {
                    inDev.StreamConfig = new AudioStreamConfig(_masterBufferFrameSize, inDev.StreamConfig.ExclusiveMode, inDev.DeviceFormat.SampleRate, inDev.DeviceFormat.BitDepth, inDev.DeviceFormat.Channels);
                }
            }
            else if (node is OutputDeviceNode outDev)
            {
                if (resolution?.MatchedDevice != null)
                {
                    outDev.DeviceId = resolution.MatchedDevice.Id;
                    outDev.AdapterName = resolution.MatchedDevice.Name;
                }
                else if (resolution?.Status == DeviceResolutionStatus.MissingPlaceholder)
                {
                    outDev.AdapterName = $"{outDev.Name} (Отключено)";
                }

                if (outDev.BufferMode == NodeBufferMode.Auto || (outDev.BufferMode == NodeBufferMode.Global && _isGlobalAutoBuffer))
                {
                    var devInfo = AvailableRenderDevices.FirstOrDefault(d => string.Equals(d.Id, outDev.DeviceId, StringComparison.OrdinalIgnoreCase));
                    int resolvedBuf = AutoBufferPolicy.ResolveInitialAutoBuffer(outDev.DeviceFormat.SampleRate, devInfo?.PeriodCapabilities, outDev.StreamConfig.ExclusiveMode);
                    if (_persistAutoBufferAdjustments && _learnedAutoBuffers.TryGetValue(outDev.DeviceId, out var learned) && learned.BufferFrames > resolvedBuf)
                    {
                        resolvedBuf = learned.BufferFrames;
                    }
                    outDev.StreamConfig = new AudioStreamConfig(resolvedBuf, outDev.StreamConfig.ExclusiveMode, outDev.DeviceFormat.SampleRate, outDev.DeviceFormat.BitDepth, outDev.DeviceFormat.Channels);
                }
                else if (outDev.BufferMode == NodeBufferMode.Global)
                {
                    outDev.StreamConfig = new AudioStreamConfig(_masterBufferFrameSize, outDev.StreamConfig.ExclusiveMode, outDev.DeviceFormat.SampleRate, outDev.DeviceFormat.BitDepth, outDev.DeviceFormat.Channels);
                }
            }
        }

        _stateStore.ReplaceGraph(graph);
        UpdateDefaultRouteSelections();
        StatusMessage = report.DeviceResolutions?.HasMissingDevices == true
            ? $"Пресет загружен (недоступных устройств: {report.DeviceResolutions.MissingDeviceCount})."
            : "Пресет успешно загружен.";
    }

    private static string GetDefaultPresetFilePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string saveDir = Path.Combine(appData, "NodeAudioRepeater", "Presets");
        return Path.Combine(saveDir, "routing_preset.json");
    }
}