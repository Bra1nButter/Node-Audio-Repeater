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
    public RoutingMutationKind UpdateNodeFromViewModel(..., bool enableLimiter, bool enableKeepAlive = false, bool notify = true);
    public void UpdateLinkParameters(string linkId, float volume, bool isMuted);
    public void RecalculateGraphState();
}
```

---

## 2. Динамические порты узлов (`AudioNode`, `InputDeviceNode`, `OutputDeviceNode`, `AudioMixerNode`) и Анти-сон (`VolumeStep`)

Все типы узлов наследуют систему динамического масштабирования портов (`X занятых + 1 свободный`) из базового класса `AudioNode` в соответствии со своей направленностью:

```csharp
public abstract class AudioNode
{
    public virtual bool SupportsDynamicInputPins { get; }  // true для Mixer и OutputDevice
    public virtual bool SupportsDynamicOutputPins { get; } // true для Mixer и InputDevice

    public IReadOnlyList<AudioPin> InputPins { get; }
    public IReadOnlyList<AudioPin> OutputPins { get; }

    public AudioPin GetOrCreateInputPin(string? requestedPinId, IReadOnlyCollection<RouteLink> activeIncomingLinks);
    public AudioPin GetOrCreateOutputPin(string? requestedPinId, IReadOnlyCollection<RouteLink> activeOutgoingLinks);
    public virtual void SyncDynamicPins(IEnumerable<RouteLink> incomingLinks, IEnumerable<RouteLink> outgoingLinks);
}

public sealed class InputDeviceNode : AudioNode
{
    public override bool SupportsDynamicInputPins => false;
    public override bool SupportsDynamicOutputPins => true;
    public AudioPin DefaultOutputPin { get; } // Возвращает свободный выходной пин (X + 1)
}

public sealed class OutputDeviceNode : AudioNode
{
    public override bool SupportsDynamicInputPins => true;
    public override bool SupportsDynamicOutputPins => false;
    public AudioPin DefaultInputPin { get; } // Возвращает свободный входной пин (X + 1)
}

public sealed class AudioMixerNode : AudioNode
{
    public override bool SupportsDynamicInputPins => true;
    public override bool SupportsDynamicOutputPins => true;
    public QualityMode QualityMode { get; set; }
    public AudioFormat? BusFormat { get; set; }
    public bool EnableSafetyLimiter { get; set; }
    public bool EnableKeepAlive { get; set; } // Генерация 18 Гц (-72 dBFS) против засыпания колонок
    public AudioPin DefaultInputPin { get; }
    public AudioPin DefaultOutputPin { get; }
}

public sealed class VolumeStep : IGraphExecutionStep
{
    public const double KeepAliveFrequencyHz = 18.0;
    public const float KeepAliveAmplitude = 0.00025f; // -72 dBFS

    public bool EnableKeepAlive { get; set; }
    public float ConsumePeak();
}
```

В `AudioRoutingGraphModel`:
```csharp
public void SyncAllDynamicPins();
```

В `GraphExecutionPlan`:
```csharp
public bool TrySetVolume(string entityId, float volume);
public bool TrySetMute(string entityId, float muted);
public bool TrySetKeepAlive(string nodeId, bool enabled);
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
```