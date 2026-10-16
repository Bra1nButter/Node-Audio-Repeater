# Concurrency & Thread-Safety Remediation Blueprint: Milestone 1 Iteration 2

**Author**: `m1_it2_explorer_2` (Roles: explorer, specialist)  
**Date**: 2026-10-15  
**Working Directory**: `.agents/teamwork/m1_it2_explorer_2`  
**Target Solution**: `NodeAudioRepeater.sln`  
**Status**: COMPLETE (Read-Only Analysis & Remediation Blueprint)

---

## Executive Summary

This investigation resolves the critical concurrency defects and COM threading hazards identified by Reviewer 1 and Challenger 1:
1. **`MockAudioStreamClient.SimulateBufferCycle` Race Condition**: Elimination of `NullReferenceException` during concurrent `Stop()` / `SimulateBufferCycle()` cycles via synchronized lifecycle transitions and local delegate capture (`var cb = _callback; if (cb != null) cb.Invoke(...)`).
2. **`WasapiStreamClient` Lifecycle Synchronization**: Elimination of orphaned worker threads, lost stop signals, and race conditions during driver initialization and teardown via a dedicated reentrant `_lifecycleLock` protecting `Start()`, `Stop()`, and `Dispose()`.
3. **`WasapiStreamClient` COM Apartment State**: Enforcement of `ApartmentState.MTA` on the audio worker thread before invocation, preventing COM marshaling overhead, cross-apartment call latency, and STA thread contamination.

---

## 1. Observation

### 1.1 Direct Source Code Observations

#### Observation 1.1: `MockAudioStreamClient.cs` Delegate Race & State Corruption
**File**: `src/NodeAudioRepeater.Core/Mocks/MockAudioStreamClient.cs`
- **Lines 18–19**:
  ```csharp
  private AudioCallback? _callback;
  private volatile bool _isRunning;
  ```
  Only `_isRunning` is marked `volatile`. `_callback` has no memory barrier or synchronization.
- **Lines 59–63 (`Stop`)**:
  ```csharp
  public void Stop()
  {
      _isRunning = false;
      _callback = null;
  }
  ```
- **Lines 70–71 & 99 (`SimulateBufferCycle`)**:
  ```csharp
  public void SimulateBufferCycle(float frequency = 440.0f)
  {
      if (!_isRunning || _callback == null)
          throw new InvalidOperationException("Stream is not running.");
      ...
      _callback.Invoke(span, frameCount, channels);
  ```
- **Empirical Execution & Crash**:
  In `tests/NodeAudioRepeater.Tests/Tier2_Boundary/Milestone1ChallengerStressTests.cs` (lines 467–515), concurrent execution of `SimulateBufferCycle()` alongside `Start()` / `Stop()` threw:
  ```text
  System.NullReferenceException: Object reference not set to an instance of an object.
     at NodeAudioRepeater.Core.Mocks.MockAudioStreamClient.SimulateBufferCycle(Single frequency) in MockAudioStreamClient.cs:line 99
  ```
- **Shared Mutable State in `MockAudioStreamClient`**:
  `_buffer` (line 16: `float[] _buffer`) and `_phase` (line 23: `double _phase`) are instance fields mutated during `SimulateBufferCycle`. When multiple threads invoke `SimulateBufferCycle` concurrently without a synchronization lock, `_buffer` memory is concurrently overwritten and `_phase` arithmetic experiences race conditions.

---

#### Observation 1.2: `WasapiStreamClient.cs` Unsynchronized Lifecycle Methods
**File**: `src/NodeAudioRepeater.Engine/Wasapi/WasapiStreamClient.cs`
- **Lines 54–61 (`Start`)**:
  ```csharp
  public void Start(AudioCallback callback)
  {
      ObjectDisposedException.ThrowIf(_disposed, this);
      ArgumentNullException.ThrowIfNull(callback);

      if (_isRunning)
          throw new InvalidOperationException("Audio stream is already running.");
  ```
  No locking mechanism exists. If two threads enter `Start()` concurrently, both pass `!_isRunning`, instantiate two `WasapiAudioClient` instances on the same physical audio device, and start two worker threads.
- **Lines 80–83 (`_workerThread` creation & start)**:
  ```csharp
  _workerThread = new Thread(_device.IsCapture ? RunCaptureLoop : RunRenderLoop)
  {
      Name = threadName,
      IsBackground = true,
      Priority = ThreadPriority.Highest
  };
  _workerThread.Start();
  ```
  If thread 2 overwrites `_workerThread`, thread 1's worker thread is orphaned and runs forever in an unmanageable state.
- **Lines 85–105 (`Stop`)**:
  ```csharp
  public void Stop()
  {
      if (!_isRunning)
          return;

      _isRunning = false;
      _stopEvent.Set();
      ...
      _audioClient = null;
  }
  ```
  If `Stop()` is called concurrently while `Start()` is executing hardware initialization, `_isRunning` is still `false`. `Stop()` early-exits. `Start()` then sets `_isRunning = true` and starts the worker thread. The caller assumes the stream stopped, but it continues pumping audio.
- **Lines 292–300 (`Dispose`)**:
  ```csharp
  public void Dispose()
  {
      if (!_disposed)
      {
          Stop();
          _bufferReadyEvent.Dispose();
          _stopEvent.Dispose();
          _disposed = true;
      }
  }
  ```
  If `Dispose()` is called concurrently with `Start()`, or while the worker loop is evaluating `WaitHandle.WaitAny(_waitHandles, 500)`, wait handles are disposed out from under the waiting thread, throwing `ObjectDisposedException`.

---

#### Observation 1.3: `WasapiStreamClient.cs` Missing MTA Thread Apartment State
**File**: `src/NodeAudioRepeater.Engine/Wasapi/WasapiStreamClient.cs`
- **Lines 76–83**:
  ```csharp
  _workerThread = new Thread(_device.IsCapture ? RunCaptureLoop : RunRenderLoop)
  {
      Name = threadName,
      IsBackground = true,
      Priority = ThreadPriority.Highest
  };
  _workerThread.Start();
  ```
- **Apartment State**: `_workerThread.SetApartmentState(ApartmentState.MTA)` is never invoked.
- `grep_search` across `src/` and `tests/` confirmed 0 occurrences of `ApartmentState`.
- WASAPI interfaces (`IAudioClient`, `IAudioCaptureClient`, `IAudioRenderClient`) are native free-threaded MTA COM objects. In a WPF desktop application (where the UI thread is `[STAThread]`), worker threads without explicit MTA configuration risk COM marshaling context switches or apartment inheritance issues.

---

## 2. Logic Chain

### 2.1 Trace from Observations to Failure Modes

```
[Observation 1.1: MockAudioStreamClient]
Thread A enters SimulateBufferCycle()
       │
       ▼
Evaluates `if (!_isRunning || _callback == null)` -> passes (is true & not null)
       │
       ├─────────────────────────────────> Thread B calls Stop()
       │                                   Sets `_isRunning = false; _callback = null;`
       ▼
Thread A reaches `_callback.Invoke(span, ...)`
       │
       ▼
`_callback` is now null -> Throws System.NullReferenceException (CRASH)
```

1. **Root Cause in `MockAudioStreamClient`**:
   - The check at line 70 and the invocation at line 99 are non-atomic.
   - `_callback` is a shared field that can be set to null by another thread at any instant between line 70 and line 99.
   - Multiple threads calling `SimulateBufferCycle` simultaneously corrupt the single `_buffer` array and `_phase` calculation.
2. **Remediation Logic for `MockAudioStreamClient`**:
   - Introduce an internal synchronization lock `private readonly object _syncLock = new();`.
   - In `Start`: Acquire `_syncLock`, verify `_isRunning`, set `_callback = callback; _isRunning = true;`.
   - In `Stop`: Acquire `_syncLock`, set `_isRunning = false; _callback = null;`.
   - In `SimulateBufferCycle`: Acquire `_syncLock`. Capture delegate into local variable `var cb = _callback;`. Verify `!_isRunning || cb == null`. Synthesize buffer. Invoke `if (cb != null) cb.Invoke(...)`.
   - Because `Monitor` in .NET is reentrant, if a callback invokes `client.Stop()` synchronously on the same thread, `Stop()` can acquire `_syncLock` without deadlocking.
   - If another thread invokes `client.Stop()`, it waits until the buffer cycle completes, guaranteeing zero `NullReferenceException` and zero buffer corruption.

---

### 2.2 Trace for `WasapiStreamClient` Lifecycle & COM Apartment

```
[Observation 1.2: WasapiStreamClient]
Thread A calls Start()                Thread B calls Start() concurrently
       │                                     │
       ▼                                     ▼
Evaluates `if (_isRunning)`           Evaluates `if (_isRunning)`
(both see false!)                     (both see false!)
       │                                     │
       ▼                                     ▼
Initializes WasapiAudioClient #1      Initializes WasapiAudioClient #2
Creates Thread #1                     Creates Thread #2
Overwrites `_workerThread = Thread #2`
       │
       ▼
Thread #1 is permanently ORPHANED -> Cannot be joined or stopped!
```

1. **Root Cause in `WasapiStreamClient`**:
   - `Start()`, `Stop()`, and `Dispose()` modify shared mutable driver state (`_audioClient`, `_workerThread`, `_conversionBuffer`, `_isRunning`, `_disposed`) without synchronization.
   - Invalidation teardown sets `_isRunning = false` in the worker thread. If `Stop()` only checks `if (!_isRunning) return;`, `_audioClient` is never stopped or disposed, causing unmanaged COM resource leaks.
2. **Remediation Logic for `WasapiStreamClient`**:
   - Introduce `private readonly object _lifecycleLock = new();`.
   - Wrap `Start()`, `Stop()`, and `Dispose()` with `lock (_lifecycleLock)`.
   - In `Start()`: Double-check `_disposed` and `_isRunning` inside the lock.
   - In `Stop()`: Guard condition must be `if (!_isRunning && _audioClient == null && _workerThread == null) return;`. Even if `_isRunning` was cleared by device invalidation, `_audioClient` and `_workerThread` are cleaned up deterministically.
   - Prevent self-deadlock: If `Stop()` is called by the worker thread itself (e.g. via an event callback), do not call `_workerThread.Join(1500)`. Only call `Join` when `Thread.CurrentThread != _workerThread`.
   - In `Dispose()`: Acquire `_lifecycleLock`, call `Stop()`, wait for thread termination, and only then dispose `_bufferReadyEvent` and `_stopEvent`.
   - In the worker loop (`RunCaptureLoop` / `RunRenderLoop`): Wrap `WaitHandle.WaitAny` in `try { ... } catch (ObjectDisposedException) { break; }` to exit silently if wait handles are disposed during teardown.
   - Enforce MTA: Call `_workerThread.SetApartmentState(ApartmentState.MTA)` immediately before `_workerThread.Start()`.

---

## 3. Caveats

1. **Thread.Join Timeout Bound**:
   - `_workerThread.Join(1500)` waits up to 1.5 seconds. If a malfunctioning third-party audio driver blocks indefinitely inside a native WASAPI call (`IAudioCaptureClient::GetBuffer`), the join will timeout, and `_workerThread = null` will allow `Stop()` to complete without hanging the application.
2. **Reentrancy within Audio Callbacks**:
   - While `MockAudioStreamClient._syncLock` allows reentrant calls on the same thread (e.g., calling `Stop()` from within the callback), users should generally not perform heavy operations or lock inversions inside real-time audio callbacks.
3. **Exclusive Mode Device Access**:
   - In exclusive mode render streaming, WASAPI hardware drivers require full buffer fills (`totalBufferFrames`), whereas shared mode requires `totalBufferFrames - padding`. The blueprint includes this differentiation.

---

## 4. Conclusion & Remediation Blueprints

### 4.1 Remediation Blueprint: `MockAudioStreamClient.cs`

#### Before vs After Code Comparison

```csharp
<<<< CURRENT (VULNERABLE)
    public void Start(AudioCallback callback)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(callback);

        if (_isRunning)
            throw new InvalidOperationException("Stream is already running.");

        _callback = callback;
        _isRunning = true;
    }

    public void Stop()
    {
        _isRunning = false;
        _callback = null;
    }

    public void SimulateBufferCycle(float frequency = 440.0f)
    {
        if (!_isRunning || _callback == null)
            throw new InvalidOperationException("Stream is not running.");
        ...
        _callback.Invoke(span, frameCount, channels);
        Interlocked.Add(ref _totalFramesProcessed, frameCount);
        Interlocked.Increment(ref _callbackCount);
    }
====
>>>> PROPOSED (THREAD-SAFE WITH LOCAL CAPTURE & SYNCHRONIZATION LOCK)
    private readonly object _syncLock = new();

    public void Start(AudioCallback callback)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(callback);

        lock (_syncLock)
        {
            if (_isRunning)
                throw new InvalidOperationException("Stream is already running.");

            _callback = callback;
            _isRunning = true;
        }
    }

    public void Stop()
    {
        lock (_syncLock)
        {
            _isRunning = false;
            _callback = null;
        }
    }

    public void SimulateBufferCycle(float frequency = 440.0f)
    {
        lock (_syncLock)
        {
            var cb = _callback;
            if (!_isRunning || cb == null)
                throw new InvalidOperationException("Stream is not running.");

            int channels = _config.TargetChannels;
            int frameCount = _actualBufferFrameSize;
            Span<float> span = _buffer.AsSpan(0, frameCount * channels);

            if (_device.IsCapture)
            {
                double phaseIncrement = 2.0 * Math.PI * frequency / _config.TargetSampleRate;
                int idx = 0;
                for (int f = 0; f < frameCount; f++)
                {
                    float sample = (float)Math.Sin(_phase);
                    _phase += phaseIncrement;
                    if (_phase > 2.0 * Math.PI) _phase -= 2.0 * Math.PI;

                    for (int c = 0; c < channels; c++)
                    {
                        span[idx++] = sample;
                    }
                }
            }
            else
            {
                span.Clear();
            }

            if (cb != null)
            {
                cb.Invoke(span, frameCount, channels);
            }

            Interlocked.Add(ref _totalFramesProcessed, frameCount);
            Interlocked.Increment(ref _callbackCount);
        }
    }
<<<<
```

#### Complete Proposed Implementation: `src/NodeAudioRepeater.Core/Mocks/MockAudioStreamClient.cs`
```csharp
using System;
using System.Threading;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Mocks;

/// <summary>
/// Deterministic mock audio streaming client for automated unit and scenario tests.
/// Fully thread-safe under concurrent Start/Stop/SimulateBufferCycle execution.
/// </summary>
public sealed class MockAudioStreamClient : IAudioStreamClient
{
    private readonly AudioDeviceInfo _device;
    private readonly AudioStreamConfig _config;
    private readonly int _actualBufferFrameSize;
    private readonly float[] _buffer;
    private readonly object _syncLock = new();

    private AudioCallback? _callback;
    private volatile bool _isRunning;
    private bool _disposed;
    private long _totalFramesProcessed;
    private int _callbackCount;
    private double _phase;

    public AudioDeviceInfo Device => _device;
    public AudioStreamConfig Config => _config;
    public bool IsRunning => _isRunning;
    public int ActualBufferFrameSize => _actualBufferFrameSize;
    public double ActualLatencyMilliseconds => (double)_actualBufferFrameSize / _config.TargetSampleRate * 1000.0;
    public long TotalFramesProcessed => _totalFramesProcessed;
    public int CallbackCount => _callbackCount;

    public event EventHandler<Exception>? StreamErrorOccurred;
    public event EventHandler? DeviceInvalidated;

    public MockAudioStreamClient(
        AudioDeviceInfo device,
        AudioStreamConfig config,
        int? simulatedAlignedBufferSize = null)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _actualBufferFrameSize = simulatedAlignedBufferSize ?? config.BufferFrameSize;
        _buffer = new float[_actualBufferFrameSize * config.TargetChannels];
    }

    public void Start(AudioCallback callback)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(callback);

        lock (_syncLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_isRunning)
                throw new InvalidOperationException("Stream is already running.");

            _callback = callback;
            _isRunning = true;
        }
    }

    public void Stop()
    {
        lock (_syncLock)
        {
            _isRunning = false;
            _callback = null;
        }
    }

    /// <summary>
    /// Manually simulates a single buffer pump cycle for deterministic testing.
    /// Thread-safe against concurrent calls to Stop() and Start().
    /// </summary>
    public void SimulateBufferCycle(float frequency = 440.0f)
    {
        lock (_syncLock)
        {
            var cb = _callback;
            if (!_isRunning || cb == null)
                throw new InvalidOperationException("Stream is not running.");

            int channels = _config.TargetChannels;
            int frameCount = _actualBufferFrameSize;
            Span<float> span = _buffer.AsSpan(0, frameCount * channels);

            if (_device.IsCapture)
            {
                // Synthesize deterministic sine wave
                double phaseIncrement = 2.0 * Math.PI * frequency / _config.TargetSampleRate;
                int idx = 0;
                for (int f = 0; f < frameCount; f++)
                {
                    float sample = (float)Math.Sin(_phase);
                    _phase += phaseIncrement;
                    if (_phase > 2.0 * Math.PI) _phase -= 2.0 * Math.PI;

                    for (int c = 0; c < channels; c++)
                    {
                        span[idx++] = sample;
                    }
                }
            }
            else
            {
                span.Clear();
            }

            if (cb != null)
            {
                cb.Invoke(span, frameCount, channels);
            }

            Interlocked.Add(ref _totalFramesProcessed, frameCount);
            Interlocked.Increment(ref _callbackCount);
        }
    }

    /// <summary>
    /// Simulates hardware invalidation (e.g. unplug event or driver reset).
    /// </summary>
    public void SimulateDeviceInvalidation()
    {
        lock (_syncLock)
        {
            _isRunning = false;
            _callback = null;
        }
        DeviceInvalidated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Simulates an unhandled hardware or streaming error.
    /// </summary>
    public void SimulateStreamError(Exception ex)
    {
        lock (_syncLock)
        {
            _isRunning = false;
            _callback = null;
        }
        StreamErrorOccurred?.Invoke(this, ex);
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (!_disposed)
            {
                Stop();
                _disposed = true;
            }
        }
    }
}
```

---

### 4.2 Remediation Blueprint: `WasapiStreamClient.cs`

#### Key Structural Changes
1. **Added Lifecycle Lock**: `private readonly object _lifecycleLock = new();`
2. **Synchronized `Start()`**:
   - Double-checks `_disposed` and `_isRunning` inside `lock (_lifecycleLock)`.
   - Sets `_workerThread.SetApartmentState(ApartmentState.MTA);` strictly prior to `_workerThread.Start()`.
3. **Synchronized `Stop()`**:
   - Lock protects cleanup.
   - Safe early-return check: `if (!_isRunning && _audioClient == null && _workerThread == null) return;`.
   - Self-deadlock protection: checks `if (Thread.CurrentThread != _workerThread)` before calling `_workerThread.Join(1500)`.
   - Guaranteed disposal: nullifies and disposes `_audioClient` even if `_isRunning` was already set to `false` during device invalidation.
4. **Synchronized `Dispose()`**:
   - Calls `Stop()`, then cleans up wait handles without race conditions.
5. **Defensive Worker Loops (`RunCaptureLoop` / `RunRenderLoop`)**:
   - Catches `ObjectDisposedException` when evaluating `WaitHandle.WaitAny` to cleanly terminate upon disposal.
   - Render loop queries `_audioClient.IsExclusive`: writes full buffer `totalBufferFrames` in Exclusive Mode, and `totalBufferFrames - padding` in Shared Mode.

#### Complete Proposed Implementation: `src/NodeAudioRepeater.Engine/Wasapi/WasapiStreamClient.cs`
```csharp
using System;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Interop;

namespace NodeAudioRepeater.Engine.Wasapi;

/// <summary>
/// Production implementation of IAudioStreamClient managing real-time WASAPI capture and render,
/// dedicated MMCSS Pro Audio threading, event-driven loops, and automatic device invalidation recovery.
/// </summary>
public sealed class WasapiStreamClient : IAudioStreamClient
{
    private readonly MMDevice _mmDevice;
    private readonly AudioDeviceInfo _device;
    private readonly AudioStreamConfig _config;
    private readonly AudioFormat _streamFormat;
    private readonly object _lifecycleLock = new();

    private WasapiAudioClient? _audioClient;
    private Thread? _workerThread;
    private AudioCallback? _callback;

    private readonly AutoResetEvent _bufferReadyEvent = new(false);
    private readonly ManualResetEvent _stopEvent = new(false);
    private readonly WaitHandle[] _waitHandles;

    private float[]? _conversionBuffer;
    private volatile bool _isRunning;
    private bool _disposed;

    public AudioDeviceInfo Device => _device;
    public AudioStreamConfig Config => _config;
    public bool IsRunning => _isRunning;
    public int ActualBufferFrameSize => _audioClient?.BufferSize ?? _config.BufferFrameSize;
    public double ActualLatencyMilliseconds => (double)ActualBufferFrameSize / _streamFormat.SampleRate * 1000.0;

    public event EventHandler<Exception>? StreamErrorOccurred;
    public event EventHandler? DeviceInvalidated;

    public WasapiStreamClient(MMDevice mmDevice, AudioDeviceInfo device, AudioStreamConfig config)
    {
        _mmDevice = mmDevice ?? throw new ArgumentNullException(nameof(mmDevice));
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _streamFormat = config.TargetFormat;

        _waitHandles = new WaitHandle[] { _bufferReadyEvent, _stopEvent };
    }

    public void Start(AudioCallback callback)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(callback);

        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_isRunning)
                throw new InvalidOperationException("Audio stream is already running.");

            _callback = callback;
            _stopEvent.Reset();
            _bufferReadyEvent.Reset();

            WaveFormat waveFormat = ConvertToWaveFormat(_streamFormat);
            _audioClient = new WasapiAudioClient(_mmDevice);
            _audioClient.Initialize(_config, _bufferReadyEvent.SafeWaitHandle.DangerousGetHandle(), waveFormat);

            // Pre-allocate conversion buffer for worst-case buffer frame count
            int maxFrames = Math.Max(_audioClient.BufferSize, _config.BufferFrameSize) * 2;
            _conversionBuffer = new float[maxFrames * _streamFormat.Channels];

            _isRunning = true;
            string threadName = $"WASAPI-{(_device.IsCapture ? "Cap" : "Rnd")}-{_device.Name}";
            _workerThread = new Thread(_device.IsCapture ? RunCaptureLoop : RunRenderLoop)
            {
                Name = threadName,
                IsBackground = true,
                Priority = ThreadPriority.Highest
            };
            _workerThread.SetApartmentState(ApartmentState.MTA);
            _workerThread.Start();
        }
    }

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            if (!_isRunning && _audioClient == null && _workerThread == null)
                return;

            _isRunning = false;

            try
            {
                if (!_disposed)
                {
                    _stopEvent.Set();
                }
            }
            catch (ObjectDisposedException) { }

            if (_workerThread != null && _workerThread.IsAlive)
            {
                if (Thread.CurrentThread != _workerThread)
                {
                    if (!_workerThread.Join(1500))
                    {
                        // Thread did not terminate within timeout
                    }
                }
                _workerThread = null;
            }

            try { _audioClient?.Stop(); } catch { }
            try { _audioClient?.Dispose(); } catch { }
            _audioClient = null;
        }
    }

    private void RunCaptureLoop()
    {
        IntPtr mmcssHandle = IntPtr.Zero;
        if (_config.EnableMmcss)
        {
            int taskIndex = 0;
            mmcssHandle = NativeMethods.AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvSetMmThreadPriority(mmcssHandle, AvrtPriority.High);
            }
        }

        try
        {
            var audioClient = _audioClient;
            if (audioClient == null) return;
            var captureClient = audioClient.AudioCaptureClient;
            audioClient.Start();

            while (_isRunning)
            {
                int waitResult;
                try
                {
                    waitResult = WaitHandle.WaitAny(_waitHandles, 500);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (waitResult == 1) break; // Stop signaled
                if (waitResult == WaitHandle.WaitTimeout) continue; // Timeout: protect against driver freeze

                while (_isRunning)
                {
                    int packetSize = captureClient.GetNextPacketSize();
                    if (packetSize <= 0) break;

                    IntPtr pData = captureClient.GetBuffer(
                        out int numFramesRead,
                        out AudioClientBufferFlags bufferFlags,
                        out _,
                        out _);

                    if (numFramesRead == 0) break;

                    try
                    {
                        bool isSilent = (bufferFlags & AudioClientBufferFlags.Silent) != 0;
                        Span<float> span = _conversionBuffer.AsSpan(0, numFramesRead * _streamFormat.Channels);

                        if (isSilent)
                        {
                            span.Clear();
                        }
                        else
                        {
                            BufferConverter.ConvertToFloat32(
                                pData,
                                span,
                                numFramesRead,
                                _streamFormat.Channels,
                                _streamFormat.BitDepth,
                                _streamFormat.Encoding);
                        }

                        _callback?.Invoke(span, numFramesRead, _streamFormat.Channels);
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(numFramesRead);
                    }
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // Clean exit if disposed during stream wait
        }
        catch (COMException ex) when (WasapiAudioClient.IsDeviceInvalidated(ex.HResult))
        {
            _isRunning = false;
            DeviceInvalidated?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _isRunning = false;
            StreamErrorOccurred?.Invoke(this, ex);
        }
        finally
        {
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvRevertMmThreadCharacteristics(mmcssHandle);
            }
        }
    }

    private void RunRenderLoop()
    {
        IntPtr mmcssHandle = IntPtr.Zero;
        if (_config.EnableMmcss)
        {
            int taskIndex = 0;
            mmcssHandle = NativeMethods.AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvSetMmThreadPriority(mmcssHandle, AvrtPriority.High);
            }
        }

        try
        {
            var audioClient = _audioClient;
            if (audioClient == null) return;
            var renderClient = audioClient.AudioRenderClient;
            int totalBufferFrames = audioClient.BufferSize;
            int channels = _streamFormat.Channels;

            // Pre-fill initial silence before Start() to prevent immediate startup underrun in Exclusive Mode
            IntPtr initialBuffer = renderClient.GetBuffer(totalBufferFrames);
            unsafe
            {
                int byteCount = totalBufferFrames * _streamFormat.BytesPerFrame;
                new Span<byte>((void*)initialBuffer, byteCount).Clear();
            }
            renderClient.ReleaseBuffer(totalBufferFrames, AudioClientBufferFlags.Silent);

            audioClient.Start();

            while (_isRunning)
            {
                int waitResult;
                try
                {
                    waitResult = WaitHandle.WaitAny(_waitHandles, 500);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (waitResult == 1) break; // Stop signaled
                if (waitResult == WaitHandle.WaitTimeout) continue;

                int framesToWrite;
                if (audioClient.IsExclusive)
                {
                    framesToWrite = totalBufferFrames;
                }
                else
                {
                    int padding = audioClient.CurrentPadding;
                    framesToWrite = totalBufferFrames - padding;
                }

                if (framesToWrite <= 0) continue;

                IntPtr pDst = renderClient.GetBuffer(framesToWrite);
                AudioClientBufferFlags flags = AudioClientBufferFlags.None;

                try
                {
                    Span<float> span = _conversionBuffer.AsSpan(0, framesToWrite * channels);
                    span.Clear();

                    _callback?.Invoke(span, framesToWrite, channels);

                    BufferConverter.ConvertFromFloat32(
                        span,
                        pDst,
                        framesToWrite,
                        channels,
                        _streamFormat.BitDepth,
                        _streamFormat.Encoding);
                }
                catch
                {
                    flags = AudioClientBufferFlags.Silent;
                    throw;
                }
                finally
                {
                    renderClient.ReleaseBuffer(framesToWrite, flags);
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // Clean exit if disposed during stream wait
        }
        catch (COMException ex) when (WasapiAudioClient.IsDeviceInvalidated(ex.HResult))
        {
            _isRunning = false;
            DeviceInvalidated?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _isRunning = false;
            StreamErrorOccurred?.Invoke(this, ex);
        }
        finally
        {
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvRevertMmThreadCharacteristics(mmcssHandle);
            }
        }
    }

    private static WaveFormat ConvertToWaveFormat(AudioFormat format)
    {
        if (format.IsFloat)
        {
            return WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels);
        }

        return new WaveFormat(format.SampleRate, format.BitDepth, format.Channels);
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (!_disposed)
            {
                Stop();
                try { _bufferReadyEvent.Dispose(); } catch { }
                try { _stopEvent.Dispose(); } catch { }
                _disposed = true;
            }
        }
    }
}
```

---

## 5. Verification Method

### 5.1 New Regression Test Design

To prove that the concurrency vulnerability in `MockAudioStreamClient` is permanently resolved, the following adversarial test in `Milestone1ChallengerStressTests.cs` must assert `Assert.Empty(capturedNullRefs)`:

```csharp
[Fact]
[Trait("Category", "Challenger")]
public async Task MockAudioStreamClient_SimulateBufferCycle_RaceWithStop_ZeroNullReferenceExceptions()
{
    var device = new AudioDeviceInfo("mock-race-fixed", "Mock Race Fixed", AudioDeviceFlow.Capture, AudioFormat.Canonical(), true);
    var config = AudioStreamConfig.UltraLowLatency(48000, 2, 64);
    using var client = new MockAudioStreamClient(device, config);

    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
    var capturedNullRefs = new ConcurrentBag<NullReferenceException>();
    int pumpCycles = 0;

    var startStopTask = Task.Run(() =>
    {
        while (!cts.Token.IsCancellationRequested)
        {
            try
            {
                client.Start((_, _, _) => { });
                Thread.SpinWait(50);
                client.Stop();
            }
            catch (InvalidOperationException) { }
        }
    });

    var pumpTask = Task.Run(() =>
    {
        while (!cts.Token.IsCancellationRequested)
        {
            try
            {
                client.SimulateBufferCycle();
                Interlocked.Increment(ref pumpCycles);
            }
            catch (InvalidOperationException) { }
            catch (NullReferenceException nre)
            {
                capturedNullRefs.Add(nre);
            }
        }
    });

    await Task.WhenAll(startStopTask, pumpTask);
    client.Stop();

    // Verification assertion: Exactly 0 NullReferenceExceptions allowed
    Assert.Empty(capturedNullRefs);
    Assert.True(pumpCycles > 0, $"Expected successful pump cycles, got {pumpCycles}");
    Assert.False(client.IsRunning);
}
```

### 5.2 Verification Commands

1. **Build Solution with Warnings as Errors**:
   ```powershell
   dotnet build NodeAudioRepeater.sln -c Release --warnaserror
   ```
   *Expected*: Build succeeds with 0 warnings and 0 errors.

2. **Execute Full Adversarial & Feature Test Suite**:
   ```powershell
   dotnet test NodeAudioRepeater.sln -c Release --verbosity normal
   ```
   *Expected*: 100% pass rate across all unit and stress tests.

3. **Verify MTA Apartment State via Reflection / Diagnostics**:
   In a unit test targeting `WasapiStreamClient`:
   ```csharp
   var workerField = typeof(WasapiStreamClient).GetField("_workerThread", BindingFlags.NonPublic | BindingFlags.Instance);
   var thread = (Thread?)workerField?.GetValue(client);
   Assert.NotNull(thread);
   Assert.Equal(ApartmentState.MTA, thread.GetApartmentState());
   ```
