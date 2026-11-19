# Справочник API Node Audio Repeater

## 1. Центральное хранилище (`AudioRoutingStateStore`), Профили (`ProfileLibraryService`) и История (`UndoRedoService`)

```csharp
public sealed record AudioProfileInfo(
    string Id,
    string Name,
    string FilePath,
    DateTimeOffset UpdatedAt,
    bool IsStartupProfile = false);

public sealed class ProfileLibraryService
{
    public string ProfilesDirectory { get; }
    public IReadOnlyList<AudioProfileInfo> GetAllProfiles(string? startupProfileId = null);
    public bool ProfileExists(string? profileId);
    public AudioProfileInfo SaveProfile(string name, GraphPresetDto preset, string? existingProfileId = null, string? startupProfileId = null);
    public PresetLoadReport? LoadProfile(string profileId);
    public AudioProfileInfo? RenameProfile(string profileId, string newName, string? startupProfileId = null);
    public AudioProfileInfo? DuplicateProfile(string profileId, string? newName = null, string? startupProfileId = null);
    public bool DeleteProfile(string profileId);
}

public sealed class UndoRedoService
{
    public const int DefaultCapacity = 30;
    public bool CanUndo { get; }
    public bool CanRedo { get; }
    public int UndoCount { get; }
    public int RedoCount { get; }
}
```

В `AppSettingsModel`:
```csharp
public string? StartupProfileId { get; set; }
public string? StartupProfileName { get; set; }
```

В `MainViewModel`:
```csharp
public ObservableCollection<AudioProfileInfo> Profiles { get; }
public ObservableCollection<AudioProfileInfo> StartupProfileOptions { get; }
public AudioProfileInfo? SelectedProfile { get; set; }
public AudioProfileInfo? SelectedStartupProfileOption { get; set; }
public string? StartupProfileId { get; }

public AudioProfileInfo CreateProfileFromCurrent(string? profileName);
public AudioProfileInfo SaveCurrentProfile();
public bool LoadProfileById(string profileId, bool recordUndo = true);
public AudioProfileInfo? RenameProfile(string profileId, string newName);
public AudioProfileInfo? DuplicateProfile(string profileId);
public bool DeleteProfile(string profileId);
public void SetStartupProfile(string? profileId);

public bool Undo();
public bool Redo();
public void AddInputNode(double? x, double? y);
public void AddRepeaterNode(double? x, double? y);
public void AddOutputNode(double? x, double? y);
public NodeViewModel? InsertRepeaterOnConnection(ConnectionViewModel conn, double? canvasX = null, double? canvasY = null);
public NodePinViewModel? DetachPinConnection(NodePinViewModel clickedPin);
public bool ConnectPins(NodePinViewModel sourcePin, NodePinViewModel targetPin);
```

---

## 2. Адаптивный захват (`CaptureStep`), Развязка выходов (`RenderOutputClockAdapter`), План (`GraphExecutionPlan`) и Анти-сон (`VolumeStep`)

```csharp
public sealed class CaptureStep : IGraphExecutionStep
{
    public bool EnableXrunProtection { get; set; }
    public bool EnableDriftCompensation { get; set; } // 4-point Cubic Catmull-Rom micro-ASRC (+-2500 ppm)
    public double CurrentDriftRatio { get; }
    public int EffectivePeriodFrames { get; }
    public void SetHardwarePeriodFrames(int periodFrames);
    public void NotifyCapturePacket(int packetFrames);
}

public sealed class RenderOutputClockAdapter
{
    public string NodeName { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public double CurrentDriftRatio { get; }
    public bool EnableDriftCompensation { get; set; }
    public bool IsLiveHardwareStream { get; }
    public void SetHardwarePeriodFrames(int periodFrames);
    public void ReadMaster(Span<float> dest, int frameCount, bool enableXrunProtection);
    public void ReadSecondary(Span<float> dest, int frameCount, int masterPeriodFrames, bool enableXrunProtection);
    public void Reset();
}

public sealed class GraphExecutionPlan : IDisposable
{
    public int MasterSampleRate { get; }
    public void NotifyCapturePacket(string nodeId, int frameCount);
    public void SetCaptureHardwarePeriod(string nodeId, int periodFrames);
    public void SetRenderHardwarePeriod(string nodeId, int periodFrames);
    public RenderOutputClockAdapter? GetRenderAdapter(string nodeId);
    public int GetRenderSampleRate(string nodeId);
    public void GetTotalXrunCounts(out long underruns, out long overruns); // Zero-allocation telemetry
    public void ResetAllXrunCounters();
}

public sealed class VolumeStep : IGraphExecutionStep
{
    public const double KeepAliveFrequencyHz = 18.0;
    public const float KeepAliveAmplitude = 0.005f; // -46 dBFS
    public bool EnableKeepAlive { get; set; }
    public float ConsumePeak();
}
```