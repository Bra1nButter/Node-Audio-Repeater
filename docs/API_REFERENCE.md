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

public sealed record AutoBufferEscalationAction(
    string NodeId,
    bool EscalatedCushion,
    bool RelaxedCushion,
    bool EscalatedHardwareBuffer,
    int InitialBufferFrames,
    int PreviousBufferFrames,
    int NewBufferFrames,
    int ExtraCushionMs,
    string Reason);

public sealed class AutoBufferSupervisor
{
    public bool IsEnabled { get; set; }
    public TimeSpan CushionRelaxInterval { get; set; } // default 20s
    public void SeedLearnedState(string nodeId, int baselineBufferFrames, int learnedBufferFrames, int learnedExtraCushionMs, DateTimeOffset now);
    public AutoBufferEscalationAction? EvaluateNode(
        string nodeId, bool isAutoMode, bool isMasterOutput, int configuredBufferFrames,
        int sampleRate, AudioDevicePeriodCapabilities? capabilities, bool exclusiveMode,
        long totalGlitches, DateTimeOffset now);
    public void ResetNode(string nodeId);
    public void ResetAll();
}
```

---

## 2. Настройки (`AppSettingsModel`) и ViewModel (`MainViewModel`, `NodeViewModel`)

```csharp
// В AppSettingsModel:
public bool GlobalAutoBufferMode { get; set; }
public bool EnableRuntimeAutoBufferAdjustment { get; set; }
public bool PersistAutoBufferAdjustments { get; set; }
public Dictionary<string, LearnedAutoBufferEntry> LearnedAutoBuffers { get; set; }

// В MainViewModel:
public bool PersistAutoBufferAdjustments { get; set; }
public RelayCommand ClearLearnedAutoBuffersCommand { get; }
public void ResetNodeAutoBuffer(NodeViewModel node);
public void ClearAllLearnedAutoBuffers();

// В NodeViewModel:
public long NodeHardwareGlitches { get; }
public string CompactFormatSummaryText { get; }
public bool IsAutoBufferAdjusted { get; }
public void ApplyAutoCushionRelaxed(int configuredFrames, int initialBaselineFrames, int extraCushionMs, string reason);
```