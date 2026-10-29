# Справочник API и спецификации форматов Node Audio Repeater

## 1. Спецификация JSON-пресетов (`GraphPresetDto`)

Конфигурация маршрутизации сохраняется в формате JSON с помощью Source-Generated `System.Text.Json`.

```json
{
  "name": "Low-Latency Studio Setup",
  "engineSettings": {
    "defaultLatency": 64,
    "masterSampleRate": 48000,
    "enableMmcss": true
  },
  "nodes": [
    {
      "id": "in-mic",
      "type": "InputDevice",
      "name": "Studio Microphone",
      "position": { "x": 60.0, "y": 100.0 },
      "deviceId": "{0.0.1.00000000}.{a1b2c3d4-...}",
      "format": {
        "sampleRate": 48000,
        "bitDepth": 24,
        "channels": 2,
        "encoding": "Pcm"
      },
      "bufferSize": 64,
      "exclusiveMode": false,
      "qualityMode": "AutoBestSource",
      "volume": 1.0,
      "isMuted": false,
      "ports": [
        {
          "id": "out-0",
          "name": "Capture Out",
          "direction": "Output",
          "channels": 2
        }
      ]
    }
  ],
  "links": [
    {
      "id": "link-in-mic-repeater-main",
      "sourceNodeId": "in-mic",
      "sourcePortId": "out-0",
      "targetNodeId": "repeater-main",
      "targetPortId": "in-0",
      "volume": 1.0,
      "isMuted": false
    }
  ]
}
```

---

## 2. Спецификация файла настроек приложения (`app_settings.json`)

Хранится в `%APPDATA%\NodeAudioRepeater\app_settings.json` и управляется сервисом `AppSettingsService`:

```json
{
  "AutoStartWithWindows": true,
  "AutoStartEngineOnLaunch": true,
  "StartMinimized": false,
  "DefaultBufferFrameSize": 64,
  "EnableXrunProtection": true,
  "EnableExclusiveModeByDefault": false,
  "ShowMinimap": true
}
```

---

## 3. Грамматика DSL (String Routing Grammar)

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
```

---

## 4. Программный интерфейс C# (Core, Engine & App)

### 4.1 `LockFreeSpscRingBuffer<T>` (`NodeAudioRepeater.Engine.Graph`)
Неблокирующий кольцевой буфер с выравниванием кэш-линий (128 байт) и поддержкой сброса устаревших данных:
```csharp
public sealed class LockFreeSpscRingBuffer<T> where T : struct
{
    public int Capacity { get; }
    public int Count { get; }
    public long UnderrunCount { get; }
    public long OverrunCount { get; }

    public int Write(ReadOnlySpan<T> source);
    public int Read(Span<T> destination);
    public int DiscardOldest(int maxElementsToDiscard);
    public void Reset();
    public void ResetCounters();
}
```

### 4.2 `AudioGraphEngine` (`NodeAudioRepeater.Engine.Graph`)
Координатор выполнения аудиографа с квантовым разбиением блоков и защитой XRun:
```csharp
public sealed class AudioGraphEngine : IDisposable
{
    public bool IsRunning { get; }
    public bool EnableXrunProtection { get; set; }
    public GraphExecutionPlan? ActivePlan { get; }

    public void SetGraph(AudioRoutingGraphModel graph, int bufferFrameSize = 128);
    public void SynchronizeStreamClients();
    public void HandleCaptureCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount);
    public void HandleRenderCallback(string nodeId, Span<float> buffer, int frameCount, int channelCount);
    public float GetNodePeakLevel(string nodeId);
}
```

### 4.3 `AppSettingsService` (`NodeAudioRepeater.App.Services`)
Сервис сохранения настроек и управления автозапуском Windows через реестр:
```csharp
public sealed class AppSettingsService
{
    public const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string AppRegistryValueName = "NodeAudioRepeater";

    public AppSettingsModel Load();
    public void Save(AppSettingsModel settings);
    public bool IsWindowsAutoStartConfigured();
    public bool SetWindowsAutoStart(bool enable, string? customExecutablePath = null);
}
```