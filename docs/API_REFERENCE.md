# Справочник API и спецификации форматов Node Audio Repeater

## 1. Спецификация JSON-пресетов (Preset Schema)

Конфигурация маршрутизации сериализуется с использованием Source-Generated `System.Text.Json` сериализатора в файл с расширением `.json`.

### 1.1 Структура корневого объекта `GraphPresetDto`

```json
{
  "name": "Live Performance Setup",
  "engineSettings": {
    "defaultLatency": 64,
    "lockFreeBufferSize": 4096
  },
  "nodes": [
    {
      "id": "mic-in",
      "type": "InputDevice",
      "name": "Studio Microphone",
      "position": { "x": 100.0, "y": 150.0 },
      "deviceId": "{0.0.1.00000000}.{a1b2c3d4-...}",
      "format": {
        "sampleRate": 48000,
        "bitDepth": 32,
        "channels": 2,
        "encoding": "IeeeFloat"
      },
      "bufferSize": 64,
      "exclusiveMode": false,
      "qualityMode": "AutoBestSource",
      "volume": 1.0,
      "isMuted": false,
      "ports": [
        {
          "id": "port-out-1",
          "name": "Out",
          "direction": "Output",
          "channels": 2
        }
      ]
    }
  ],
  "links": [
    {
      "id": "link-mic-mixer",
      "sourceNodeId": "mic-in",
      "sourcePortId": "port-out-1",
      "targetNodeId": "main-mixer",
      "targetPortId": "port-in-1",
      "volume": 0.95,
      "isMuted": false,
      "channelMatrix": [
        [1.0, 0.0],
        [0.0, 1.0]
      ]
    }
  ]
}
```

### 1.2 Описание полей DTO:

- `GraphPresetDto`:
  - `name` (string): Читаемое название пресета.
  - `engineSettings` (`EngineSettingsDto`): Глобальные параметры аудиодвижка (размер буфера по умолчанию, размер кольцевого буфера).
  - `nodes` (`List<NodePresetDto>`): Список нод графа.
  - `links` (`List<LinkPresetDto>`): Список направленных соединений между портами нод.
- `NodePresetDto`:
  - `id` (string): Уникальный строковый идентификатор вершины.
  - `type` (enum): `InputDevice` (0), `OutputDevice` (1), `Mixer` (2), `Processing` (3).
  - `name` (string): Пользовательское имя ноды.
  - `position` (`NodePositionDto`): Координаты `(X, Y)` на визуальном полотне.
  - `deviceId` (string?): Идентификатор конечной точки Windows Audio Endpoint.
  - `format` (`AudioFormatDto`): Частота дискретизации, битность, количество каналов, формат кодирования (`Pcm` или `IeeeFloat`).
  - `bufferSize` (int): Размер аппаратного кванта буфера в кадрах.
  - `exclusiveMode` (bool): Флаг монопольного захвата/вывода WASAPI.
  - `qualityMode` (enum): `Manual` (0), `AutoWorstSource` (1), `AutoBestSource` (2).
  - `volume` (float): Коэффициент усиления от 0.0 до 2.0.
  - `isMuted` (bool): Флаг глушения канала.
- `LinkPresetDto`:
  - `id` (string): Идентификатор соединения.
  - `sourceNodeId` / `sourcePortId`: Идентификаторы источника.
  - `targetNodeId` / `targetPortId`: Идентификаторы приемника.
  - `volume` (float): Коэффициент усиления маршрута (0.0–2.0).
  - `isMuted` (bool): Флаг глушения маршрута.
  - `channelMatrix` (float[][]?): Матрица весовых коэффициентов микширования каналов $M \times N$.

---

## 2. Грамматика DSL (String Routing Grammar)

Скрипт маршрутизации использует компактный построчный синтаксис, оптимизированный для быстрого чтения и написания.

### 2.1 EBNF Спецификация:

```ebnf
Script          ::= { Line } ;
Line            ::= [ Comment | NodeStatement | RouteStatement ] NewLine ;
Comment         ::= ( '#' | '//' ) { Character } ;

NodeStatement   ::= 'NODE:' NodeId { '|' NodeAttribute } ;
NodeId          ::= Identifier ;
NodeAttribute   ::= 'Name=' StringLiteral
                  | 'Type=' ( 'Input' | 'Output' | 'Mixer' )
                  | 'DeviceId=' StringLiteral
                  | 'Rate=' Integer
                  | 'Bits=' Integer
                  | 'Ch=' Integer
                  | 'Buffer=' Integer
                  | 'Vol=' Percentage
                  | 'Mute=' Boolean
                  | 'Quality=' QualityValue
                  | 'Limiter=' ( 'On' | 'Off' | Boolean )
                  | 'Pos=' '(' Number ',' Number ')' ;

RouteStatement  ::= ( 'ROUTE:' | '' ) NodeId '->' NodeId { '|' RouteAttribute } ;
RouteAttribute  ::= 'Vol=' Percentage
                  | 'Mute=' Boolean ;

Percentage      ::= Number [ '%' ] ;
QualityValue    ::= 'AutoBest' | 'AutoWorst' | 'Manual'
                  | '"auto (лучший источник)"' | '"auto (худший источник)"' ;
Boolean         ::= 'True' | 'False' | 'true' | 'false' ;
```

---

## 3. Программный интерфейс ядра (C# Core & Engine API)

### 3.1 `AudioRoutingGraphModel` (`NodeAudioRepeater.Core.Graph`)
Управляет топологией графа аудиоканалов:
```csharp
public class AudioRoutingGraphModel
{
    public IReadOnlyCollection<AudioNode> Nodes { get; }
    public IReadOnlyCollection<AudioRouteLink> Links { get; }

    public void AddNode(AudioNode node);
    public void RemoveNode(string nodeId);
    public AudioRouteLink Connect(string sourceNodeId, string targetNodeId, RouteParameters? parameters = null);
    public void Disconnect(string linkId);
    public bool HasCycles();
    public IReadOnlyList<AudioNode> TopologicalSort();
}
```

### 3.2 `RcuPlanCompiler` (`NodeAudioRepeater.Engine.Graph`)
Компилирует топологический граф в неизменяемый план выполнения с сохранением фильтров и сглаживания:
```csharp
public class RcuPlanCompiler
{
    public GraphExecutionPlan Compile(AudioRoutingGraphModel graph, GraphExecutionPlan? previousPlan = null);
}
```

### 3.3 `PlanReclamationCoordinator` (`NodeAudioRepeater.Engine.Graph`)
Обеспечивает атомарную замену планов без блокировок и безопасную утилизацию устаревших планов:
```csharp
public class PlanReclamationCoordinator : IDisposable
{
    public void SwapPlan(GraphExecutionPlan newPlan);
    public void ExecuteAudioBlock(int frameCount);
}
```

### 3.4 `SincResampler` (`NodeAudioRepeater.Core.Dsp`)
Высокоточный полосовой ресэмплер реального времени:
```csharp
public class SincResampler
{
    public int SourceSampleRate { get; }
    public int TargetSampleRate { get; }
    public int Channels { get; }

    public int Process(ReadOnlySpan<float> input, Span<float> output);
    public void Reset();
}
```

### 3.5 `VolumeSmoother` (`NodeAudioRepeater.Core.Dsp`)
Плавный интерполятор коэффициента усиления без щелчков:
```csharp
public class VolumeSmoother
{
    public float CurrentVolume { get; }
    public float TargetVolume { get; set; }
    public bool IsMuted { get; set; }

    public void Process(Span<float> buffer, int frameCount, int channels);
}
```
