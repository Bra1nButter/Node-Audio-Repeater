# Справочник API Node Audio Repeater

## 1. Модель буферов (`NodeBufferMode`, `AutoBufferPolicy`, `AutoBufferSupervisor`)

```csharp
public enum NodeBufferMode { Global = 0, Auto = 1, Manual = 2 }

public sealed record AudioDevicePeriodCapabilities(
    int MinPeriodFrames,
    int MaxPeriodFrames,
    int FundamentalPeriodFrames,
    int DefaultPeriodFrames,
    bool SupportsAudioClient3);

public static class AutoBufferPolicy
{
    public static readonly int[] StandardBufferSizes = [64, 128, 256, 512, 1024, 2048];
    public static int ResolveInitialAutoBuffer(int sampleRate, AudioDevicePeriodCapabilities? capabilities, bool exclusiveMode);
    public static int GetNextEscalationBufferSize(int currentFrames, int sampleRate, AudioDevicePeriodCapabilities? capabilities, bool exclusiveMode);
}

public sealed class AutoBufferSupervisor
{
    public bool IsEnabled { get; set; }
    public AutoBufferEscalationAction? EvaluateNode(
        string nodeId, bool isAutoMode, bool isMasterOutput, int currentBufferFrames,
        int sampleRate, AudioDevicePeriodCapabilities? capabilities, bool exclusiveMode,
        long totalGlitches, DateTimeOffset now);
    public void ResetNode(string nodeId);
    public void ResetAll();
}
```

---

## 2. Хранилище (`AudioRoutingStateStore`), Профили (`ProfileLibraryService`), История (`UndoRedoService`) и ViewModel

```csharp
// В MainViewModel:
public static int[] AvailableBufferSizes => [64, 128, 256, 512, 1024, 2048];
public static IReadOnlyList<BufferOptionItem> GlobalBufferOptions { get; } // Авто, 64..2048
public BufferOptionItem SelectedGlobalBufferOption { get; set; }
public bool IsGlobalAutoBuffer { get; set; }
public bool EnableRuntimeAutoBufferAdjustment { get; set; }
public bool HasAnyAutoAdjustedNode { get; }
public void ResetNodeAutoBuffer(NodeViewModel node);

// В NodeViewModel:
public static IReadOnlyList<BufferOptionItem> NodeBufferOptions { get; } // Общий, Авто, 64..2048
public NodeBufferMode BufferMode { get; set; }
public BufferOptionItem SelectedBufferOption { get; set; }
public bool IsEffectiveAutoBuffer { get; }
public bool IsAutoBufferAdjusted { get; }
public int ActiveHardwareBufferFrames { get; set; }
public RelayCommand ResetAutoBufferCommand { get; }
```

---

## 3. Адаптивный захват (`CaptureStep`), Развязка выходов (`RenderOutputClockAdapter`), План (`GraphExecutionPlan`) и Анти-сон (`VolumeStep`)

```csharp
public sealed class CaptureStep : IGraphExecutionStep
{
    public bool EnableXrunProtection { get; set; }
    public bool EnableDriftCompensation { get; set; }
    public double CurrentDriftRatio { get; }
    public int EffectivePeriodFrames { get; }
    public int ExtraJitterMarginFrames { get; }
    public void SetHardwarePeriodFrames(int periodFrames);
    public bool TrySetExtraJitterMarginMs(int extraMs);
    public void ResetExtraJitterMargin();
    public void NotifyCapturePacket(int packetFrames);
}

public sealed class RenderOutputClockAdapter
{
    public int SampleRate { get; }
    public double CurrentDriftRatio { get; }
    public bool IsLiveHardwareStream { get; }
    public int ExtraJitterMarginFrames { get; }
    public void SetHardwarePeriodFrames(int periodFrames);
    public bool TrySetExtraJitterMarginMs(int extraMs);
    public void ResetExtraJitterMargin();
    public void ReadMaster(Span<float> dest, int frameCount, bool enableXrunProtection);
    public void ReadSecondary(Span<float> dest, int frameCount, int masterPeriodFrames, bool enableXrunProtection);
}

public sealed class GraphExecutionPlan : IDisposable
{
    public int MasterSampleRate { get; }
    public bool TryEscalateNodeJitterMarginMs(string nodeId, int extraMs);
    public void ResetNodeJitterMargin(string nodeId);
    public void GetTotalXrunCounts(out long underruns, out long overruns);
    public void ResetAllXrunCounters();
}
```