# Project: Windows Desktop Multi-Channel Audio Repeater & Routing Application

## Architecture
The application is structured into modular layers targeting .NET 10 (`net10.0` / `net10.0-windows`), separating real-time audio DSP, WASAPI hardware driver integration, UI presentation, and configuration persistence:

```
+---------------------------------------------------------------------------------------------------------+
|                                        NodeAudioRepeater.App (WPF)                                      |
|  - Modern Dark Pro-Audio UI                                                                             |
|  - Interactive Node Graph Canvas (Draggable nodes, Cubic Bezier splines, Port docking, Snap-to-grid)    |
|  - Tabular View (DataGrid, batch mute/gain, search, sorting) & DSL Text Editor (EBNF parser & linter)   |
|  - GraphSyncCoordinator (Two-way synchronization with origin tagging & re-entrancy suppression)          |
|  - Real-time Decoupled Level Meters (Peak/RMS ballistics, clip-hold indicators @ 60 FPS)                |
+---------------------------------------------------------------------------------------------------------+
                                                     |
                                                     v
+---------------------------------------------------------------------------------------------------------+
|                                        NodeAudioRepeater.Core                                           |
|  - AudioRoutingGraphModel: SSoT M:N DAG topology, nodes, links, mixing & splitting                      |
|  - Lock-Free RCU Plan Compiler: Generates immutable execution plans for atomic swapping                 |
|  - DSP Processing Pipeline:                                                                             |
|    * Canonical 32-bit Float processing with SIMD acceleration                                           |
|    * High-fidelity Polyphase Kaiser Sinc Resampler (44.1k, 48k, 96k, 192k)                              |
|    * Closed-loop PI Watermark Controller with adaptive ratio (+/- 50 ppm) for zero clock drift           |
|    * Bit-depth converters (16-bit PCM, 24-bit packed, 32-bit Float) with TPDF Dithering                 |
|    * ITU-R BS.775 Channel Matrix (Mono, Stereo, 5.1 surround downmix/upmix, arbitrary weights)          |
|    * Per-route Volume Faders (0.0 to 2.0 / +6dB) with buffer-linear anti-click interpolation            |
|    * Soft-knee Peak Saturation limiter                                                                  |
|    * Quality Mode Resolvers ("Auto worst source", "Auto best source", Manual)                           |
|  - Serialization Engine: Strongly typed JSON import/export matching schema                              |
|  - SPSC Lock-Free Circular Ring Buffers with 64-byte cache-line padding                                 |
+---------------------------------------------------------------------------------------------------------+
                                                     |
                                                     v
+---------------------------------------------------------------------------------------------------------+
|                                       NodeAudioRepeater.Engine                                          |
|  - Windows Core Audio / WASAPI Driver Interop (NAudio.Wasapi / COM interop)                             |
|  - WASAPI Exclusive Mode (1-3ms latency, 64-128 frames) with buffer alignment fallback                   |
|  - WASAPI Low-Latency Shared Mode (IAudioClient3) with shared system audio fallback                     |
|  - Event-Driven audio callback streaming loop with MMCSS Pro Audio thread priority (Priority 26)        |
|  - IMMDeviceEnumerator discovery, IMMNotificationClient hotplug detection, and failover recovery        |
+---------------------------------------------------------------------------------------------------------+
                                                     |
                                                     v
+---------------------------------------------------------------------------------------------------------+
|                                    tests/NodeAudioRepeater.Tests                                        |
|  - Comprehensive 4-Tier Test Suite (Tiers 1-4) covering all features, boundaries, pairwise, scenarios    |
+---------------------------------------------------------------------------------------------------------+
```

---

## Feature Inventory
Every feature identified during the Survey phase is mapped to a concrete milestone below:

| # | Feature | Description | Milestone | Source |
|---|---------|-------------|-----------|--------|
| 1 | WASAPI Device Discovery | Enumerate active capture/render endpoints, friendly names, IDs, and formats | M1 | Survey R1 |
| 2 | WASAPI Exclusive Streaming | Ultra-low-latency exclusive capture/render bypassing Windows audio engine | M1 | Survey R1 |
| 3 | WASAPI Shared Streaming | Low-latency shared mode capture/render via `IAudioClient3` for compatibility | M1 | Survey R1 |
| 4 | Configurable Hardware Buffers | Real hardware buffer frame sizes (64, 128, 256, 512 frames) with alignment fallback | M1 | Survey R1 |
| 5 | Event-Driven Streaming Loop | Kernel-signaled event callback loops with MMCSS Pro Audio thread prioritization | M1 | Survey R1 |
| 6 | Device Invalidation Recovery | Hotplug notification client and automatic recovery from `AUDCLNT_E_DEVICE_INVALIDATED` | M1 | Survey R1 |
| 7 | Canonical Float32 DSP Pipeline | Standardized internal 32-bit floating-point processing with SIMD operations | M2 | Survey R1 |
| 8 | High-Fidelity Sinc Resampler | Polyphase Kaiser-windowed sinc resampler for 44.1k, 48k, 96k, 192k | M2 | Survey R1 |
| 9 | Closed-Loop Drift Compensation | PI watermark regulation adjusting resampler ratio by $\pm 50\text{ ppm}$ for zero drift | M2 | Survey R1 |
| 10 | Bit-Depth Conversion & Dither | 16-bit PCM, 24-bit packed, 32-bit float converters with TPDF dither | M2 | Survey R1 |
| 11 | Channel Matrix Downmix/Upmix | ITU-R BS.775 matrixing for mono, stereo, surround, and custom channel weights | M2 | Survey R1 |
| 12 | Anti-Click Volume Fader | Faders 0.0 to 2.0 (+6dB) with frame-by-frame linear interpolation & soft knee limiter | M2 | Survey R1 |
| 13 | Quality Mode Engine | Automatic format resolution: Manual, "Auto (worst source)", "Auto (best source)" | M2 | Survey R1 |
| 14 | M:N Routing Graph Model | Directed Acyclic Graph supporting multi-source mixing, splitting, and repeating | M3 | Survey R2 |
| 15 | Lock-Free RCU Plan Swapping | Dynamic topology mutations during live playback via atomic pointer exchange | M3 | Survey R2 |
| 16 | Lock-Free SPSC Ring Buffers | Single-producer single-consumer circular buffers with cache-line padding | M3 | Survey R2 |
| 17 | JSON Configuration Persistence | Full serialization and deserialization of graph topology and settings to/from JSON | M3 | Survey R2 |
| 18 | Interactive Node Graph Canvas | Draggable nodes, port indicators, pan/zoom, grid snapping, and selection marquee | M4 | Survey R3 |
| 19 | Visual Cable Rendering | Cubic Bézier and straight wire routing with inline mini-faders and hover effects | M4 | Survey R3 |
| 20 | Real-Time Decoupled Meters | RMS & Peak decibel meters (-60dB to +6dB) with latched clip hold at 60 FPS | M4 | Survey R3 |
| 21 | Tabular Route Editor | Ergonomic DataGrid view for batch inspection, multi-row editing, mute/gain scaling | M4 | Survey R3 |
| 22 | Structured String DSL Editor | Domain Specific Language with formal EBNF grammar, linter, and autocomplete | M4 | Survey R3 |
| 23 | Two-Way Synchronization Engine | Real-time bi-directional sync with origin tagging and re-entrancy suppression tokens | M4 | Survey R3 |
| 24 | Comprehensive E2E Test Suite | 4-Tier test suite (Tiers 1-4) with 100% test pass rate | M5 | Survey R4 |
| 25 | Project Documentation | Complete documentation in `docs/` (architecture, audio pipeline, user guide, benchmarks)| M5 | Survey R4 |
| 26 | Structured Git History | Clean incremental git commits for each completed milestone | M5 | Survey R4 |

---

## Milestones

| # | Name | Scope | Dependencies | Status |
|---|------|-------|-------------|--------|
| **M1** | Audio Hardware Abstraction & WASAPI Engine | Solution setup (`NodeAudioRepeater.sln`, `Core`, `Engine`), WASAPI Exclusive & Shared streaming, buffer configuration (64–512 frames), event-driven audio loop with MMCSS priority, device discovery and hotplug recovery | None | DONE (`daab62b`, 169/169 tests pass) |
| **M2** | Real-Time Audio DSP & Format Pipeline | Canonical Float32 DSP, polyphase Kaiser sinc resampler (44.1k–192k), closed-loop PI watermark regulation, bit-depth converters (16/24/32) with TPDF dither, channel matrix (ITU-R BS.775), anti-click volume faders (0.0–2.0), quality modes (Auto worst, Auto best, Manual) | M1 | DONE (`e53c67a`, 272/272 tests pass) |
| **M3** | Dynamic M:N Routing Graph & JSON Serialization | SSoT `AudioRoutingGraphModel`, multi-in/multi-out DAG, lock-free RCU plan compiler & atomic pointer swap, cache-line padded SPSC ring buffers, zero-allocation audio invariants, JSON serialization engine | M2 | PLANNED |
| **M4** | Modern Minimalist Dual-View UI | `NodeAudioRepeater.App` (WPF .NET 10), interactive Node Graph Canvas (draggable nodes, bezier cables, faders, meters), Tabular DataGrid view, String DSL editor with EBNF parser & live linter, Two-Way GraphSyncCoordinator with suppression tokens | M3 | PLANNED |
| **M5** | Integration, E2E Test Suite Pass & Documentation | Pass 100% of the 4-tier E2E test suite (Tiers 1-4), generate complete documentation in `docs/`, verify incremental git commit history across all milestones | M4, E2E Test Suite | PLANNED |

---

## Interface Contracts

### `NodeAudioRepeater.Engine` ↔ `NodeAudioRepeater.Core`
- **Audio Device Endpoints:**
  ```csharp
  public record AudioDeviceInfo(string Id, string Name, bool IsCapture, AudioFormat DefaultFormat, bool SupportsExclusive);
  public interface IAudioDeviceEnumerator {
      IReadOnlyList<AudioDeviceInfo> GetActiveDevices(bool capture);
      event EventHandler<DeviceStateChangedEventArgs> DeviceStateChanged;
  }
  ```
- **Streaming Client:**
  ```csharp
  public interface IAudioStreamClient : IDisposable {
      AudioDeviceInfo Device { get; }
      AudioStreamConfig Config { get; }
      bool IsRunning { get; }
      void Start(AudioCallback callback);
      void Stop();
  }
  public delegate void AudioCallback(Span<float> buffer, int frameCount, int channelCount);
  ```

### `NodeAudioRepeater.Core` ↔ `NodeAudioRepeater.App`
- **Graph Model & Mutations:**
  ```csharp
  public interface IAudioRoutingGraph {
      IReadOnlyList<AudioNode> Nodes { get; }
      IReadOnlyList<RouteLink> Links { get; }
      void AddNode(AudioNode node);
      void RemoveNode(string nodeId);
      void Connect(string sourceNodeId, string targetNodeId, RouteParameters parameters);
      void Disconnect(string linkId);
      void SetVolume(string entityId, float volume);
      void SetMute(string entityId, bool muted);
      GraphExecutionPlan CompileExecutionPlan();
  }
  ```
- **Two-Way Synchronization:**
  ```csharp
  public enum OriginSource { Canvas, DslEditor, TableEditor, FileIo, Engine }
  public interface IGraphSyncCoordinator {
      IDisposable SuppressOrigin(OriginSource source);
      void CommitDslText(string dslText);
      string GenerateDslText();
      void CommitJson(string json);
      string GenerateJson();
  }
  ```

---

## Code Layout
```
audio_routing_desktop_app/
├── NodeAudioRepeater.sln
├── src/
│   ├── NodeAudioRepeater.Core/
│   │   ├── Models/               (AudioNode, RouteLink, AudioFormat, QualityMode, EngineConfig)
│   │   ├── Dsp/                  (SincResampler, WatermarkController, BitDepthConverter, ChannelMatrix, VolumeSmoother, Dither)
│   │   ├── Graph/                (AudioRoutingGraphModel, GraphExecutionPlan, GraphSyncCoordinator)
│   │   ├── Buffers/              (LockFreeSpscRingBuffer, AudioSpanPool)
│   │   ├── Dsl/                  (DslParser, DslAst, DslLinter, DslFormatter)
│   │   └── Serialization/        (ConfigurationSerializer, ConfigurationModel)
│   ├── NodeAudioRepeater.Engine/
│   │   ├── Wasapi/               (WasapiAudioClient, WasapiStreamClient, DeviceEnumerator, EventSync)
│   │   ├── AudioThread/          (AudioWorkerThread, MmcssPriority)
│   │   └── Interop/              (NativeMethods, AudioClientExtensions)
│   └── NodeAudioRepeater.App/
│       ├── App.xaml, App.xaml.cs
│       ├── MainWindow.xaml, MainWindow.xaml.cs
│       ├── ViewModels/           (MainViewModel, NodeCanvasViewModel, TableViewModel, DslEditorViewModel)
│       ├── Controls/             (NodeCanvasControl, DraggableNodeControl, BezierCableControl, AudioMeterControl, VolumeFaderControl)
│       ├── Converters/           (DecibelConverter, QualityModeConverter, WireStyleConverter)
│       └── Themes/               (DarkProTheme.xaml, Styles.xaml)
├── tests/
│   └── NodeAudioRepeater.Tests/
│       ├── Tier1_Feature/        (WasapiTests, ResamplerTests, VolumeTests, MatrixTests, DslTests)
│       ├── Tier2_Boundary/       (BufferBoundaryTests, ExtremeSampleRateTests, ExtremeGainTests)
│       ├── Tier3_Pairwise/       (DslToCanvasTests, VolumeUnderLoadTests, QualityModeResolutionTests)
│       └── Tier4_Scenarios/      (StreamingGamingScenarioTests, MultiZoneRepeaterTests, FailoverTests)
└── docs/
    ├── architecture.md
    ├── audio-pipeline.md
    ├── user-guide.md
    └── benchmarks.md
```
