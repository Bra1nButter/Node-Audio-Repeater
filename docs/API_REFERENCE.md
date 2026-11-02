# Справочник API и спецификации форматов Node Audio Repeater

## 1. Доменная модель графа (`NodeAudioRepeater.Core.Graph`)

### 1.1 `AudioRoutingGraphModel`
Потокобезопасный DAG-контейнер для аудиоузлов и маршрутов:

```csharp
public sealed partial class AudioRoutingGraphModel : IAudioRoutingGraph
{
    public IReadOnlyList<AudioNode> Nodes { get; }
    public IReadOnlyList<RouteLink> Links { get; }

    public void AddNode(AudioNode node);
    public bool RemoveNode(string nodeId);
    public RouteLink Connect(string sourceNodeId, string targetNodeId, RouteParameters? parameters = null);
    public RouteLink Connect(string sourceNodeId, string sourcePortId, string targetNodeId, string targetPortId, RouteParameters? parameters = null);
    public bool Disconnect(string linkId);
    public bool Disconnect(string sourceNodeId, string targetNodeId);
    public void SetVolume(string entityId, float volume);
    public void SetMute(string entityId, bool muted);
    public void Clear();

    // Запросы и топология (в файле AudioRoutingGraphModel.Validation.cs)
    public AudioNode? GetNode(string nodeId);
    public RouteLink? GetLink(string linkId);
    public IEnumerable<RouteLink> GetIncomingLinks(string targetNodeId);
    public IEnumerable<RouteLink> GetOutgoingLinks(string sourceNodeId);
    public bool CanConnect(string sourceNodeId, string targetNodeId, out string? reason);
    public GraphValidationResult Validate();
    public TopologicalSortResult GetTopologicalOrder();
}
```

---

## 2. DSP и обработка сигналов (`NodeAudioRepeater.Core.Dsp`)

### 2.1 `ISincResampler` & `SincResampler`
Полифазный sinc-ресэмплер с окном Кайзера:

```csharp
public interface ISincResampler : IDisposable
{
    int SourceSampleRate { get; }
    int TargetSampleRate { get; }
    int Channels { get; }
    double NominalRatio { get; }
    double CurrentRatio { get; set; }

    void ProcessInterleaved(ReadOnlySpan<float> input, Span<float> output, out int framesConsumed, out int framesProduced);
    void ProcessPlanar(float[][] inputChannels, int inputOffset, int inputFrames, float[][] outputChannels, int outputOffset, int outputCapacity, out int framesConsumed, out int framesProduced);
    void Reset();
}
```

Статические методы проектирования фильтра (`SincResampler.FilterDesign.cs`):
```csharp
public static float[] GenerateKaiserPolyphaseFilter(ResamplerConfig config);
public static float DotProduct32(ReadOnlySpan<float> coeffs, ReadOnlySpan<float> samples);
```

### 2.2 `BitDepthConverter` & `BufferConverter`
Преобразователи разрядности с поддержкой PCM16, PCM24, PCM32 и IEEE Float32, а также TPDF-дизеринга:

```csharp
public static unsafe class BitDepthConverter
{
    public static void ConvertToFloat32(ReadOnlySpan<byte> sourceBytes, Span<float> destination, int frameCount, int channelCount, int bitDepth, AudioEncoding encoding);
    public static void ConvertFromFloat32(ReadOnlySpan<float> source, Span<byte> destinationBytes, int frameCount, int channelCount, int bitDepth, AudioEncoding encoding, DitherType ditherType = DitherType.None, DitherGenerator? ditherGen = null);
}
```

---

## 3. Аудиодвижок и выполнение графа (`NodeAudioRepeater.Engine`)

### 3.1 `LockFreeSpscRingBuffer<T>`
Кольцевой буфер без блокировок с контролем выравнивания кадров:

```csharp
public sealed class LockFreeSpscRingBuffer<T> where T : struct
{
    public int Capacity { get; }
    public int Alignment { get; }
    public int Count { get; }
    public float FillRatio { get; }
    public long UnderrunCount { get; }
    public long OverrunCount { get; }

    public LockFreeSpscRingBuffer(int minimumCapacity, int elementAlignment = 1);
    public int Write(ReadOnlySpan<T> source);
    public int Read(Span<T> destination);
    public int DiscardOldest(int maxElementsToDiscard);
    public void Reset();
    public void ResetCounters();
}
```

### 3.2 `AudioGraphEngine`
Оркестратор аудиопотоков:

```csharp
public sealed partial class AudioGraphEngine : IDisposable
{
    public event EventHandler<(string NodeId, string? ErrorMessage)>? NodeErrorChanged;

    public bool IsRunning { get; }
    public int BufferFrameSize { get; }
    public bool EnableXrunProtection { get; set; }
    public GraphExecutionPlan? ActivePlan { get; }
    public AudioRoutingGraphModel? Graph { get; }
    public IReadOnlyDictionary<string, IAudioStreamClient> ActiveClients { get; }

    public void SetGraph(AudioRoutingGraphModel graph, int bufferFrameSize = 128);
    public void Start();
    public void Stop();
    public void ProcessAudioBlock(int frameCount, float deltaSeconds = 0.001f);
    public void SynchronizeStreamClients();
    public void HandleCaptureCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount);
    public void HandleRenderCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount);
    public float GetNodePeakLevel(string nodeId);

    // Диагностика и перезапуск (AudioGraphEngine.Diagnostics.cs)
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

## 4. Модели представления интерфейса (`NodeAudioRepeater.App.ViewModels`)

### 4.1 `NodeViewModel`
Карточка узла на холсте и строка в табличной конфигурации:

```csharp
public sealed partial class NodeViewModel : ViewModelBase
{
    public string Id { get; set; }
    public string Name { get; set; }
    public AudioNodeType NodeType { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public float Volume { get; set; }
    public bool IsMuted { get; set; }
    public int SampleRate { get; set; }
    public int BitDepth { get; set; }
    public int Channels { get; set; }
    public int BufferFrameSize { get; set; }
    public bool ExclusiveMode { get; set; }
    public QualityMode QualityMode { get; set; }
    public bool EnableLimiter { get; set; }
    public float PeakLevel { get; set; }

    // Устройства (NodeViewModel.Devices.cs)
    public AudioDeviceInfo? SelectedDevice { get; set; }
    public string DeviceId { get; set; }
    public string DeviceDisplayName { get; set; }
    public void SyncAvailableDevices(IEnumerable<AudioDeviceInfo> captureDevices, IEnumerable<AudioDeviceInfo> renderDevices);

    // Диагностика тревог (NodeViewModel.Diagnostics.cs)
    public bool HasError { get; }
    public string? ErrorMessage { get; }
    public bool HasXrunWarning { get; }
    public long NodeUnderruns { get; }
    public long NodeOverruns { get; }
    public DateTimeOffset? LastXrunTimestamp { get; }
    public NodeAlertState AlertState { get; }
    public bool HasAnyAlert { get; }
    public string? AlertBannerText { get; }

    public void SetError(string? message);
    public void ClearError();
    public void UpdateXrunState(long underruns, long overruns, DateTimeOffset now);
    public void ClearXrunWarning();
    public void ResetDiagnostics();
}
```

### 4.2 `MainViewModel`
Главная модель представления:
- `IsAllSystemDevicesShown` / `ToggleAllSystemDevices()`: включение и выключение режима отображения всех устройств с селективным скрытием неиспользуемых.
- `AutoLayoutNodes()`: авто-выравнивание повторителей в геометрической середине между зависимыми узлами.
- `ZoomAtPoint(scale, x, y)`: зумирование с привязкой к координатам курсора мыши.
- `ApplyDslText()` / `SyncGraphToDslAndTable()`: синхронизация текстового DSL и визуального графа.
- `RestartNode(NodeViewModel node)`: изолированный перезапуск узла в WASAPI.