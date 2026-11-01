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

## 2. Разрешение режимов качества (`QualityModeResolver` & `MainViewModel`)

```csharp
public sealed class QualityModeResolver : IQualityModeResolver
{
    public AudioFormat Resolve(
        QualityMode mode,
        IReadOnlyList<AudioFormat> sourceFormats,
        AudioFormat? manualFormat = null);
}
```

В `MainViewModel`:
- `ResolveAutoQualityModes()`: обходит узлы графа в топологическом порядке и обновляет `SampleRate`, `BitDepth`, `Channels` для всех узлов с режимами `QualityMode.AutoBestSource` и `QualityMode.AutoWorstSource`.
- `ConnectPins(NodePinViewModel sourcePin, NodePinViewModel targetPin)`: при соединении `InputDevice` напрямую с `OutputDevice` (если `AutoCreateRepeaterOnDirectConnect == true`) автоматически создает промежуточный `NodeViewModel` типа `AudioNodeType.Mixer` и формирует маршрут `Input -> Repeater -> Output`.

---

## 3. Координатор потоков и XRun-защиты (`AudioGraphEngine`)

```csharp
public sealed class AudioGraphEngine : IDisposable
{
    public bool IsRunning { get; }
    public bool EnableXrunProtection { get; set; }
    public GraphExecutionPlan? ActivePlan { get; }
    public IReadOnlyDictionary<string, IAudioStreamClient> ActiveClients { get; }

    public void SetGraph(AudioRoutingGraphModel graph, int bufferFrameSize = 128);
    public void SynchronizeStreamClients();
    public void HandleCaptureCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount);
    public void HandleRenderCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount);
    public float GetNodePeakLevel(string nodeId);
}
```