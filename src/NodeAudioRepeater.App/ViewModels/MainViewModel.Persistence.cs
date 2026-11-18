using System;
using System.IO;
using System.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Serialization;
using NodeAudioRepeater.Core.Serialization.Devices;
using NodeAudioRepeater.Core.Serialization.Json;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class MainViewModel
{
    private void InitializeUndoHistory()
    {
        _undoRedo.Initialize(CaptureUndoSnapshot("Начальное состояние"));
        NotifyUndoRedoChanged();
    }

    private UndoRedoSnapshot CaptureUndoSnapshot(string description)
    {
        string json = ExportPresetToJson("UndoSnapshot");
        return new UndoRedoSnapshot(json, _masterBufferFrameSize, _isAllSystemDevicesShown, description);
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
            OnPropertyChanged(nameof(MasterBufferFrameSize));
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
        _masterBufferFrameSize = Math.Clamp(s.DefaultBufferFrameSize > 0 ? s.DefaultBufferFrameSize : 64, 16, 4096);
        _enableXrunProtection = s.EnableXrunProtection;
        _enableExclusiveModeByDefault = s.EnableExclusiveModeByDefault;
        _showMinimap = s.ShowMinimap;
        _audioService.EnableXrunProtection = _enableXrunProtection;
        UpdateLatencyDisplay();
    }

    public void SaveAppSettings()
    {
        var model = new AppSettingsModel
        {
            AutoStartWithWindows = _autoStartWithWindows,
            AutoStartEngineOnLaunch = _autoStartEngineOnLaunch,
            StartMinimized = _startMinimized,
            MinimizeToTrayOnClose = _minimizeToTrayOnClose,
            DefaultBufferFrameSize = _masterBufferFrameSize,
            EnableXrunProtection = _enableXrunProtection,
            EnableExclusiveModeByDefault = _enableExclusiveModeByDefault,
            ShowMinimap = _showMinimap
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
        }

        _stateStore.ReplaceGraph(result.Graph);
        UpdateDefaultRouteSelections();
        StatusMessage = "Карта маршрутизации и таблица успешно обновлены из строки DSL.";
    }

    public string ExportPresetToJson(string presetName = "MyPreset")
    {
        var graph = BuildCoreGraphModel();
        var engineSettings = new NodeAudioRepeater.Core.Serialization.Dtos.EngineSettingsDto
        {
            DefaultLatency = _masterBufferFrameSize
        };
        var presetDto = graph.ToPresetDto(presetName, engineSettings);
        return _presetManager.ExportToJson(presetDto);
    }

    public void SavePreset() => SavePreset(null);

    public void SavePreset(string? customFilePath)
    {
        try
        {
            var graph = BuildCoreGraphModel();
            var engineSettings = new NodeAudioRepeater.Core.Serialization.Dtos.EngineSettingsDto
            {
                DefaultLatency = _masterBufferFrameSize
            };
            var presetDto = graph.ToPresetDto("MyPreset", engineSettings);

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
        OnPropertyChanged(nameof(MasterBufferFrameSize));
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