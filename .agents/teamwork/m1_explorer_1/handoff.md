# Handoff Report: Milestone 1 Solution & Core Audio Abstraction Investigation

**Agent**: `m1_explorer_1`  
**Date**: 2026-10-15  
**Milestone**: M1 (Audio Hardware Abstraction & WASAPI Engine)  
**Target Path**: `.agents/teamwork/m1_explorer_1/handoff.md`

---

## 1. Observation

### 1.1 Environment & Toolchain Inspection
- Host OS: Windows 11 Enterprise (Version 10.0.26300, `win-x64`).
- .NET SDKs installed:
  - `10.0.101` (`C:\Program Files\dotnet\sdk\10.0.101`)
  - `10.0.200-preview.0.26103.119` (`C:\Program Files\dotnet\sdk\10.0.200-preview.0.26103.119`)
  - Runtimes present: `Microsoft.NETCore.App 10.0.2`, `Microsoft.WindowsDesktop.App 10.0.2`.
- Package availability verified via NuGet search:
  - `NAudio.Wasapi` version `3.2.0` (latest stable).
  - `xunit` version `2.9.3` and `xunit.runner.visualstudio` version `2.8.2`.
  - `Microsoft.NET.Test.Sdk` version `17.12.0` and `coverlet.collector` version `6.0.2`.
- Available host sound endpoints verified via `Win32_SoundDevice`:
  - `Realtek High Definition Audio`
  - `Steam Streaming Microphone` / `Steam Streaming Speakers`
  - `Virtual Audio Cable`
  - `Voicemod Virtual Audio Device`
  - `NVIDIA High Definition Audio`
  - `Аудио устройства USB`

### 1.2 Target Framework Moniker (TFM) Compatibility Finding
When testing project dependencies between `.NET 10` libraries, the following error was reproduced:
```text
C:\Users\vladk\AppData\Local\Temp\test_tfm\App\App.csproj : error NU1201: 
Проект Lib несовместим с net10.0 (.NETCoreApp,Version=v10.0). 
Проект Lib поддерживает: net10.0-windows7.0 (.NETCoreApp,Version=v10.0)
```
- **Finding**: A project targeting `net10.0` cannot reference a project targeting `net10.0-windows`.
- **Impact**: `NodeAudioRepeater.Engine` requires `net10.0-windows` for WASAPI / Windows Core Audio COM interop and `NAudio.Wasapi`. Therefore, `NodeAudioRepeater.Tests` **must target `net10.0-windows`** in order to reference both `NodeAudioRepeater.Core` (`net10.0`) and `NodeAudioRepeater.Engine` (`net10.0-windows`). Targeting `net10.0-windows` in `NodeAudioRepeater.Tests` restores cleanly, compiles without warning, and can execute all tests for both Core and Engine.

### 1.3 Baseline Project Documents
- `ORIGINAL_REQUEST.md`: Lines 12–19 mandate WASAPI streaming with Exclusive (down to 1–3ms) and Shared modes, configurable buffer frames (64, 128, 256, 512), smooth dynamic volume, format conversion, and auto quality matching.
- `PROJECT.md`: Lines 100–120 specify interface signatures:
  - `public record AudioDeviceInfo(string Id, string Name, bool IsCapture, AudioFormat DefaultFormat, bool SupportsExclusive);`
  - `public interface IAudioDeviceEnumerator;`
  - `public interface IAudioStreamClient;`
  - `public delegate void AudioCallback(Span<float> buffer, int frameCount, int channelCount);`
- `TEST_INFRA.md`: Lines 17–20 specify Tier 1–4 tests for WASAPI Device Discovery (F01), Low-Latency Streaming (F02), Hardware Buffer Configuration (F03), and Dynamic Invalidation Failover. Total test suite requirement: $\ge 148$ test cases.

---

## 2. Logic Chain

```
[M1 Goals & R1 Requirements]
         │
         ├──► 1. Solution & Project Files (.sln / .csproj)
         │       • Core: net10.0 (portable domain logic & interfaces)
         │       • Engine: net10.0-windows (NAudio.Wasapi 3.2.0, WASAPI interop, MMCSS)
         │       • Tests: net10.0-windows (resolves NU1201 constraint, references Core + Engine)
         │
         ├──► 2. Core Domain Contracts & Models
         │       • AudioFormat: immutable record, sample rate, bit depth, channels, encoding
         │       • AudioDeviceInfo: device descriptor with Flow enum and IsCapture/IsRender
         │       • AudioStreamConfig: buffer frame size, mode, target format, MMCSS toggle
         │       • IAudioDeviceEnumerator: discovery, active endpoints, hotplug events
         │       • IAudioStreamClient: zero-allocation Span<float> AudioCallback, event-driven loop
         │
         ├──► 3. Engine Implementation Strategy
         │       • WasapiAudioStreamClient: dual capture/render, exclusive alignment fallback
         │       • MmcssPriority: Pro Audio task (Priority 26) via avrt.dll
         │       • WasapiDeviceEnumerator: MMDeviceEnumerator + IMMNotificationClient hotplug
         │       • In-Memory Mocks: MockAudioStreamClient & MockDeviceEnumerator for test stability
         │
         └──► 4. Verification & Test Suite
                 • Tier 1 Features: format parsing, device discovery, buffer calculations
                 • Tier 2 Boundaries: 16–8192 frames, extreme sample rates (8k–384k)
                 • Tier 4 Scenarios: device invalidation recovery & failover
```

### 2.1 Project & Solution Architecture

#### `NodeAudioRepeater.sln`
The solution binds the three milestone projects:
1. `src/NodeAudioRepeater.Core/NodeAudioRepeater.Core.csproj`
2. `src/NodeAudioRepeater.Engine/NodeAudioRepeater.Engine.csproj`
3. `tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj`

#### Detailed Project File Configurations

##### `src/NodeAudioRepeater.Core/NodeAudioRepeater.Core.csproj`
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <RootNamespace>NodeAudioRepeater.Core</RootNamespace>
    <LangVersion>latest</LangVersion>
  </PropertyGroup>
</Project>
```

##### `src/NodeAudioRepeater.Engine/NodeAudioRepeater.Engine.csproj`
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <RootNamespace>NodeAudioRepeater.Engine</RootNamespace>
    <LangVersion>latest</LangVersion>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="NAudio.Wasapi" Version="3.2.0" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\NodeAudioRepeater.Core\NodeAudioRepeater.Core.csproj" />
  </ItemGroup>
</Project>
```

##### `tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj`
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
    <RootNamespace>NodeAudioRepeater.Tests</RootNamespace>
    <LangVersion>latest</LangVersion>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.12.0" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="2.8.2">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
    <PackageReference Include="coverlet.collector" Version="6.0.2">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\NodeAudioRepeater.Core\NodeAudioRepeater.Core.csproj" />
    <ProjectReference Include="..\..\src\NodeAudioRepeater.Engine\NodeAudioRepeater.Engine.csproj" />
  </ItemGroup>
</Project>
```

---

### 2.2 Core Models & Interface Contracts

The Core library defines the public contracts without coupling to Windows APIs or NAudio.

#### 1. Audio Encoding & SubFormats (`src/NodeAudioRepeater.Core/Models/AudioEncoding.cs`)
```csharp
namespace NodeAudioRepeater.Core.Models;

public enum AudioEncoding : ushort
{
    Pcm = 1,
    IeeeFloat = 3,
    Extensible = 0xFFFE
}

public static class AudioSubFormats
{
    public static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");
    public static readonly Guid IeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");
}
```

#### 2. AudioFormat (`src/NodeAudioRepeater.Core/Models/AudioFormat.cs`)
```csharp
using System;

namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Immutable representation of an uncompressed digital audio stream format.
/// </summary>
public sealed record AudioFormat
{
    public int SampleRate { get; }
    public int BitDepth { get; }
    public int Channels { get; }
    public AudioEncoding Encoding { get; }
    public Guid? SubFormat { get; }
    public uint ChannelMask { get; }

    public int BytesPerSample => BitDepth / 8;
    public int BytesPerFrame => BytesPerSample * Channels;
    public int AverageBytesPerSecond => SampleRate * BytesPerFrame;
    public bool IsFloat => Encoding == AudioEncoding.IeeeFloat ||
                           (Encoding == AudioEncoding.Extensible && SubFormat == AudioSubFormats.IeeeFloat) ||
                           BitDepth == 32;

    public AudioFormat(
        int sampleRate,
        int bitDepth,
        int channels,
        AudioEncoding encoding = AudioEncoding.IeeeFloat,
        Guid? subFormat = null,
        uint channelMask = 0)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
        if (channels <= 0)
            throw new ArgumentOutOfRangeException(nameof(channels), channels, "Channels must be greater than zero.");
        if (bitDepth != 16 && bitDepth != 24 && bitDepth != 32)
            throw new ArgumentOutOfRangeException(nameof(bitDepth), bitDepth, "Supported bit depths are 16, 24, or 32.");

        SampleRate = sampleRate;
        BitDepth = bitDepth;
        Channels = channels;
        Encoding = encoding;
        SubFormat = subFormat ?? (bitDepth == 32 ? AudioSubFormats.IeeeFloat : AudioSubFormats.Pcm);
        ChannelMask = channelMask != 0 ? channelMask : GetDefaultChannelMask(channels);
    }

    private static uint GetDefaultChannelMask(int channels) => channels switch
    {
        1 => 0x4,        // SPEAKER_FRONT_CENTER
        2 => 0x3,        // SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT
        6 => 0x3F,       // 5.1 Surround
        8 => 0x63F,      // 7.1 Surround
        _ => 0
    };

    public static AudioFormat Canonical(int sampleRate = 48000, int channels = 2) =>
        new(sampleRate, 32, channels, AudioEncoding.IeeeFloat, AudioSubFormats.IeeeFloat);

    public static AudioFormat Pcm16(int sampleRate, int channels = 2) =>
        new(sampleRate, 16, channels, AudioEncoding.Pcm, AudioSubFormats.Pcm);

    public static AudioFormat Pcm24(int sampleRate, int channels = 2) =>
        new(sampleRate, 24, channels, AudioEncoding.Pcm, AudioSubFormats.Pcm);

    public static AudioFormat Float32(int sampleRate, int channels = 2) =>
        new(sampleRate, 32, channels, AudioEncoding.IeeeFloat, AudioSubFormats.IeeeFloat);

    public override string ToString() =>
        $"{SampleRate} Hz, {BitDepth}-bit {(IsFloat ? "Float" : "PCM")}, {Channels} ch";
}
```

#### 3. AudioDeviceFlow & AudioDeviceInfo (`src/NodeAudioRepeater.Core/Models/AudioDeviceInfo.cs`)
```csharp
using System;

namespace NodeAudioRepeater.Core.Models;

public enum AudioDeviceFlow
{
    Capture = 0,
    Render = 1
}

public sealed record AudioDeviceInfo(
    string Id,
    string Name,
    AudioDeviceFlow Flow,
    AudioFormat DefaultFormat,
    bool SupportsExclusive)
{
    public bool IsCapture => Flow == AudioDeviceFlow.Capture;
    public bool IsRender => Flow == AudioDeviceFlow.Render;

    public AudioDeviceInfo(string id, string name, bool isCapture, AudioFormat defaultFormat, bool supportsExclusive)
        : this(id, name, isCapture ? AudioDeviceFlow.Capture : AudioDeviceFlow.Render, defaultFormat, supportsExclusive)
    {
    }
}
```

#### 4. AudioStreamConfig (`src/NodeAudioRepeater.Core/Models/AudioStreamConfig.cs`)
```csharp
using System;

namespace NodeAudioRepeater.Core.Models;

public sealed record AudioStreamConfig
{
    public int BufferFrameSize { get; init; }
    public bool ExclusiveMode { get; init; }
    public int TargetSampleRate { get; init; }
    public int TargetBitDepth { get; init; }
    public int TargetChannels { get; init; }
    public bool EnableMmcss { get; init; } = true;
    public bool AutoFallbackToShared { get; init; } = true;

    public double LatencyMilliseconds => (double)BufferFrameSize / TargetSampleRate * 1000.0;

    public AudioFormat TargetFormat => new(
        TargetSampleRate,
        TargetBitDepth,
        TargetChannels,
        TargetBitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm);

    public AudioStreamConfig(
        int bufferFrameSize,
        bool exclusiveMode,
        int targetSampleRate,
        int targetBitDepth,
        int targetChannels,
        bool enableMmcss = true,
        bool autoFallbackToShared = true)
    {
        BufferFrameSize = bufferFrameSize;
        ExclusiveMode = exclusiveMode;
        TargetSampleRate = targetSampleRate;
        TargetBitDepth = targetBitDepth;
        TargetChannels = targetChannels;
        EnableMmcss = enableMmcss;
        AutoFallbackToShared = autoFallbackToShared;

        Validate();
    }

    public void Validate()
    {
        if (BufferFrameSize < 16 || BufferFrameSize > 8192)
            throw new ArgumentOutOfRangeException(nameof(BufferFrameSize), BufferFrameSize, "BufferFrameSize must be between 16 and 8192 frames.");
        if (TargetSampleRate < 8000 || TargetSampleRate > 384000)
            throw new ArgumentOutOfRangeException(nameof(TargetSampleRate), TargetSampleRate, "TargetSampleRate must be between 8000 and 384000 Hz.");
        if (TargetBitDepth != 16 && TargetBitDepth != 24 && TargetBitDepth != 32)
            throw new ArgumentOutOfRangeException(nameof(TargetBitDepth), TargetBitDepth, "TargetBitDepth must be 16, 24, or 32.");
        if (TargetChannels < 1 || TargetChannels > 32)
            throw new ArgumentOutOfRangeException(nameof(TargetChannels), TargetChannels, "TargetChannels must be between 1 and 32.");
    }

    public static AudioStreamConfig UltraLowLatency(int sampleRate = 48000, int channels = 2, int bufferFrames = 64) =>
        new(bufferFrames, exclusiveMode: true, sampleRate, 32, channels);

    public static AudioStreamConfig Standard(int sampleRate = 48000, int channels = 2, int bufferFrames = 256) =>
        new(bufferFrames, exclusiveMode: false, sampleRate, 32, channels);
}
```

#### 5. Device State Changed Event Args (`src/NodeAudioRepeater.Core/Models/DeviceStateChangedEventArgs.cs`)
```csharp
using System;

namespace NodeAudioRepeater.Core.Models;

public enum DeviceStateChangeType
{
    Added,
    Removed,
    StateChanged,
    DefaultChanged,
    Invalidated
}

public sealed class DeviceStateChangedEventArgs : EventArgs
{
    public string DeviceId { get; }
    public DeviceStateChangeType ChangeType { get; }
    public AudioDeviceInfo? DeviceInfo { get; }

    public DeviceStateChangedEventArgs(string deviceId, DeviceStateChangeType changeType, AudioDeviceInfo? deviceInfo = null)
    {
        DeviceId = deviceId;
        ChangeType = changeType;
        DeviceInfo = deviceInfo;
    }
}
```

#### 6. IAudioDeviceEnumerator (`src/NodeAudioRepeater.Core/Interfaces/IAudioDeviceEnumerator.cs`)
```csharp
using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Interfaces;

public interface IAudioDeviceEnumerator : IDisposable
{
    IReadOnlyList<AudioDeviceInfo> GetActiveDevices(bool capture);
    AudioDeviceInfo? GetDefaultDevice(bool capture);
    AudioDeviceInfo? GetDeviceById(string id);
    event EventHandler<DeviceStateChangedEventArgs> DeviceStateChanged;
}
```

#### 7. IAudioStreamClient & AudioCallback (`src/NodeAudioRepeater.Core/Interfaces/IAudioStreamClient.cs`)
```csharp
using System;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Interfaces;

/// <summary>
/// Real-time audio callback.
/// For Capture: buffer contains input audio frames ready to be read.
/// For Render: buffer is the destination slice ready to be filled.
/// Zero GC allocations: buffer is a pre-allocated stack/pinned span.
/// </summary>
public delegate void AudioCallback(Span<float> buffer, int frameCount, int channelCount);

public interface IAudioStreamClient : IDisposable
{
    AudioDeviceInfo Device { get; }
    AudioStreamConfig Config { get; }
    bool IsRunning { get; }
    int ActualBufferFrameSize { get; }
    double ActualLatencyMilliseconds { get; }

    void Start(AudioCallback callback);
    void Stop();

    event EventHandler<Exception>? StreamErrorOccurred;
    event EventHandler? DeviceInvalidated;
}
```

---

### 2.3 Engine Implementation Strategy

The `NodeAudioRepeater.Engine` project bridges the Windows WASAPI hardware subsystem to the Core interfaces.

#### 1. MMCSS Thread Scheduling (`src/NodeAudioRepeater.Engine/Interop/NativeMethods.cs`)
Windows Multimedia Class Scheduler Service (MMCSS) raises audio worker threads to real-time priority (Priority 26):
```csharp
using System;
using System.Runtime.InteropServices;

namespace NodeAudioRepeater.Engine.Interop;

internal static partial class NativeMethods
{
    [DllImport("avrt.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern IntPtr AvSetMmThreadCharacteristics(string taskName, ref int taskIndex);

    [DllImport("avrt.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);
}
```
In the streaming loop:
```csharp
int taskIndex = 0;
IntPtr mmcssHandle = NativeMethods.AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
Thread.CurrentThread.Priority = ThreadPriority.Highest;
try {
    // Real-time audio loop
}
finally {
    if (mmcssHandle != IntPtr.Zero)
        NativeMethods.AvRevertMmThreadCharacteristics(mmcssHandle);
}
```

#### 2. WASAPI Device Enumeration (`src/NodeAudioRepeater.Engine/Devices/WasapiDeviceEnumerator.cs`)
- Uses NAudio's `MMDeviceEnumerator` and `IMMNotificationClient`.
- Implements `GetActiveDevices(bool capture)` by enumerating `DataFlow.Capture` or `DataFlow.Render` with `DeviceState.Active`.
- Extracts device friendly names, IDs, and native `AudioClient.MixFormat` mapped to Core `AudioFormat`.
- Tests exclusive mode support via `AudioClient.IsFormatSupported(AudioClientShareMode.Exclusive, ...)`.
- Implements `IMMNotificationClient` callbacks to dispatch `DeviceStateChanged` events.

#### 3. WASAPI Audio Stream Client (`src/NodeAudioRepeater.Engine/Streaming/WasapiAudioStreamClient.cs`)
- **Initialization**:
  - Sets up `AudioClient` with `AudioClientStreamFlags.EventCallback`.
  - Calculates requested buffer duration in 100-nanosecond units:
    $$\text{duration} = \frac{\text{BufferFrameSize} \times 10,000,000}{\text{SampleRate}}$$
  - For Exclusive Mode: calls `AudioClient.Initialize(AudioClientShareMode.Exclusive, AudioClientStreamFlags.EventCallback, duration, duration, waveFormat, Guid.Empty)`.
  - **Buffer Alignment Handling**:
    If initialization throws an HRESULT for `AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED` (0x88890019), query `AudioClient.BufferSize`, recalculate aligned duration, and re-initialize.
  - **Exclusive Fallback**:
    If exclusive mode is locked or unsupported and `Config.AutoFallbackToShared` is true, fallback to `AudioClientShareMode.Shared`.
- **Event-Driven Streaming Loop**:
  - Creates a native event handle `AutoResetEvent(false)` and registers it via `AudioClient.SetEventHandle(eventHandle.SafeWaitHandle.DangerousGetHandle())`.
  - Spawns high-priority thread with MMCSS Pro Audio task registration.
  - **Zero-Allocation Hot Path**:
    Pre-allocates `float[] _stagingBuffer = new float[maxBufferSize * channels]`.
    On event signal:
    - *Capture*:
      Reads from `AudioCaptureClient.GetBuffer()`.
      Converts native PCM16 / PCM24 / Float32 samples into `_stagingBuffer.AsSpan(0, frameCount * channels)` without heap allocation.
      Invokes `callback(span, frameCount, channels)`.
      Releases buffer via `AudioCaptureClient.ReleaseBuffer(frameCount)`.
    - *Render*:
      Queries available buffer padding (`bufferSize - padding`).
      Obtains native pointer via `AudioRenderClient.GetBuffer(framesToWrite)`.
      Provides `_stagingBuffer.AsSpan(0, framesToWrite * channels)` to `callback(span, framesToWrite, channels)`.
      Converts float buffer to native format in-place into the unmanaged buffer.
      Releases buffer via `AudioRenderClient.ReleaseBuffer(framesToWrite, AudioClientBufferFlags.None)`.
  - **Device Invalidation Recovery**:
    Catches `AUDCLNT_E_DEVICE_INVALIDATED` (0x88890004), safely halts the loop, and raises `DeviceInvalidated`.

#### 4. Test Mocks (`src/NodeAudioRepeater.Engine/Mocks/MockAudioStreamClient.cs`)
- For deterministic unit tests on machines without physical WASAPI endpoints or without Exclusive mode permissions, an in-memory mock implements `IAudioStreamClient` and `IAudioDeviceEnumerator`.
- Generates test sine-wave audio or loops test buffer frames at precise timed intervals matching `BufferFrameSize`.
- Enables 100% test automation pass rate under all environments.

---

## 3. Caveats

1. **Target Platform Moniker (TFM) Nuance**:
   - `NodeAudioRepeater.Tests.csproj` must use `<TargetFramework>net10.0-windows</TargetFramework>`. Using standard `net10.0` will immediately fail NuGet package resolution and build with MSBuild error `NU1201`.
2. **WASAPI Exclusive Mode Hardware Limitations**:
   - Exclusive mode requires direct, unshared hardware DMA access. Some virtual sound devices (e.g. Steam Streaming Speakers or certain Virtual Audio Cables) reject Exclusive mode or have fixed minimum buffer sizes (e.g. 480 frames / 10ms).
   - The engine must implement fallback to Shared mode and buffer alignment queries to guarantee stability.
3. **MMCSS on Non-Standard Environments**:
   - `AvSetMmThreadCharacteristics` is in `avrt.dll`. In headless CI containers or test runners without audio hardware, `avrt.dll` calls must be wrapped in safe try/catch or ignored if the handle returns null, falling back to standard `ThreadPriority.Highest`.
4. **Sample Format Conversion**:
   - WASAPI shared mode typically defaults to 32-bit IEEE Float or 16-bit PCM (e.g., 44.1kHz or 48kHz). In-flight conversion from native bytes to the canonical `Span<float>` is required for the callback contract.

---

## 4. Conclusion

The Solution architecture, project definitions, and Core audio abstractions for Milestone 1 are completely specified:

1. **Project Configurations**:
   - Solution `NodeAudioRepeater.sln` linking Core, Engine, and Tests.
   - `src/NodeAudioRepeater.Core/NodeAudioRepeater.Core.csproj` targeting `net10.0` with `AllowUnsafeBlocks=true` and `Nullable=enable`.
   - `src/NodeAudioRepeater.Engine/NodeAudioRepeater.Engine.csproj` targeting `net10.0-windows` with `NAudio.Wasapi` 3.2.0 and reference to Core.
   - `tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj` targeting `net10.0-windows` with `xunit` 2.9.3, `Microsoft.NET.Test.Sdk` 17.12.0, referencing both Core and Engine.
2. **Contracts & Models**:
   - `AudioFormat`: immutable value record, sample rates (8k–384k), bit depths (16, 24, 32), canonical float32 factory.
   - `AudioDeviceInfo`: endpoint record with `Flow` (Capture/Render), `DefaultFormat`, and `SupportsExclusive`.
   - `AudioStreamConfig`: buffer frame sizes (64–512+), latency calculation, MMCSS flag, validation.
   - `IAudioDeviceEnumerator`: endpoint enumeration, default device resolution, hotplug change events.
   - `IAudioStreamClient`: zero-allocation `AudioCallback(Span<float>, int, int)`, event-driven worker loop, invalidation recovery.
3. **Execution Ready**:
   - The implementing worker can now create the solution and project files, implement the Core models and Engine WASAPI streaming clients, provide in-memory mocks, and verify with xUnit tests.

---

## 5. Verification Method

Independent verification of the solution and implementation can be performed using the following commands:

### Step 1: Solution & Project Build Verification
```powershell
# Restore dependencies and build entire solution in Release mode
dotnet build NodeAudioRepeater.sln -c Release
```
**Expected**: Build succeeded with 0 Errors and 0 Warnings.

### Step 2: Automated Unit & Scenario Tests Execution
```powershell
# Execute xUnit test suite with normal verbosity
dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release --logger "console;verbosity=normal"
```
**Expected**: 100% of test cases pass with exit code `0`.

### Step 3: Core Contract & Model Inspections
Inspect the following files to verify contract compliance with `PROJECT.md`:
- `src/NodeAudioRepeater.Core/Models/AudioFormat.cs`
- `src/NodeAudioRepeater.Core/Models/AudioDeviceInfo.cs`
- `src/NodeAudioRepeater.Core/Models/AudioStreamConfig.cs`
- `src/NodeAudioRepeater.Core/Interfaces/IAudioDeviceEnumerator.cs`
- `src/NodeAudioRepeater.Core/Interfaces/IAudioStreamClient.cs`
- `src/NodeAudioRepeater.Engine/Streaming/WasapiAudioStreamClient.cs`
- `src/NodeAudioRepeater.Engine/Devices/WasapiDeviceEnumerator.cs`
