# Справочник API Node Audio Repeater

## 1. Центральное хранилище состояния (`AudioRoutingStateStore`)

Единый источник правды (Single Source of Truth), синхронизирующий доменный граф с визуальными проекциями:

```csharp
public enum RoutingMutationKind
{
    TopologyOrFormatChanged = 0,
    GainOrMuteChanged = 1,
    MetadataOrLayoutChanged = 2
}

public sealed class AudioRoutingStateStore
{
    public event EventHandler<RoutingMutationKind>? StateChanged;
    public AudioRoutingGraphModel Graph { get; }

    public void ReplaceGraph(AudioRoutingGraphModel newGraph);
    public void Clear();
    public void AddNode(AudioNode node);
    public bool RemoveNode(string nodeId);
    public int DisconnectAllNodeLinks(string nodeId);
    public RouteLink? Connect(string sourceNodeId, string? sourcePortId, string targetNodeId, string? targetPortId, float volume = 1.0f, bool isMuted = false);
    public bool Disconnect(string linkId);
    public RoutingMutationKind UpdateNodeFromViewModel(...);
    public void UpdateLinkParameters(string linkId, float volume, bool isMuted);
    public void RecalculateGraphState();
}
```

---

## 2. Динамический узел-повторитель (`AudioMixerNode`)

Поддерживает инвариант `X занятых + 1 свободный` для входных и выходных пинов:

```csharp
public sealed class AudioMixerNode : AudioNode
{
    public QualityMode QualityMode { get; set; }
    public AudioFormat? BusFormat { get; set; }
    public bool EnableSafetyLimiter { get; set; }

    public AudioPin GetOrCreateInputPin(string? requestedPinId, IReadOnlyCollection<RouteLink> activeIncomingLinks);
    public AudioPin GetOrCreateOutputPin(string? requestedPinId, IReadOnlyCollection<RouteLink> activeOutgoingLinks);
    public void SyncDynamicPins(IEnumerable<RouteLink> incomingLinks, IEnumerable<RouteLink> outgoingLinks);
}
```

---

## 3. Шкала громкости, Peak Hold и Диагностика (`NodeViewModel`)

```csharp
public sealed partial class NodeViewModel : ViewModelBase
{
    public const double NodeCardWidth = 292.0;
    public const double PeakMeterTrackWidth = 268.0;
    public const double MinMeterDb = -48.0;
    public const double XrunWarningDurationSeconds = 5.0;
    public const double PeakHoldDurationSeconds = 5.0;

    public float PeakLevel { get; set; }
    public float PeakHoldLevel { get; }
    public bool IsClipping { get; }
    public double PeakDecibels { get; }
    public double PeakHoldDecibels { get; }
    public string PeakDbText { get; }
    public string PeakHoldDbText { get; }
    public double PeakLevelWidth { get; }
    public double PeakHoldOffset { get; }
    public bool ShowPeakHoldMarker { get; }
    public string StatusBannerText { get; }

    public void UpdatePeakLevel(float rawLevel, DateTimeOffset now);
    public void ResetPeakAndClip();
    public void UpdateXrunState(long underruns, long overruns, DateTimeOffset now);
    public void ResetDiagnostics();
}
```

---

## 4. Фоновый режим и системный трей (`TrayIconService` & `MemoryOptimizer`)

```csharp
public sealed class TrayIconService : IDisposable
{
    public Func<bool>? IsEngineRunningProvider { get; set; }
    public Func<(long Underruns, long Overruns)>? XrunStatsProvider { get; set; }

    public event EventHandler? RestoreRequested;
    public event EventHandler? ToggleEngineRequested;
    public event EventHandler? ResetXrunRequested;
    public event EventHandler? ExitRequested;

    public void Show(string? tooltip = null);
    public void UpdateTooltip(string tooltip);
    public void Hide();
}

public static class MemoryOptimizer
{
    public static void OptimizeForBackgroundMode(bool isAudioEngineRunning = true);
}
```