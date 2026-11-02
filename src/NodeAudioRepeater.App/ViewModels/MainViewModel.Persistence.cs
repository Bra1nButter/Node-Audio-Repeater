using System;
using System.IO;
using System.Linq;
using NodeAudioRepeater.App.Services;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Serialization;
using NodeAudioRepeater.Core.Serialization.Devices;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class MainViewModel
{
    private void LoadAppSettings()
    {
        var s = _settingsService.Load();
        _autoStartWithWindows = s.AutoStartWithWindows;
        _autoStartEngineOnLaunch = s.AutoStartEngineOnLaunch;
        _startMinimized = s.StartMinimized;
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
            DefaultBufferFrameSize = _masterBufferFrameSize,
            EnableXrunProtection = _enableXrunProtection,
            EnableExclusiveModeByDefault = _enableExclusiveModeByDefault,
            ShowMinimap = _showMinimap
        };
        _settingsService.Save(model);
    }

    public void SyncGraphToDslAndTable()
    {
        if (_isSyncing) return;
        _isSyncing = true;
        try
        {
            var graph = BuildCoreGraphModel();
            var positions = Nodes.ToDictionary(n => n.Id, n => (n.X, n.Y), StringComparer.OrdinalIgnoreCase);
            DslText = _dslService.FormatGraphToDsl(graph, positions);
            _hasUnappliedDslEdits = false;
            DslErrorMessage = null;

            RouteRows.Clear();
            foreach (var conn in Connections)
            {
                RouteRowViewModel row = null!;
                row = new RouteRowViewModel(
                    conn.Id,
                    conn.SourcePin.OwnerNode.Id,
                    conn.SourcePin.OwnerNode.Name,
                    conn.TargetPin.OwnerNode.Id,
                    conn.TargetPin.OwnerNode.Name)
                {
                    Volume = conn.Volume,
                    IsMuted = conn.IsMuted,
                    SampleRate = conn.TargetPin.OwnerNode.SampleRate,
                    BitDepth = conn.TargetPin.OwnerNode.BitDepth,
                    Channels = conn.TargetPin.OwnerNode.Channels,
                    BufferFrames = conn.TargetPin.OwnerNode.BufferFrameSize,
                    QualityMode = conn.TargetPin.OwnerNode.QualityMode,
                    OnChanged = () =>
                    {
                        conn.Volume = row.Volume;
                        conn.IsMuted = row.IsMuted;
                        OnGraphModified();
                    },
                    OnDeleteRequested = (r) =>
                    {
                        Connections.Remove(conn);
                        RefreshPinConnectionState(conn.SourcePin);
                        RefreshPinConnectionState(conn.TargetPin);
                        RouteRows.Remove(r);
                        OnPropertyChanged(nameof(ActiveRoutesCount));
                        OnGraphModified();
                    }
                };
                RouteRows.Add(row);
            }
        }
        finally
        {
            _isSyncing = false;
        }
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
        _isSyncing = true;
        try
        {
            Connections.Clear();
            Nodes.Clear();
            RouteRows.Clear();

            foreach (var node in result.Graph.Nodes)
            {
                if (!result.NodePositions.TryGetValue(node.Id, out var pos))
                {
                    pos = (100, 100);
                }

                var vm = new NodeViewModel(node.Id, node.Name, node.NodeType, pos.X, pos.Y)
                {
                    Volume = node.Volume,
                    IsMuted = node.IsMuted
                };

                if (node is InputDeviceNode inDevice)
                {
                    vm.DeviceId = inDevice.DeviceId;
                    vm.DeviceDisplayName = inDevice.Name;
                    vm.SampleRate = inDevice.DeviceFormat.SampleRate;
                    vm.BitDepth = inDevice.DeviceFormat.BitDepth;
                    vm.Channels = inDevice.DeviceFormat.Channels;
                    vm.BufferFrameSize = inDevice.StreamConfig.BufferFrameSize;
                    vm.ExclusiveMode = inDevice.StreamConfig.ExclusiveMode;
                    vm.QualityMode = inDevice.QualityMode;
                }
                else if (node is OutputDeviceNode outDevice)
                {
                    vm.DeviceId = outDevice.DeviceId;
                    vm.DeviceDisplayName = outDevice.Name;
                    vm.SampleRate = outDevice.DeviceFormat.SampleRate;
                    vm.BitDepth = outDevice.DeviceFormat.BitDepth;
                    vm.Channels = outDevice.DeviceFormat.Channels;
                    vm.BufferFrameSize = outDevice.StreamConfig.BufferFrameSize;
                    vm.ExclusiveMode = outDevice.StreamConfig.ExclusiveMode;
                    vm.QualityMode = outDevice.QualityMode;
                }
                else if (node is AudioMixerNode mixer)
                {
                    vm.SampleRate = mixer.BusFormat?.SampleRate ?? 48000;
                    vm.BitDepth = mixer.BusFormat?.BitDepth ?? 32;
                    vm.Channels = mixer.BusFormat?.Channels ?? 2;
                    vm.QualityMode = mixer.QualityMode;
                    vm.EnableLimiter = mixer.EnableSafetyLimiter;
                }

                AddNodeInternal(vm);
            }

            foreach (var link in result.Graph.Links)
            {
                var srcNode = Nodes.FirstOrDefault(n => n.Id.Equals(link.SourceNodeId, StringComparison.OrdinalIgnoreCase));
                var tgtNode = Nodes.FirstOrDefault(n => n.Id.Equals(link.TargetNodeId, StringComparison.OrdinalIgnoreCase));

                if (srcNode != null && tgtNode != null && srcNode.OutputPins.Count > 0 && tgtNode.InputPins.Count > 0)
                {
                    var conn = new ConnectionViewModel(link.Id, srcNode.OutputPins[0], tgtNode.InputPins[0])
                    {
                        Volume = link.Volume,
                        IsMuted = link.IsMuted,
                        OnChanged = OnGraphModified
                    };
                    Connections.Add(conn);
                }
            }

            ResolveAutoQualityModes();
            UpdateDefaultRouteSelections();
            OnPropertyChanged(nameof(ActiveRoutesCount));
            StatusMessage = "Карта маршрутизации успешно обновлена из строки DSL.";
        }
        finally
        {
            _isSyncing = false;
        }

        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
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

        _isSyncing = true;
        try
        {
            Connections.Clear();
            Nodes.Clear();
            RouteRows.Clear();

            foreach (var node in graph.Nodes)
            {
                var vm = new NodeViewModel(node.Id, node.Name, node.NodeType, node.PositionX, node.PositionY)
                {
                    Volume = node.Volume,
                    IsMuted = node.IsMuted
                };

                var resolution = report.DeviceResolutions?.Resolutions
                    .FirstOrDefault(r => string.Equals(r.NodeId, node.Id, StringComparison.OrdinalIgnoreCase));

                if (node is InputDeviceNode inDev)
                {
                    vm.SampleRate = inDev.DeviceFormat.SampleRate;
                    vm.BitDepth = inDev.DeviceFormat.BitDepth;
                    vm.Channels = inDev.DeviceFormat.Channels;
                    vm.BufferFrameSize = inDev.StreamConfig.BufferFrameSize;
                    vm.ExclusiveMode = inDev.StreamConfig.ExclusiveMode;
                    vm.QualityMode = inDev.QualityMode;

                    if (resolution?.MatchedDevice != null)
                    {
                        vm.DeviceId = resolution.MatchedDevice.Id;
                        vm.DeviceDisplayName = resolution.MatchedDevice.Name;
                    }
                    else if (resolution?.Status == DeviceResolutionStatus.MissingPlaceholder)
                    {
                        vm.DeviceId = inDev.DeviceId;
                        vm.DeviceDisplayName = $"{inDev.Name} (Отключено)";
                    }
                    else
                    {
                        vm.DeviceId = inDev.DeviceId;
                        vm.DeviceDisplayName = inDev.Name;
                    }
                }
                else if (node is OutputDeviceNode outDev)
                {
                    vm.SampleRate = outDev.DeviceFormat.SampleRate;
                    vm.BitDepth = outDev.DeviceFormat.BitDepth;
                    vm.Channels = outDev.DeviceFormat.Channels;
                    vm.BufferFrameSize = outDev.StreamConfig.BufferFrameSize;
                    vm.ExclusiveMode = outDev.StreamConfig.ExclusiveMode;
                    vm.QualityMode = outDev.QualityMode;

                    if (resolution?.MatchedDevice != null)
                    {
                        vm.DeviceId = resolution.MatchedDevice.Id;
                        vm.DeviceDisplayName = resolution.MatchedDevice.Name;
                    }
                    else if (resolution?.Status == DeviceResolutionStatus.MissingPlaceholder)
                    {
                        vm.DeviceId = outDev.DeviceId;
                        vm.DeviceDisplayName = $"{outDev.Name} (Отключено)";
                    }
                    else
                    {
                        vm.DeviceId = outDev.DeviceId;
                        vm.DeviceDisplayName = outDev.Name;
                    }
                }
                else if (node is AudioMixerNode mixer)
                {
                    vm.SampleRate = mixer.BusFormat?.SampleRate ?? 48000;
                    vm.BitDepth = mixer.BusFormat?.BitDepth ?? 32;
                    vm.Channels = mixer.BusFormat?.Channels ?? 2;
                    vm.QualityMode = mixer.QualityMode;
                    vm.EnableLimiter = mixer.EnableSafetyLimiter;
                }

                AddNodeInternal(vm);
            }

            foreach (var link in graph.Links)
            {
                var src = Nodes.FirstOrDefault(n => n.Id.Equals(link.SourceNodeId, StringComparison.OrdinalIgnoreCase));
                var tgt = Nodes.FirstOrDefault(n => n.Id.Equals(link.TargetNodeId, StringComparison.OrdinalIgnoreCase));
                if (src != null && tgt != null && src.OutputPins.Count > 0 && tgt.InputPins.Count > 0)
                {
                    var conn = new ConnectionViewModel(link.Id, src.OutputPins[0], tgt.InputPins[0])
                    {
                        Volume = link.Volume,
                        IsMuted = link.IsMuted,
                        OnChanged = OnGraphModified
                    };
                    Connections.Add(conn);
                }
            }

            ResolveAutoQualityModes();
            UpdateDefaultRouteSelections();
            OnPropertyChanged(nameof(ActiveRoutesCount));
        }
        finally
        {
            _isSyncing = false;
        }

        SyncGraphToDslAndTable();
        ApplyGraphToEngine();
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