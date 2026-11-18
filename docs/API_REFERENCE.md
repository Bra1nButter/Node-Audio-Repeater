# Справочник API Node Audio Repeater

## 1. Центральное хранилище состояния (`AudioRoutingStateStore`) и История (`UndoRedoService`)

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
    public RoutingMutationKind UpdateNodeFromViewModel(..., bool enableLimiter, bool enableKeepAlive = false, bool notify = true);
    public void UpdateLinkParameters(string linkId, float volume, bool isMuted);
    public void RecalculateGraphState();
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

---

## 2. Динамические порты узлов (`AudioNode`), Усиление до 400% и Анти-сон (`VolumeStep`)

```csharp
public abstract class AudioNode
{
    public virtual bool SupportsDynamicInputPins { get; }  // true для Mixer и OutputDevice
    public virtual bool SupportsDynamicOutputPins { get; } // true для Mixer и InputDevice
    public virtual float MaxVolume { get; }                // 4.0f (400%) для Mixer, 2.0f (200%) для устройств

    public IReadOnlyList<AudioPin> InputPins { get; }
    public IReadOnlyList<AudioPin> OutputPins { get; }

    public AudioPin GetOrCreateInputPin(string? requestedPinId, IReadOnlyCollection<RouteLink> activeIncomingLinks);
    public AudioPin GetOrCreateOutputPin(string? requestedPinId, IReadOnlyCollection<RouteLink> activeOutgoingLinks);
    public virtual void SyncDynamicPins(IEnumerable<RouteLink> incomingLinks, IEnumerable<RouteLink> outgoingLinks);
}

public sealed class VolumeStep : IGraphExecutionStep
{
    public const double KeepAliveFrequencyHz = 18.0;
    public const float KeepAliveAmplitude = 0.005f; // -46 dBFS (усиленный анти-сон сигнал)

    public bool EnableKeepAlive { get; set; }
    public float ConsumePeak();
}
```

В `MainViewModel`:
```csharp
public const int MaxUndoHistorySize = 30;
public bool CanUndo { get; }
public bool CanRedo { get; }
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

## 3. Шкала громкости, Выделение, Качество и Диагностика (`NodeViewModel` / `ConnectionViewModel`)

```csharp
public sealed partial class NodeViewModel : ViewModelBase
{
    public const double NodeCardWidth = 292.0;
    public const double PeakMeterTrackWidth = 268.0;
    public const double MinMeterDb = -48.0;
    public const double XrunWarningDurationSeconds = 5.0;
    public const double PeakHoldDurationSeconds = 5.0;

    public double VisualHeight { get; set; }
    public bool IsManualQualityMode { get; } // true только при IsMixerNode && QualityMode == Manual
    public bool IsAutoQualityMode { get; }
    public bool IsReadOnlyFormatNode { get; }

    public double MaxVolume { get; } // 4.0 (400%) для Повторителя, 2.0 (200%) для Входа/Выхода
    public bool EnableLimiter { get; set; }
    public bool EnableKeepAlive { get; set; }
    public RelayCommand ToggleKeepAliveCommand { get; }

    public float PeakLevel { get; set; }
    public float PeakHoldLevel { get; set; }
    public bool IsClipping { get; }
    public double PeakDecibels { get; }
    public double PeakHoldDecibels { get; }
    public string PeakDbText { get; }
    public string PeakHoldDbText { get; }
    public double PeakLevelWidth { get; }
    public double PeakHoldOffset { get; }
    public bool ShowPeakHoldMarker { get; }
    public string StatusBannerText { get; }
}

public sealed class ConnectionViewModel : ViewModelBase
{
    public bool IsSelected { get; set; }
    public bool IsHovered { get; set; }
}
```