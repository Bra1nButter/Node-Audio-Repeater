# Справочник API и спецификации форматов Node Audio Repeater

## 1. Контекст многочастотного выполнения (`GraphExecutionContext`)

Хранит пул предвыделенных слотов памяти и актуальное число кадров в каждом слоте для точной согласованности частот дискретизации:

```csharp
public sealed class GraphExecutionContext
{
    public AudioScratchBufferPool Pool { get; }
    public int FrameCount { get; }
    public float DeltaTimeSeconds { get; }
    public long SampleTimeFrames { get; }

    public Span<float> GetBuffer(int slotIndex, int frameCount, int channelCount);
    public int GetSlotFrames(int slotIndex);
    public void SetSlotFrames(int slotIndex, int frameCount);
    public void ResetSlotFrames();
}
```

---

## 2. Координатор потоков, XRun-защиты и поузловой диагностики (`AudioGraphEngine`)

```csharp
public sealed class AudioGraphEngine : IDisposable
{
    public event EventHandler<(string NodeId, string? ErrorMessage)>? NodeErrorChanged;

    public bool IsRunning { get; }
    public bool EnableXrunProtection { get; set; }
    public GraphExecutionPlan? ActivePlan { get; }
    public IReadOnlyDictionary<string, IAudioStreamClient> ActiveClients { get; }

    public void SetGraph(AudioRoutingGraphModel graph, int bufferFrameSize = 128);
    public void SynchronizeStreamClients();
    public void HandleCaptureCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount);
    public void HandleRenderCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount);
    public float GetNodePeakLevel(string nodeId);

    // Поузловой мониторинг ошибок, XRun и изолированный перезапуск узла
    public string? GetNodeError(string nodeId);
    public bool HasNodeError(string nodeId);
    public void ReportNodeError(string nodeId, string errorMessage);
    public void ClearNodeError(string nodeId);
    public void ClearAllNodeErrors();
    public (long Underruns, long Overruns) GetNodeXrunCounts(string nodeId);
    public void ResetNodeXrunCounters(string nodeId);
    public void RestartNode(string nodeId);
}
```

---

## 3. Автомат состояний тревоги узла (`NodeViewModel` & `NodeAlertState`)

```csharp
public enum NodeAlertState
{
    None = 0,
    XrunWarning = 1,
    Error = 2
}

public sealed class NodeViewModel : ViewModelBase
{
    public const double XrunWarningDurationSeconds = 5.0;

    public bool HasError { get; }
    public string? ErrorMessage { get; }
    public bool HasXrunWarning { get; }
    public long NodeUnderruns { get; }
    public long NodeOverruns { get; }
    public DateTimeOffset? LastXrunTimestamp { get; }
    public NodeAlertState AlertState { get; }
    public bool HasAnyAlert { get; }
    public string? AlertBannerText { get; }

    public RelayCommand RestartNodeCommand { get; }

    public void SetError(string? message);
    public void ClearError();
    public void UpdateXrunState(long underruns, long overruns, DateTimeOffset now);
    public void ClearXrunWarning();
    public void ResetDiagnostics();
}
```

---

## 4. Управление устройствами, раскладкой и телеметрией (`MainViewModel`)

В `MainViewModel`:
- `IsAllSystemDevicesShown` / `ToggleAllSystemDevices()`: переключатель режима отображения всех системных входов и выходов (`On/Off`).
- `ShowAllSystemDevices()`: добавляет на граф все активные устройства захвата и рендера системы.
- `HideUnconnectedSystemDevices()`: удаляет с графа только те узлы, у которых нет активных связей в `Connections`.
- `AutoLayoutNodes()` / `AutoLayoutNodesCore()`: размещает узлы-повторители в геометрической середине (`midpoint`) между связанными с ними узлами с симметричным устранением коллизий.
- `RestartNode(NodeViewModel node)`: сбрасывает ошибки и счетчики XRun узла и перезапускает его аппаратный поток в `DesktopAudioService`.
- `UpdateNodeTelemetry(DateTimeOffset? timestampOverride = null)`: опрашивает уровни сигнала, ошибки и счетчики XRun по каждому узлу, управляя состояниями пульсации «Эхо» и 5-секундным таймером затухания XRun.