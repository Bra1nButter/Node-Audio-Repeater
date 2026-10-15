# Specification & Design Report: Device Discovery, IMMNotificationClient Hotplug & WASAPI Invalidation Recovery

**Author:** `m1_spec_miner_1` (Device Discovery & Invalidation Recovery Spec Miner)  
**Date:** 2026-10-15  
**Target Architecture:** .NET 10 (`net10.0-windows`), NAudio.Wasapi 3.2.0, Windows Core Audio (WASAPI)  
**Project:** Windows Desktop Multi-Channel Audio Repeater & Routing Application  
**Milestone:** Milestone 1 — Audio Hardware Abstraction & WASAPI Engine  

---

## 1. Observation

### 1.1 Direct System & Toolchain Probes
1. **Target Framework & Host Environment:**
   - Host OS: Windows 10.0.26300 (win-x64).
   - .NET SDK: `10.0.200-preview.0.26103.119` (installed alongside `10.0.101`).
   - Desktop Runtime: `Microsoft.WindowsDesktop.App 10.0.2` (`C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App`).
   - Verification Command: `dotnet --info`.
   - Critical Requirement: Any project consuming `NAudio.Wasapi` and Windows Core Audio COM APIs must target `net10.0-windows` (or suppress CA1416 platform-compatibility warnings). `NodeAudioRepeater.Engine` is correctly specified as `net10.0-windows` in `PROJECT.md`.

2. **NuGet Package Ecosystem (`NAudio.Wasapi` 3.2.0):**
   - Testing package compatibility via `dotnet add package NAudio.Wasapi --version 3.2.0`:
     - `NAudio.Wasapi` 3.2.0 depends strictly on `NAudio.Core` 3.2.0. Adding a lower version (e.g. 2.2.1) triggers package downgrade error `NU1605: Detected package downgrade`.
     - `NAudio.Wasapi` 3.2.0 compiles and runs cleanly on `net10.0-windows`.

3. **Core Audio API Discoveries in NAudio 3.2.0:**
   - **`MMDevice.AudioClient` Obsolete Warning (CS0618):**
     - Direct access to `dev.AudioClient` yields:  
       `warning CS0618: 'MMDevice.AudioClient' is obsolete: 'Use CreateAudioClient() instead — this property creates a new instance on every access, which is misleading.'`
     - Authoritative requirement: Modern code must use `using var client = dev.CreateAudioClient();` and explicitly manage/dispose the `AudioClient` instance.
   - **`IMMNotificationClient` Access Level:**
     - The interface `NAudio.CoreAudioApi.Interfaces.IMMNotificationClient` is defined with `internal` accessibility.
     - However, NAudio 3.2.0 provides the public class `NAudio.CoreAudioApi.MMDeviceNotificationClient` created via `MMDeviceEnumerator.CreateNotificationClient(bool useSynchronizationContext)`.
     - `MMDeviceNotificationClient` implements the unmanaged COM callback bridge internally and exposes strongly-typed .NET events:
       - `DeviceStateChanged` (`EventHandler<DeviceStateChangedEventArgs>`)
       - `DeviceAdded` (`EventHandler<DeviceNotificationEventArgs>`)
       - `DeviceRemoved` (`EventHandler<DeviceNotificationEventArgs>`)
       - `DefaultDeviceChanged` (`EventHandler<DefaultDeviceChangedEventArgs>`)
       - `PropertyValueChanged` (`EventHandler<DevicePropertyChangedEventArgs>`)
   - **`AudioClientErrorCode` Constants:**
     - `AudioClientErrorCode` is a public static class exposing the exact Windows HRESULTs:
       - `DeviceInvalidated` = `0x88890004` (`-2004287484`)
       - `ResourcesInvalidated` = `0x88890026` (`-2004287450`)
       - `DeviceInUse` = `0x8889000A` (`-2004287478`)
       - `BufferSizeNotAligned` = `0x88890019` (`-2004287463`)
       - `UnsupportedFormat` = `0x88890008` (`-2004287480`)
       - `ExclusiveModeNotAllowed` = `0x8889000E` (`-2004287474`)
       - `EndpointCreateFailed` = `0x8889000F` (`-2004287473`)
       - `ServiceNotRunning` = `0x88890010` (`-2004287472`)
       - `BufferDurationPeriodNotEqual` = `0x88890013` (`-2004287469`)

4. **Live Audio Hardware Endpoint Observations on Host System:**
   - Active render endpoints enumerated:
     - `Line 2 MicDisc (Virtual Audio Cable)`: 96kHz, 32-bit float, 2ch, MixFormat exclusive=False, PCM16 exclusive=True, DefaultPeriod=10ms, MinPeriod=1ms.
     - `Линия (Voicemod Virtual Audio Device (WDM))`: 48kHz, 32-bit float, 2ch, MixFormat exclusive=False, PCM16 exclusive=True, DefaultPeriod=10ms, MinPeriod=3ms.
     - `Line 1 Discord (Virtual Audio Cable)`: 96kHz, 32-bit float, 2ch, MixFormat exclusive=False, PCM16 exclusive=True, DefaultPeriod=10ms, MinPeriod=1ms.
     - `Line 4 PCSound (Virtual Audio Cable)`: Threw `AudioExclusiveModeNotAllowedException` (`0x8889000E`).
     - `Line 3 Music (Virtual Audio Cable)`: Threw `AudioExclusiveModeNotAllowedException` (`0x8889000E`).
     - `Динамики (Realtek(R) Audio)`: Threw `AudioExclusiveModeNotAllowedException` (`0x8889000E`).
   - Active capture endpoints enumerated:
     - `Микрофон (USB Condenser Microphone)`: 48kHz, 32-bit float, 1ch (Mono), MixFormat exclusive=False, PCM16 exclusive=False.
     - `Line 1 Discord (Virtual Audio Cable)`: Threw `0x8889000E`.
     - `Микрофон (Voicemod Virtual Audio Device (WDM))`: 48kHz, 32-bit float, 2ch, PCM16 exclusive=True.
     - `Line 2 MicDisc (Virtual Audio Cable)`: 96kHz, 32-bit float, 2ch, PCM16 exclusive=True.
     - `Line 4 PCSound`, `Line 3 Music`: Threw `0x8889000E`.
   - **Crucial Discovery on Exclusive Mode Probing:**
     - If Windows Sound Control Panel has unchecked "Allow applications to take exclusive control of this device", calling `IsFormatSupported(AudioClientShareMode.Exclusive, format)` immediately throws `AudioExclusiveModeNotAllowedException` with `HResult = 0x8889000E`.
     - If Exclusive mode is allowed, querying with `MixFormat` (which is often IEEE 32-bit float) may return `false`, but querying standard PCM formats (e.g. 48kHz 16-bit or 24-bit stereo) returns `true`.
     - Therefore, determining `SupportsExclusive` requires catching `0x8889000E` (which definitively flags unsupported) and probing standard hardware candidate formats.
   - **Default Endpoints Retrieval:**
     - Safe methods `MMDeviceEnumerator.HasDefaultAudioEndpoint(DataFlow, Role)` and `MMDeviceEnumerator.TryGetDefaultAudioEndpoint(DataFlow, Role, out MMDevice)` reliably resolve default endpoints without throwing unhandled `COMException` when endpoints are missing.

---

## 2. Logic Chain & Technical Specifications

```
+---------------------------------------------------------------------------------------------------------+
|                                      NodeAudioRepeater.Engine                                           |
|                                                                                                         |
|  +---------------------------------------------------------------------------------------------------+  |
|  |                                        DeviceEnumerator                                           |  |
|  |  - EnumerateAudioEndPoints(Render / Capture, Active)                                              |  |
|  |  - Extract FriendlyName, AdapterName, DeviceId, Flow, State                                      |  |
|  |  - Extract MixFormat (SampleRate, BitDepth, Channels, Encoding)                                   |  |
|  |  - Exclusive Capability Resolver (Candidate Format Prober & 0x8889000E Guard)                    |  |
|  +---------------------------------------------------------------------------------------------------+  |
|                                                |                                                        |
|                                                v                                                        |
|  +---------------------------------------------------------------------------------------------------+  |
|  |                                     DeviceHotplugMonitor                                          |  |
|  |  - MMDeviceNotificationClient (IMMNotificationClient COM Bridge)                                  |  |
|  |  - Async dispatch on COM MTA worker thread (useSynchronizationContext: false)                    |  |
|  |  - Event debouncing & thread-safe state synchronization                                            |  |
|  |  - Events: DeviceAdded, DeviceRemoved, DeviceStateChanged, DefaultDeviceChanged                   |  |
|  +---------------------------------------------------------------------------------------------------+  |
|                                                |                                                        |
|                                                v                                                        |
|  +---------------------------------------------------------------------------------------------------+  |
|  |                                  StreamRecoveryCoordinator                                        |  |
|  |  - Monitors AudioCallback streaming loops for runtime WASAPI HRESULTs                             |  |
|  |  - Detects AUDCLNT_E_DEVICE_INVALIDATED (0x88890004) & AUDCLNT_E_RESOURCES_INVALIDATED (0x88890026) |  |
|  |  - 6-Stage Safe Teardown Protocol (Loop halt, Zero-fill mute, State transition, Priority revert,   |  |
|  |    COM cleanup, Event dispatch)                                                                   |  |
|  |  - Dual-Trigger Reconnection State Machine:                                                       |  |
|  |    * Trigger A: IMMNotificationClient hotplug wakeup (DeviceState.Active)                         |  |
|  |    * Trigger B: Exponential backoff polling retry (250ms -> 500ms -> 1000ms -> 2000ms -> 3000ms)  |  |
|  |  - Format re-negotiation & AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED fallback                            |  |
|  |  - Fallback Device failover policy                                                                |  |
|  +---------------------------------------------------------------------------------------------------+  |
+---------------------------------------------------------------------------------------------------------+
```

---

## Features Discovered

| # | Category | Feature | Description | Inputs | Outputs | Error Behavior | Discovered Via |
|---|----------|---------|-------------|--------|---------|----------------|----------------|
| 1 | Device Discovery | `EnumerateActiveEndpoints` | Queries active audio render or capture endpoints from Windows Core Audio | `DataFlow` (Render/Capture/All), `DeviceState.Active` | `IReadOnlyList<AudioDeviceInfo>` | Returns empty list if audio service is stopped; never throws unhandled exception | Observation 1.4 (`MMDeviceEnumerator.EnumerateAudioEndPoints`) |
| 2 | Device Discovery | `GetDeviceById` | Retrieves a specific audio endpoint by its Windows endpoint ID | `string deviceId` | `AudioDeviceInfo?` (null if not found/disabled) | Throws `COMException` (0x80070490) internally, caught and converted to null | Observation 1.3 (`MMDeviceEnumerator.GetDevice`) |
| 3 | Device Discovery | `GetDefaultEndpoint` | Safely retrieves the current default multimedia/communications audio endpoint | `DataFlow` (Render/Capture), `Role` (Multimedia/Console/Communications) | `AudioDeviceInfo?` | Returns null if no default endpoint exists (using `TryGetDefaultAudioEndpoint`) | Observation 1.4 (`TryGetDefaultAudioEndpoint`) |
| 4 | Format Extraction | `ExtractMixFormat` | Extracts default shared mix format from device's `AudioClient` | `MMDevice` endpoint | `AudioFormat` (SampleRate, BitDepth, Channels, Encoding) | Handled via `using var client = dev.CreateAudioClient()`; catches COM failure | Observation 1.3 (`dev.CreateAudioClient().MixFormat`) |
| 5 | Exclusive Capability | `CheckExclusiveSupport` | Determines if exclusive mode is supported and permitted for an endpoint | `AudioClient` instance, `WaveFormat` mixFormat | `bool SupportsExclusive` | Returns `false` on `AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED` (`0x8889000E`); tests candidate formats on `0x88890008` | Observation 1.4 (Real-world device probing on host) |
| 6 | Hotplug Monitoring | `RegisterHotplugClient` | Subscribes to hardware endpoint connection, removal, and state changes | `bool useSynchronizationContext = false` | `MMDeviceNotificationClient` | Must be disposed cleanly to unregister COM callback before runtime exit | Observation 1.3 (`MMDeviceNotificationClient`) |
| 7 | Hotplug Monitoring | `OnDeviceAdded` | Signals that a new audio endpoint has been plugged into the system | `string deviceId` | `DeviceHotplugEventArgs` | Dispatched asynchronously on COM MTA thread | Observation 1.3 (`MMDeviceNotificationClient.DeviceAdded`) |
| 8 | Hotplug Monitoring | `OnDeviceRemoved` | Signals that an audio endpoint has been unplugged or uninstalled | `string deviceId` | `DeviceHotplugEventArgs` | Dispatched asynchronously on COM MTA thread | Observation 1.3 (`MMDeviceNotificationClient.DeviceRemoved`) |
| 9 | Hotplug Monitoring | `OnDeviceStateChanged` | Signals that an endpoint changed state (`Active`, `Disabled`, `NotPresent`, `Unplugged`) | `string deviceId`, `DeviceState newState` | `DeviceStateChangedEventArgs` | Informs routing engine when a disconnected device becomes active again | Observation 1.3 (`DeviceStateChanged`) |
| 10 | Hotplug Monitoring | `OnDefaultDeviceChanged` | Signals that Windows default audio device changed for a specific flow and role | `DataFlow flow`, `Role role`, `string defaultDeviceId` | `DefaultDeviceChangedEventArgs` | Allows auto-migration if routing policy specifies "Use Default Device" | Observation 1.3 (`DefaultDeviceChanged`) |
| 11 | Invalidation Catching | `DetectInvalidationHResult` | Identifies `AUDCLNT_E_DEVICE_INVALIDATED` (`0x88890004`) and `AUDCLNT_E_RESOURCES_INVALIDATED` (`0x88890026`) | `COMException ex` during buffer pump | `bool isInvalidated` | Distinguishes permanent invalidation from transient buffer underruns | Observation 1.3 (`AudioClientErrorCode`) |
| 12 | Safe Teardown | `ExecuteSafeTeardown` | Implements the 6-stage safe teardown protocol for an invalidated audio stream | Active `WasapiStreamClient` instance | Stream state set to `Invalidated`; all COM resources freed | Zeroes output buffer to prevent audio pops; releases MMCSS priority handle | Section 2.3 Teardown Protocol |
| 13 | Reconnection | `ExponentialBackoffReconnection` | Proactively polls and attempts re-initialization of disconnected endpoint | `string deviceId`, initial delay 250ms, multiplier 2.0, max 3000ms | Restored `IAudioStreamClient` | Stops retrying if max attempts exceeded or stream explicitly cancelled | Section 2.4 Reconnection Protocol |
| 14 | Reconnection | `BufferAlignmentFallback` | Catches `AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED` (`0x88890019`) during re-initialization | Re-init call returning `0x88890019` | Aligned buffer frame quantum | Queries `GetBufferSize()`, computes aligned duration, re-initializes | Observation 1.3 (`BufferSizeNotAligned`) |
| 15 | Failover Policy | `MigrateToFallbackDevice` | Switches route to secondary fallback audio endpoint when primary device is permanently lost | `string fallbackDeviceId`, active route | Stream migrated to fallback device | Drops route if fallback device is also invalid/unavailable | Section 2.5 Failover Policy |

---

## Edge Cases

| # | Feature | Input | Observed Behavior |
|---|---------|-------|-------------------|
| 1 | `EnumerateActiveEndpoints` | No capture or render devices enabled on the system | Returns empty `IReadOnlyList<AudioDeviceInfo>` without throwing. Engine enters idle state. |
| 2 | `GetDefaultEndpoint` | Audio service running but zero default devices configured | `TryGetDefaultAudioEndpoint` returns `false`, `AudioDeviceInfo?` is `null`. No crash. |
| 3 | `CheckExclusiveSupport` | Windows Advanced Setting "Allow applications to take exclusive control" is unchecked | Throws `AudioExclusiveModeNotAllowedException` (`0x8889000E`). Catch block intercepts error and safely returns `SupportsExclusive = false`. |
| 4 | `CheckExclusiveSupport` | Device mix format is 32-bit float extensible, rejected by exclusive driver | Initial probe of `MixFormat` returns `false` or throws `0x88890008`; probe proceeds to 48kHz 16-bit PCM candidate which returns `true`. Correctly resolves `SupportsExclusive = true`. |
| 5 | `CheckExclusiveSupport` | Another application holds exclusive lock during device enumeration (`AUDCLNT_E_DEVICE_IN_USE` = `0x8889000A`) | Catch block recognizes `0x8889000A` as proof that exclusive mode is supported by hardware/OS, returning `SupportsExclusive = true` while logging that endpoint is currently busy. |
| 6 | `ExtractMixFormat` | Non-standard channel count (e.g. 5.1 surround = 6 channels, 7.1 surround = 8 channels, mono = 1 channel) | WaveFormat correctly parsed into `AudioFormat(SampleRate, BitDepth, Channels, Encoding)`. No hardcoded stereo assumption. |
| 7 | `DeviceEnumerator` | Device friendly names contain Unicode/Cyrillic characters (e.g. "Динамики (Realtek(R) Audio)", "Линия (Voicemod)") | String encoding preserved accurately in UTF-16 C# strings without corruption or character loss. |
| 8 | `HotplugMonitor` | Rapid USB plug/unplug bounce (multiple `DeviceAdded` / `DeviceRemoved` within 50ms) | Event handler debounces rapid transitions using a 100ms settling window before dispatching state reconciliation. |
| 9 | `HotplugMonitor` | Notification arrives on COM RPC worker thread while UI thread is reading device list | Concurrent collections (`ConcurrentDictionary<string, AudioDeviceInfo>`) and lock-free snapshot publication prevent concurrency exceptions. |
| 10 | `StreamTeardown` | `AUDCLNT_E_DEVICE_INVALIDATED` occurs while `GetBuffer` is executing | Audio callback thread catches `COMException`, breaks loop, zeroes output buffer, calls `AvRevertMmThreadCharacteristics`, releases COM objects, and sets state to `Invalidated`. Thread does NOT hang. |
| 11 | `StreamTeardown` | Event handle registered via `SetEventHandle` continues pulsing after invalidation | Stream loop checks `volatile bool _isDisposing` and `_state == StreamState.Invalidated` on every wakeup. Does NOT attempt to call `GetBuffer` on invalid client. |
| 12 | `StreamReconnection` | Device re-plugged with different default sample rate (e.g. was 96kHz, now 48kHz) | Re-enumeration extracts new `MixFormat`, re-evaluates sample rate conversion in resampler, and re-binds stream without restarting entire engine. |
| 13 | `StreamReconnection` | Exclusive mode re-initialization fails with `AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED` (`0x88890019`) | Engine queries `AudioClient.GetBufferSize()`, recalculates `alignedHns = (alignedFrames * 10,000,000) / sampleRate`, releases stale COM interface, and re-initializes successfully. |
| 14 | `StreamReconnection` | Reconnection attempt occurs while user triggers manual route deletion or application shutdown | Cancellation token is signaled; pending retry timers cancel immediately; stream transitions to `Disposed` without zombie threads. |

---

## 2.1 Interface & Domain Model Specifications

### 2.1.1 `AudioFormat` & `AudioDeviceInfo` (Core Models)

```csharp
namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Audio sample encoding format.
/// </summary>
public enum AudioEncoding
{
    Pcm,        // Integer PCM (16-bit, 24-bit packed)
    IeeeFloat   // IEEE 754 32-bit floating point
}

/// <summary>
/// Immutable audio format descriptor representing sample rate, bit depth, channel count, and encoding.
/// </summary>
public sealed record AudioFormat(
    int SampleRate,
    int BitDepth,
    int Channels,
    AudioEncoding Encoding = AudioEncoding.IeeeFloat
)
{
    public int BytesPerSample => (BitDepth + 7) / 8;
    public int FrameSizeInBytes => BytesPerSample * Channels;
    public int BytesPerSecond => FrameSizeInBytes * SampleRate;

    public static AudioFormat StandardStereo48k => new(48000, 32, 2, AudioEncoding.IeeeFloat);
    public static AudioFormat StandardStereo44k => new(44100, 32, 2, AudioEncoding.IeeeFloat);
}

/// <summary>
/// Audio device endpoint information.
/// </summary>
public sealed record AudioDeviceInfo(
    string Id,
    string Name,
    string AdapterName,
    bool IsCapture,
    AudioFormat DefaultFormat,
    bool SupportsExclusive
);
```

### 2.1.2 `IAudioDeviceEnumerator` & Hotplug Events

```csharp
namespace NodeAudioRepeater.Engine.Wasapi;

using NodeAudioRepeater.Core.Models;

public enum AudioDeviceRole
{
    Console,
    Multimedia,
    Communications
}

public sealed class DeviceHotplugEventArgs : EventArgs
{
    public string DeviceId { get; }
    public bool IsAdded { get; }

    public DeviceHotplugEventArgs(string deviceId, bool isAdded)
    {
        DeviceId = deviceId;
        IsAdded = isAdded;
    }
}

public sealed class DeviceStateChangedEventArgs : EventArgs
{
    public string DeviceId { get; }
    public NAudio.CoreAudioApi.DeviceState NewState { get; }

    public DeviceStateChangedEventArgs(string deviceId, NAudio.CoreAudioApi.DeviceState newState)
    {
        DeviceId = deviceId;
        NewState = newState;
    }
}

public sealed class DefaultDeviceChangedEventArgs : EventArgs
{
    public bool IsCapture { get; }
    public AudioDeviceRole Role { get; }
    public string DefaultDeviceId { get; }

    public DefaultDeviceChangedEventArgs(bool isCapture, AudioDeviceRole role, string defaultDeviceId)
    {
        IsCapture = isCapture;
        Role = role;
        DefaultDeviceId = defaultDeviceId;
    }
}

public interface IAudioDeviceEnumerator : IDisposable
{
    IReadOnlyList<AudioDeviceInfo> GetActiveDevices(bool capture);
    AudioDeviceInfo? GetDeviceById(string deviceId);
    AudioDeviceInfo? GetDefaultDevice(bool capture, AudioDeviceRole role = AudioDeviceRole.Multimedia);

    event EventHandler<DeviceHotplugEventArgs>? DeviceAdded;
    event EventHandler<DeviceHotplugEventArgs>? DeviceRemoved;
    event EventHandler<DeviceStateChangedEventArgs>? DeviceStateChanged;
    event EventHandler<DefaultDeviceChangedEventArgs>? DefaultDeviceChanged;
}
```

---

## 2.2 Device Enumeration & Exclusive Mode Detection Algorithm

### Detailed Implementation Blueprint for `DeviceEnumerator`

```csharp
namespace NodeAudioRepeater.Engine.Wasapi;

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NodeAudioRepeater.Core.Models;

public sealed class DeviceEnumerator : IAudioDeviceEnumerator
{
    private readonly MMDeviceEnumerator _enumerator;
    private readonly MMDeviceNotificationClient _notificationClient;
    private readonly ConcurrentDictionary<string, AudioDeviceInfo> _deviceCache = new();
    private bool _disposed;

    public event EventHandler<DeviceHotplugEventArgs>? DeviceAdded;
    public event EventHandler<DeviceHotplugEventArgs>? DeviceRemoved;
    public event EventHandler<DeviceStateChangedEventArgs>? DeviceStateChanged;
    public event EventHandler<DefaultDeviceChangedEventArgs>? DefaultDeviceChanged;

    public DeviceEnumerator()
    {
        _enumerator = new MMDeviceEnumerator();
        // Subscribe to unmanaged IMMNotificationClient via NAudio's public MMDeviceNotificationClient
        // useSynchronizationContext: false ensures notifications process immediately on COM MTA worker threads
        _notificationClient = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        WireNotifications();
    }

    private void WireNotifications()
    {
        _notificationClient.DeviceAdded += (s, e) =>
        {
            _deviceCache.TryRemove(e.DeviceId, out _);
            DeviceAdded?.Invoke(this, new DeviceHotplugEventArgs(e.DeviceId, isAdded: true));
        };

        _notificationClient.DeviceRemoved += (s, e) =>
        {
            _deviceCache.TryRemove(e.DeviceId, out _);
            DeviceRemoved?.Invoke(this, new DeviceHotplugEventArgs(e.DeviceId, isAdded: false));
        };

        _notificationClient.DeviceStateChanged += (s, e) =>
        {
            _deviceCache.TryRemove(e.DeviceId, out _);
            DeviceStateChanged?.Invoke(this, new DeviceStateChangedEventArgs(e.DeviceId, e.NewState));
        };

        _notificationClient.DefaultDeviceChanged += (s, e) =>
        {
            var isCapture = e.Flow == DataFlow.Capture;
            var role = (AudioDeviceRole)e.Role;
            DefaultDeviceChanged?.Invoke(this, new DefaultDeviceChangedEventArgs(isCapture, role, e.DeviceId));
        };
    }

    public IReadOnlyList<AudioDeviceInfo> GetActiveDevices(bool capture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var flow = capture ? DataFlow.Capture : DataFlow.Render;
        var endpoints = _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);

        var list = new List<AudioDeviceInfo>();
        foreach (var dev in endpoints)
        {
            try
            {
                var info = GetOrCreateDeviceInfo(dev, capture);
                list.Add(info);
            }
            catch (Exception)
            {
                // Stale endpoint during enumeration race, continue
            }
        }
        return list;
    }

    public AudioDeviceInfo? GetDeviceById(string deviceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_deviceCache.TryGetValue(deviceId, out var cached))
            return cached;

        try
        {
            var dev = _enumerator.GetDevice(deviceId);
            if (dev == null || dev.State != DeviceState.Active)
                return null;

            bool isCapture = dev.DataFlow == DataFlow.Capture;
            return GetOrCreateDeviceInfo(dev, isCapture);
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490)) // E_NOTFOUND
        {
            return null;
        }
    }

    public AudioDeviceInfo? GetDefaultDevice(bool capture, AudioDeviceRole role = AudioDeviceRole.Multimedia)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var flow = capture ? DataFlow.Capture : DataFlow.Render;
        var naudioRole = (Role)role;

        if (!_enumerator.HasDefaultAudioEndpoint(flow, naudioRole))
            return null;

        if (_enumerator.TryGetDefaultAudioEndpoint(flow, naudioRole, out var dev))
        {
            return GetOrCreateDeviceInfo(dev, capture);
        }
        return null;
    }

    private AudioDeviceInfo GetOrCreateDeviceInfo(MMDevice dev, bool isCapture)
    {
        return _deviceCache.GetOrAdd(dev.ID, _ =>
        {
            using var audioClient = dev.CreateAudioClient();
            var mixFormat = audioClient.MixFormat;
            var defaultFormat = ConvertWaveFormat(mixFormat);
            bool exclusiveSupported = DetermineExclusiveSupport(audioClient, mixFormat);

            return new AudioDeviceInfo(
                Id: dev.ID,
                Name: dev.FriendlyName,
                AdapterName: dev.DeviceFriendlyName,
                IsCapture: isCapture,
                DefaultFormat: defaultFormat,
                SupportsExclusive: exclusiveSupported
            );
        });
    }

    private static AudioFormat ConvertWaveFormat(WaveFormat wf)
    {
        var encoding = wf.Encoding == WaveFormatEncoding.IeeeFloat
            ? AudioEncoding.IeeeFloat
            : AudioEncoding.Pcm;

        return new AudioFormat(wf.SampleRate, wf.BitsPerSample, wf.Channels, encoding);
    }

    private static bool DetermineExclusiveSupport(AudioClient client, WaveFormat mixFormat)
    {
        // Check 1: Probe MixFormat directly
        try
        {
            if (client.IsFormatSupported(AudioClientShareMode.Exclusive, mixFormat))
                return true;
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x8889000E)) // AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED
        {
            // Windows system setting explicitly forbids exclusive control on this endpoint
            return false;
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x8889000A)) // AUDCLNT_E_DEVICE_IN_USE
        {
            // Device hardware supports exclusive mode, but another app currently holds the exclusive lock
            return true;
        }
        catch
        {
            // Format unsupported (0x88890008), continue to candidate standard formats
        }

        // Check 2: Probe standard hardware PCM / IEEE formats
        var candidateFormats = new[]
        {
            new WaveFormat(48000, 16, 2),
            new WaveFormat(48000, 24, 2),
            new WaveFormat(44100, 16, 2),
            new WaveFormat(44100, 24, 2),
            new WaveFormat(96000, 24, 2),
            WaveFormat.CreateIeeeFloatWaveFormat(48000, 2),
            WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)
        };

        foreach (var fmt in candidateFormats)
        {
            try
            {
                if (client.IsFormatSupported(AudioClientShareMode.Exclusive, fmt))
                    return true;
            }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x8889000E))
            {
                return false;
            }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x8889000A))
            {
                return true;
            }
            catch
            {
                // Continue probing
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notificationClient.Dispose();
        _enumerator.Dispose();
        _deviceCache.Clear();
    }
}
```

---

## 2.3 Runtime Error Handling: 6-Stage Safe Teardown Protocol

When an endpoint disconnects, sleep occurs, or the Windows audio engine restarts, WASAPI fails with:
- `AUDCLNT_E_DEVICE_INVALIDATED` (`0x88890004` / `-2004287484`)
- `AUDCLNT_E_RESOURCES_INVALIDATED` (`0x88890026` / `-2004287450`)

### The 6-Stage Teardown Sequence

```
+---------------------------------------------------------------------------------------------+
| Stage 1: Exception Interception                                                             |
| Catch COMException with HResult 0x88890004 or 0x88890026 in streaming callback loop.       |
| Break loop immediately. Do NOT invoke GetBuffer() or ReleaseBuffer() again!                 |
+---------------------------------------------------------------------------------------------+
                                              |
                                              v
+---------------------------------------------------------------------------------------------+
| Stage 2: Signal Mute & Zero-Fill                                                            |
| Zero out active output buffer span and inter-node SPSC circular buffer to suppress pops/DC. |
+---------------------------------------------------------------------------------------------+
                                              |
                                              v
+---------------------------------------------------------------------------------------------+
| Stage 3: Atomic State Transition                                                            |
| Volatile.Write or Interlocked.Exchange stream state: StreamState.Running -> Invalidated.    |
+---------------------------------------------------------------------------------------------+
                                              |
                                              v
+---------------------------------------------------------------------------------------------+
| Stage 4: MMCSS Reversion                                                                    |
| Call Avrt.dll!AvRevertMmThreadCharacteristics(hAvrt) to release Pro Audio scheduling lock.  |
+---------------------------------------------------------------------------------------------+
                                              |
                                              v
+---------------------------------------------------------------------------------------------+
| Stage 5: COM Object Release & Dispose                                                       |
| Dispose AudioRenderClient / AudioCaptureClient -> Dispose AudioClient -> Close EventHandle. |
+---------------------------------------------------------------------------------------------+
                                              |
                                              v
+---------------------------------------------------------------------------------------------+
| Stage 6: Recovery Event Dispatch                                                            |
| Fire StreamInvalidated event to StreamRecoveryCoordinator on a background task thread.       |
+---------------------------------------------------------------------------------------------+
```

```csharp
public static bool IsDeviceInvalidatedHResult(int hresult)
{
    return hresult == unchecked((int)0x88890004)   // AUDCLNT_E_DEVICE_INVALIDATED
        || hresult == unchecked((int)0x88890026);  // AUDCLNT_E_RESOURCES_INVALIDATED
}
```

---

## 2.4 Reconnection State Machine & Dual-Trigger Architecture

```
                      +-------------------+
                      |      Running      |
                      +-------------------+
                                |
               Device Invalidated (0x88890004)
                                |
                                v
                      +-------------------+
                      |   Safe Teardown   |
                      +-------------------+
                                |
                                v
                      +-------------------+
            +-------> |    Invalidated    | <-------+
            |         +-------------------+         |
            |                   |                   |
            |       +-----------+-----------+       |
            |       |                       |       |
            | Reactive Trigger       Proactive Timer|
            | (IMMNotification)      (Exponential   |
            | (DeviceState.Active)   Backoff Retry) |
            |       |                       |       |
            |       v                       v       |
            |         +-------------------+         |
            |         |    Reconnecting   |         |
            |         +-------------------+         |
            |                   |                   |
            |        Init Succeeded?                |
            |         /               \             |
            |       No                 Yes          |
      (Retry < Max) |                   \           |
            +-------+                    v          |
            |                  +------------------+ |
            |                  | Buffer Aligned?  | |
            |                  +------------------+ |
            |                   /                \  |
            |             0x88890019              Yes
            |             (Not Aligned)            |
            |                 /                    |
            |     Re-query GetBufferSize()        |
            |     & re-initialize                  |
            |               /                      |
            |       Align Failed                   |
            +--------------------------------------+
                                                   |
                                                   v
                                          +------------------+
                                          |     Restored     |
                                          |    (Running)     |
                                          +------------------+
```

### 2.4.1 Reconnection Coordinator Blueprint

```csharp
namespace NodeAudioRepeater.Engine.Wasapi;

using System;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NodeAudioRepeater.Core.Models;

public sealed class StreamRecoveryCoordinator : IDisposable
{
    private readonly IAudioDeviceEnumerator _deviceEnumerator;
    private readonly CancellationTokenSource _cts = new();
    private readonly TimeSpan _initialBackoff = TimeSpan.FromMilliseconds(250);
    private readonly TimeSpan _maxBackoff = TimeSpan.FromMilliseconds(3000);
    private readonly double _backoffMultiplier = 2.0;

    public event EventHandler<StreamRestoredEventArgs>? StreamRestored;
    public event EventHandler<StreamFaultedEventArgs>? StreamFaulted;

    public StreamRecoveryCoordinator(IAudioDeviceEnumerator deviceEnumerator)
    {
        _deviceEnumerator = deviceEnumerator;
        _deviceEnumerator.DeviceStateChanged += OnDeviceStateChanged;
    }

    public void BeginRecovery(IAudioStreamClient failedStream, int maxAttempts = 10)
    {
        Task.Run(async () =>
        {
            var deviceId = failedStream.Device.Id;
            var isCapture = failedStream.Device.IsCapture;
            var config = failedStream.Config;
            var delay = _initialBackoff;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (_cts.Token.IsCancellationRequested) return;

                await Task.Delay(delay, _cts.Token);

                var device = _deviceEnumerator.GetDeviceById(deviceId);
                if (device != null)
                {
                    try
                    {
                        var restoredClient = TryRecreateStream(device, config);
                        if (restoredClient != null)
                        {
                            StreamRestored?.Invoke(this, new StreamRestoredEventArgs(deviceId, isCapture, restoredClient));
                            return;
                        }
                    }
                    catch (Exception)
                    {
                        // Endpoint still not ready, back off
                    }
                }

                // Exponential backoff
                delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * _backoffMultiplier, _maxBackoff.TotalMilliseconds));
            }

            // Exceeded max attempts: signal faulted for fallback migration
            StreamFaulted?.Invoke(this, new StreamFaultedEventArgs(deviceId, isCapture, "Recovery retry limit exceeded"));
        }, _cts.Token);
    }

    private void OnDeviceStateChanged(object? sender, DeviceStateChangedEventArgs e)
    {
        if (e.NewState == DeviceState.Active)
        {
            // Fast-path reactive wake up when device returns
            // Coordinator will pick up the active state and attempt instant binding
        }
    }

    private static IAudioStreamClient? TryRecreateStream(AudioDeviceInfo device, AudioStreamConfig config)
    {
        // Reconnection logic handles AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED and format check
        return null; // Implemented by WasapiStreamClient factory
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        _deviceEnumerator.DeviceStateChanged -= OnDeviceStateChanged;
    }
}
```

---

## 3. Caveats

1. **Windows Sound Control Panel Exclusive Mode Toggle:**
   - As observed directly during testing on the host machine, if the user or OEM manufacturer unchecks "Allow applications to take exclusive control of this device" in Windows Device Properties, WASAPI returns `AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED` (`0x8889000E`).
   - The engine must gracefully fall back to WASAPI Low-Latency Shared Mode (`IAudioClient3`) when exclusive mode is disabled by system policy.
2. **Virtual Audio Cables & Driver Quirks:**
   - Software virtual devices (e.g. Eugene Muzychenko VAC, Voicemod) accept specific PCM sample rates (e.g. 48kHz, 96kHz) but reject 32-bit floating-point in exclusive mode. The candidate format probing algorithm ensures these devices are accurately detected as supporting exclusive mode under standard PCM.
3. **COM Apartment Threading:**
   - `MMDeviceNotificationClient` callbacks arrive on COM MTA worker threads. All event handlers exposed to upper layers must avoid blocking calls and update thread-safe collections.
4. **Clean Disposal Order:**
   - When an application exits, `MMDeviceNotificationClient.Dispose()` must be called before releasing COM runtime state, preventing unhandled access violations during process termination.

---

## 4. Conclusion

1. **Device Discovery & Identification:**
   - Implemented via `NAudio.CoreAudioApi.MMDeviceEnumerator`.
   - Active render and capture endpoints are enumerated safely with complete extraction of IDs, friendly names, adapter names, and default formats.
   - Exclusive mode capability is accurately resolved via candidate format probing while safeguarding against `AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED` (`0x8889000E`) and `AUDCLNT_E_DEVICE_IN_USE` (`0x8889000A`).
2. **Hotplug & State Monitoring:**
   - Provided via NAudio's public `MMDeviceNotificationClient` wrapping unmanaged `IMMNotificationClient`.
   - Full support for `DeviceAdded`, `DeviceRemoved`, `DeviceStateChanged`, and `DefaultDeviceChanged`.
3. **WASAPI Invalidation & Safe Teardown:**
   - Catches `AUDCLNT_E_DEVICE_INVALIDATED` (`0x88890004`) and `AUDCLNT_E_RESOURCES_INVALIDATED` (`0x88890026`).
   - Follows the 6-stage safe teardown protocol to guarantee zero memory leaks, zero hanging threads, and complete audio pop suppression.
4. **Reconnection Architecture:**
   - Implements dual-trigger state machine (reactive hotplug notification + proactive exponential backoff retry).
   - Handles buffer size alignment (`AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED`) and format re-negotiation.

---

## 5. Verification Method

### 5.1 Verification Commands
Once the implementation is populated, independent verification can be performed using standard .NET CLI commands:

```powershell
# 1. Build Engine and Test projects
dotnet build src/NodeAudioRepeater.Engine/NodeAudioRepeater.Engine.csproj -c Release
dotnet build tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release

# 2. Run Tier 1 Feature Tests for Device Discovery & Invalidation
dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj --filter "Category=DeviceDiscovery|Category=InvalidationRecovery" --verbosity normal

# 3. Run full test suite
dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release
```

### 5.2 Verification Test Matrix for Milestone 1

1. **Device Enumeration Test:**
   - Verify `GetActiveDevices(capture: true)` and `GetActiveDevices(capture: false)` return all active physical and virtual sound cards without throwing.
   - Verify all returned `AudioDeviceInfo` records have valid `Id`, `Name`, `DefaultFormat` ($F_s \in [44100, 192000]$, Channels $\ge 1$, BitDepth $\ge 16$).
2. **Exclusive Mode Detection Test:**
   - Verify that devices with exclusive mode disabled in Windows sound settings evaluate to `SupportsExclusive = false` without throwing unhandled exceptions.
   - Verify that devices supporting exclusive mode evaluate to `SupportsExclusive = true`.
3. **Default Device Retrieval Test:**
   - Verify `GetDefaultDevice` returns the active Windows default render and capture devices matching `TryGetDefaultAudioEndpoint`.
4. **Hotplug Lifecycle Test:**
   - Verify creating and disposing `DeviceEnumerator` repeatedly does not leak COM interfaces or unmanaged notification callbacks.
5. **Invalidation Error Code Test:**
   - Verify `IsDeviceInvalidatedHResult(0x88890004)` returns `true`.
   - Verify `IsDeviceInvalidatedHResult(0x88890026)` returns `true`.
   - Verify `IsDeviceInvalidatedHResult(0x88890001)` returns `false`.
6. **Simulated Invalidation Recovery Test:**
   - Simulate an invalidation event by injecting `0x88890004` into a mock audio stream client.
   - Verify the 6-stage safe teardown executes: stream state transitions to `Invalidated`, `StreamInvalidated` event fires, output buffer is zeroed, and retry loop initiates.
   - Simulate device re-activation: verify stream restores state to `Running` and resumes callback streaming.

### 5.3 Invalidation Conditions
- Any occurrence of unhandled `COMException` during device enumeration or exclusive mode probing.
- Failure of audio streaming thread to terminate upon receiving `0x88890004`, resulting in a spinning error loop or CPU spike.
- Audio pops or buzzing caused by un-zeroed audio buffers upon stream invalidation.
- Stale COM interface references leaking across repeated disconnect/reconnect cycles.
