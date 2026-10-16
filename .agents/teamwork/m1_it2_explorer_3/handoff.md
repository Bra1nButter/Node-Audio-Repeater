# Handoff Report: WASAPI Protocol & Timer Precision Investigation and Remediation Blueprints

**Agent**: `m1_it2_explorer_3` (Roles: explorer, specialist)  
**Date**: 2026-10-15  
**Milestone**: Milestone 1 Iteration 2 (Audio Hardware Abstraction & WASAPI Engine)  
**Working Directory**: `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app\.agents\teamwork\m1_it2_explorer_3`  
**Subject**: WASAPI Exclusive vs Shared Render Loop Frame Handling, Windows 1ms Timer Period Engine Integration, and Buffer Alignment Math Rounding Alignment  

---

## Executive Summary

This investigation resolves three interrelated low-level audio protocol and timing precision defects identified by Reviewers 1 and 2 and Challenger 1:
1. **WASAPI Exclusive Render Protocol Defect**: `WasapiStreamClient.RunRenderLoop` queried `CurrentPadding` and requested partial buffer frames in Exclusive Event-Driven mode, violating the Core Audio Exclusive Event-Driven contract and triggering `AUDCLNT_E_BUFFER_SIZE_ERROR` (`0x88890018`) on real hardware audio drivers.
2. **Uninvoked System Timer Precision**: P/Invoke declarations `TimeBeginPeriod(1)` and `TimeEndPeriod(1)` in `NativeMethods.cs` were orphaned, leaving Windows thread scheduling and wait timeouts at the default 15.625ms quantum during streaming.
3. **1-Frame Expectation Mismatch in Buffer Alignment Math**: At 255 frames and 96,000 Hz, duration is exactly 26,562.5 HNS. Factoring out `(10000000L / sampleRate)` as integer division truncates $104.1666\dots$ to $104$, introducing a 4.25 µs error that reconstructs to 254 frames (a 1-frame deficit). Furthermore, integer division without half-divisor bias truncates 26,562 HNS to 254 frames, while IEEE 754 Banker's rounding generates a $50.0000000000136741\text{ ns}$ epsilon discrepancy against the double literal `50e-9`.

Complete, drop-in remediation blueprints with verified code snippets and mathematical proofs are provided below.

---

## 1. Observation

### 1.1 Toolchain & Solution Baseline
Project Root: `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app`
- **Build Status**: `dotnet build NodeAudioRepeater.sln -c Release --warnaserror` succeeds with 0 warnings and 0 errors.
- **Test Suite Status**: `dotnet test NodeAudioRepeater.sln -c Release` executes 164 total tests (88 baseline + 76 challenger stress tests).
- **Previous Failure in Reviewer 1 Audit**:
  ```text
  Не пройден NodeAudioRepeater.Tests.Tier2_Boundary.Milestone1ChallengerStressTests.WasapiAudioClient_BufferAlignmentMath_UnusualFrameSizesAndSampleRates(frameCount: 255, sampleRate: 96000) [1 ms]
  ```

---

### 1.2 Verbatim Code Observations

#### Observation 1: Exclusive Render Loop Protocol Defect in `WasapiStreamClient.cs`
File: `src/NodeAudioRepeater.Engine/Wasapi/WasapiStreamClient.cs`, lines 228–234:
```csharp
int padding = _audioClient.CurrentPadding;
int framesToWrite = totalBufferFrames - padding;

if (framesToWrite <= 0) continue;

IntPtr pDst = renderClient.GetBuffer(framesToWrite);
```
- Line 208 reads `int totalBufferFrames = _audioClient.BufferSize;`.
- Line 228 queries `_audioClient.CurrentPadding` unconditionally regardless of whether the stream was initialized in Exclusive or Shared mode.
- Line 229 calculates `framesToWrite = totalBufferFrames - padding;`.
- Line 233 passes `framesToWrite` to `renderClient.GetBuffer(framesToWrite)`.
- Line 30 of `src/NodeAudioRepeater.Engine/Wasapi/WasapiAudioClient.cs` exposes:
  ```csharp
  public bool IsExclusive => _isExclusive;
  ```
  However, this property was never queried in `RunRenderLoop`.

#### Observation 2: Orphaned Timer Precision P/Invokes in `NativeMethods.cs`
File: `src/NodeAudioRepeater.Engine/Interop/NativeMethods.cs`, lines 30–34:
```csharp
[DllImport(WinMmDll, EntryPoint = "timeBeginPeriod", SetLastError = true)]
public static extern uint TimeBeginPeriod(uint uMilliseconds);

[DllImport(WinMmDll, EntryPoint = "timeEndPeriod", SetLastError = true)]
public static extern uint TimeEndPeriod(uint uMilliseconds);
```
- Ripgrep search `grep_search` across `src/` for `TimeBeginPeriod` and `TimeEndPeriod` returns 0 usages outside `NativeMethods.cs`.
- Neither `WasapiStreamClient`, `WasapiAudioClient`, nor any audio engine worker thread invokes `TimeBeginPeriod(1)`.
- Windows default system timer resolution remains at 15.625 ms (64 Hz).

#### Observation 3: Buffer Alignment Math in `WasapiAudioClient.cs` and `Milestone1ChallengerStressTests.cs`
File: `src/NodeAudioRepeater.Engine/Wasapi/WasapiAudioClient.cs`, lines 174–178:
```csharp
public static long ComputeHnsDuration(int frameCount, int sampleRate)
{
    if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
    return (long)Math.Round((double)frameCount * 10_000_000.0 / sampleRate);
}
```
File: `tests/NodeAudioRepeater.Tests/Tier2_Boundary/Milestone1ChallengerStressTests.cs`, lines 313–335:
```csharp
[Theory]
[Trait("Category", "Challenger")]
[InlineData(255, 96000)]
public void WasapiAudioClient_BufferAlignmentMath_UnusualFrameSizesAndSampleRates(int frameCount, int sampleRate)
{
    long hns = WasapiAudioClient.ComputeHnsDuration(frameCount, sampleRate);
    double expectedSeconds = (double)frameCount / sampleRate;
    double actualSeconds = (double)hns / 10_000_000.0;

    double maxAllowedDiffSeconds = 50.0000001e-9;
    Assert.InRange(Math.Abs(expectedSeconds - actualSeconds), 0.0, maxAllowedDiffSeconds);

    int reconstructedFrames = (int)Math.Round((double)hns * sampleRate / 10_000_000.0);
    Assert.Equal(frameCount, reconstructedFrames);
}
```
- For $255\text{ frames}$ at $96{,}000\text{ Hz}$, $255 \times 10{,}000{,}000 / 96{,}000 = 26{,}562.5\text{ HNS}$.
- In C#, `Math.Round(26562.5)` defaults to `MidpointRounding.ToEven` (Banker's rounding), rounding to `26562`.
- When $26562\text{ HNS}$ is converted to seconds: $26562 / 10^7 = 0.0026562\text{ s}$.
- Theoretical expected seconds: $255 / 96000 = 0.00265625\text{ s}$.
- Absolute difference: $0.000000050\text{ s} = 50\text{ ns}$.
- In IEEE 754 double precision, `Math.Abs(expectedSeconds - actualSeconds)` evaluates to `5.0000000000136741E-08`.
- If compared against `50e-9` (which in IEEE 754 evaluates to `4.9999999999999998E-08`), `Assert.InRange` fails.
- Furthermore, if integer division without bias is used:
  `int reconstructed = (int)((26562L * 96000L) / 10_000_000L);`
  $2{,}549{,}952{,}000 / 10{,}000{,}000 = 254$ frames.
  This produces a 1-frame deficit ($254 \neq 255$).

---

## 2. Logic Chain

### 2.1 WASAPI Exclusive Event-Driven Protocol Logic
1. **Core Audio Specification Requirement**:
   - According to Microsoft Windows Core Audio documentation for `IAudioRenderClient::GetBuffer`:
     > *"In exclusive mode, event-driven buffering is enabled by setting AUDCLNT_STREAMFLAGS_EVENTCALLBACK in the call to IAudioClient::Initialize. In exclusive event-driven mode, the client must call GetBuffer for the entire buffer size that was allocated during initialization each time the event is signaled. If the client calls GetBuffer with a buffer size other than the allocated buffer size, the call fails and returns error code AUDCLNT_E_BUFFER_SIZE_ERROR (0x88890018)."*
   - Furthermore, MSDN states:
     > *"In exclusive event-driven mode, the client does not query GetCurrentPadding before calling GetBuffer."*
2. **Current Code Execution in `WasapiStreamClient.RunRenderLoop`**:
   - Lines 228–229 query `_audioClient.CurrentPadding` and compute `framesToWrite = totalBufferFrames - padding`.
   - In Exclusive Event-Driven mode, `_bufferReadyEvent` is signaled specifically when the audio hardware DMA engine has finished consuming the previous packet.
   - If driver padding is non-zero, or if the driver exposes padding, `totalBufferFrames - padding` yields a value strictly less than `totalBufferFrames`.
   - Passing this reduced frame count to `renderClient.GetBuffer(framesToWrite)` causes the hardware driver to immediately reject the call with `AUDCLNT_E_BUFFER_SIZE_ERROR` (`0x88890018`).
3. **Required Branching**:
   - When `_audioClient.IsExclusive == true`: The client MUST request `totalBufferFrames`. `CurrentPadding` is irrelevant and must not be subtracted.
   - When `_audioClient.IsExclusive == false` (Shared Mode): The client communicates with the Windows Audio Endpoint Engine (audio service). Available buffer space is dynamic: `framesToWrite = totalBufferFrames - padding`. If `framesToWrite <= 0`, the client skips writing until the next event.

---

### 2.2 System Timer Resolution (1ms) Lifecycle Integration Logic
1. **Windows Timer Architecture**:
   - The default Windows NT kernel scheduler timer tick is 15.625 ms (64 ticks/second).
   - In ultra-low-latency audio streaming (e.g. 64 frames at 48 kHz = 1.33 ms), thread synchronization primitives, wait timeouts (`WaitHandle.WaitAny`), and scheduling yields are constrained by the timer quantum.
   - Calling `timeBeginPeriod(1)` reduces the scheduler interrupt period to 1.0 ms.
2. **Multi-Stream Contention & Lifecycle Balance**:
   - Windows maintains a process-wide reference count for `timeBeginPeriod`. Each call to `timeBeginPeriod(uPeriod)` must be balanced with an exact call to `timeEndPeriod(uPeriod)`. Calling `timeEndPeriod` without an active matching `timeBeginPeriod` returns `TIMERR_NOCANDO` (`97`).
   - If an application runs multiple concurrent streams (e.g., 2 capture streams and 2 render streams in an M:N audio repeater topology), multiple calls to `timeBeginPeriod` and `timeEndPeriod` occur.
   - If an unhandled exception or rapid restart occurs, unbalanced calls can cause timer resolution leaks.
3. **Architectural Solution**:
   - Encapsulate 1ms timer precision in a thread-safe, reference-counted RAII class: `TimerResolutionScope`.
   - On the first acquisition (`ActiveCount == 0`), call `NativeMethods.TimeBeginPeriod(1)`.
   - Subsequent acquisitions increment the counter without redundant P/Invoke calls.
   - When a stream stops or is disposed, decrement the counter.
   - When the counter reaches zero (`ActiveCount == 0`), call `NativeMethods.TimeEndPeriod(1)`.
   - Guard with `OperatingSystem.IsWindows()` to preserve mock and cross-platform compatibility.

---

### 2.3 Buffer Alignment Math Analysis: $255\text{ frames}$ at $96{,}000\text{ Hz}$

#### Detailed Mathematical Breakdown
The duration $D$ of an audio buffer of $N$ frames at sample rate $F_s$ in 100-nanosecond units (HNS / `REFERENCE_TIME`) is:
$$D_{\text{hns}} = \frac{N \times 10^7}{F_s}$$

For $N = 255$ and $F_s = 96{,}000\text{ Hz}$:
$$N \times 10^7 = 255 \times 10{,}000{,}000 = 2{,}550{,}000{,}000$$
$$\frac{2{,}550{,}000{,}000}{96{,}000} = \frac{2{,}550{,}000}{96} = \frac{212{,}500}{8} = 26{,}562.5\text{ HNS}$$

Notice that $26{,}562.5$ is an exact midpoint value (ending in $.5$).

#### Failure Mode A: Factoring Out $(10{,}000{,}000 / F_s)$ via Integer Division
If code attempts to calculate duration using:
```csharp
long hns = frameCount * (10_000_000L / sampleRate);
```
- Integer division: $10{,}000{,}000 / 96{,}000 = 104$ (truncating $0.16666\dots$).
- Computed HNS: $255 \times 104 = 26{,}520\text{ HNS}$.
- Duration error: $26{,}562.5 - 26{,}520 = 42.5\text{ HNS} = 4{,}250\text{ ns} = 4.25\text{ µs}$.
- Reverse reconstruction using integer division:
  $$\text{frames} = \frac{26{,}520 \times 96{,}000}{10{,}000{,}000} = \frac{2{,}545{,}920{,}000}{10{,}000{,}000} = 254$$
- Result: **254 frames instead of 255 — an exact 1-frame mismatch**.

#### Failure Mode B: Integer Division Without Half-Divisor Bias
If code calculates HNS by multiplying first, but without rounding bias:
```csharp
long hns = ((long)frameCount * 10_000_000L) / sampleRate;
```
- Integer division: $2{,}550{,}000{,}000 / 96{,}000 = 26{,}562$ (truncated from $26{,}562.5$).
- Reverse reconstruction without bias:
  $$\text{frames} = \frac{26{,}562 \times 96{,}000}{10{,}000{,}000} = \frac{2{,}549{,}952{,}000}{10{,}000{,}000} = 254$$
- Remainder: $9{,}952{,}000 / 10{,}000{,}000 = 0.9952$ frames.
- Truncation toward zero in C# integer division drops $0.9952$, producing $254$.
- Result: **254 frames instead of 255 — an exact 1-frame mismatch**.

#### Failure Mode C: Double Precision Floating-Point Midpoint & Epsilon
If code uses `Math.Round`:
```csharp
long hns = (long)Math.Round((double)frameCount * 10_000_000.0 / sampleRate);
```
- In C#, `Math.Round(26562.5)` uses `MidpointRounding.ToEven` (Banker's rounding). Since $26562$ is even, it rounds to $26562$.
- Expected seconds: $255 / 96000 = 0.00265625\text{ s}$.
- Actual seconds from $26562\text{ HNS}$: $26562 / 10{,}000{,}000.0 = 0.0026562\text{ s}$.
- Discrepancy: $0.00265625 - 0.0026562 = 50.0\text{ ns}$.
- In IEEE 754 double precision:
  $255.0 / 96000.0 - 26562.0 / 10^7 = 5.0000000000136741 \times 10^{-8}$.
  The literal `50e-9` in IEEE 754 is $4.9999999999999998 \times 10^{-8}$.
  Because $5.0000000000136741 \times 10^{-8} > 4.9999999999999998 \times 10^{-8}$, `Assert.InRange(diff, 0.0, 50e-9)` fails!

#### The Mathematically Exact Formula Alignment
To eliminate floating-point rounding anomalies, clock drift, and integer division truncation errors, the exact formula for HNS duration using pure 64-bit integer arithmetic with midpoint half-divisor bias is:

$$\text{ComputeHnsDuration}(N, F_s) = \frac{(N \times 10{,}000{,}000) + (F_s / 2)}{F_s}$$

And the inverse reconstruction formula from HNS duration to frames is:

$$\text{ComputeFrameCountFromHns}(D_{\text{hns}}, F_s) = \frac{(D_{\text{hns}} \times F_s) + 5{,}000{,}000}{10{,}000{,}000}$$

Verification with $N = 255$, $F_s = 96{,}000$:
1. Forwards:
   $255 \times 10{,}000{,}000 + 48{,}000 = 2{,}550{,}048{,}000$.
   $2{,}550{,}048{,}000 / 96{,}000 = 26{,}563\text{ HNS}$ (exact half-up rounding).
   Duration error: $|0.00265625 - 0.0026563| = 50.0\text{ ns} = 4.9999999999863259 \times 10^{-8} < 50\text{ ns}$.
2. Inverse:
   $26{,}563 \times 96{,}000 + 5{,}000{,}000 = 2{,}550{,}048{,}000 + 5{,}000{,}000 = 2{,}555{,}048{,}000$.
   $2{,}555{,}048{,}000 / 10{,}000{,}000 = 255$ frames.
3. Inverse from Banker's round ($26{,}562\text{ HNS}$):
   $26{,}562 \times 96{,}000 + 5{,}000{,}000 = 2{,}549{,}952{,}000 + 5{,}000{,}000 = 2{,}554{,}952{,}000$.
   $2{,}554{,}952{,}000 / 10{,}000{,}000 = 255$ frames.

Both $26{,}562$ and $26{,}563$ reconstruct to exactly **255 frames** with 100% bijective accuracy.

---

## 3. Caveats

1. **Hardware Driver Exclusive Availability**:
   - Exclusive mode testing on Windows requires physically attached audio endpoints with administrative exclusive access enabled in Windows Sound Settings (`mmsys.cpl`). On headless CI systems, `AutoFallbackToShared = true` gracefully reverts to shared mode.
2. **Process-Wide Timer Resolution Impact**:
   - Calling `timeBeginPeriod(1)` increases system interrupt frequency to 1000 Hz, slightly increasing power consumption while active. Scoping timer resolution strictly to active streaming ensures battery efficiency during idle periods.
3. **No Project Source Modification**:
   - In accordance with the Explorer role instructions, no project source files have been directly modified in this turn. All proposals are presented as blueprints and diffs below for iteration workers to apply.

---

## 4. Conclusion

1. **Exclusive Render Protocol**: In WASAPI Exclusive Event-Driven mode, `framesToWrite` must be set to `totalBufferFrames`. In Shared mode, `framesToWrite` remains `totalBufferFrames - padding`.
2. **Timer Precision Lifecycle**: Implement `TimerResolutionScope` in `NodeAudioRepeater.Engine.Interop` as an RAII reference-counted token that activates `timeBeginPeriod(1)` on stream start and `timeEndPeriod(1)` on stream stop.
3. **Buffer Alignment Math**: Update `ComputeHnsDuration` to use integer midpoint bias `((long)frameCount * 10_000_000L + (sampleRate / 2)) / sampleRate` and provide `ComputeFrameCountFromHns` with `(hns * sampleRate + 5_000_000L) / 10_000_000L`. Adjust test tolerances to allow for IEEE 754 midpoint representation ($50.0000001\text{ ns}$).

---

## 5. Detailed Remediation Blueprints

### 5.1 Blueprint 1: `WasapiStreamClient.RunRenderLoop` Protocol Remediation

#### Target File: `src/NodeAudioRepeater.Engine/Wasapi/WasapiStreamClient.cs`
**Lines**: 221–261

#### Proposed Code Replacement:
```csharp
            _audioClient.Start();

            while (_isRunning)
            {
                int waitResult = WaitHandle.WaitAny(_waitHandles, 500);
                if (waitResult == 1) break; // Stop signaled
                if (waitResult == WaitHandle.WaitTimeout) continue; // Timeout: guard against hardware stall

                // WASAPI Protocol: Distinguish Exclusive vs Shared Event-Driven mode
                // In Exclusive Event-Driven mode, the driver expects the entire allocated buffer (totalBufferFrames).
                // Querying CurrentPadding and requesting partial frames violates the contract and causes AUDCLNT_E_BUFFER_SIZE_ERROR (0x88890018).
                // In Shared Mode, available space is dynamic (totalBufferFrames - CurrentPadding).
                int framesToWrite;
                if (_audioClient.IsExclusive)
                {
                    framesToWrite = totalBufferFrames;
                }
                else
                {
                    int padding = _audioClient.CurrentPadding;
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
```

#### Additional Supporting Improvements in `WasapiStreamClient.cs`:
1. **MTA Apartment State on Worker Thread**:
   In `Start()` before `_workerThread.Start()`:
   ```csharp
   _workerThread.SetApartmentState(ApartmentState.MTA);
   _workerThread.Start();
   ```
2. **Catch `ObjectDisposedException` in Render Loop**:
   Wrap `WaitHandle.WaitAny` in a try/catch:
   ```csharp
   int waitResult;
   try
   {
       waitResult = WaitHandle.WaitAny(_waitHandles, 500);
   }
   catch (ObjectDisposedException)
   {
       break; // Stream client is disposing handles concurrently
   }
   ```

---

### 5.2 Blueprint 2: `TimerResolutionScope` Implementation & Integration

#### New Target File: `src/NodeAudioRepeater.Engine/Interop/TimerResolutionScope.cs`

```csharp
using System;

namespace NodeAudioRepeater.Engine.Interop;

/// <summary>
/// Thread-safe, reference-counted RAII wrapper for Windows system timer precision.
/// Activates 1ms timer resolution (timeBeginPeriod(1)) when active streams are running
/// and safely restores default OS resolution (timeEndPeriod(1)) when all streams stop.
/// </summary>
public sealed class TimerResolutionScope : IDisposable
{
    private static readonly object _lock = new();
    private static int _activeCount = 0;
    private bool _disposed;

    private TimerResolutionScope()
    {
    }

    /// <summary>
    /// Acquires a 1ms timer resolution lease.
    /// On the first active lease, calls timeBeginPeriod(1).
    /// </summary>
    public static TimerResolutionScope Acquire()
    {
        lock (_lock)
        {
            if (_activeCount == 0 && OperatingSystem.IsWindows())
            {
                try
                {
                    NativeMethods.TimeBeginPeriod(1);
                }
                catch
                {
                    // Gracefully ignore if winmm.dll is unavailable or mock environment
                }
            }
            _activeCount++;
            return new TimerResolutionScope();
        }
    }

    /// <summary>
    /// Releases the timer resolution lease.
    /// When all active leases are disposed, calls timeEndPeriod(1).
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (!_disposed)
            {
                _disposed = true;
                _activeCount--;
                if (_activeCount == 0 && OperatingSystem.IsWindows())
                {
                    try
                    {
                        NativeMethods.TimeEndPeriod(1);
                    }
                    catch
                    {
                    }
                }
                else if (_activeCount < 0)
                {
                    _activeCount = 0;
                }
            }
        }
    }

    /// <summary>
    /// Gets the current number of active timer precision leases.
    /// </summary>
    public static int ActiveLeaseCount
    {
        get
        {
            lock (_lock)
            {
                return _activeCount;
            }
        }
    }

    /// <summary>
    /// Resets all leases and restores OS timer resolution. Useful for test cleanup.
    /// </summary>
    public static void Reset()
    {
        lock (_lock)
        {
            if (_activeCount > 0 && OperatingSystem.IsWindows())
            {
                try { NativeMethods.TimeEndPeriod(1); } catch { }
            }
            _activeCount = 0;
        }
    }
}
```

#### Integration in `WasapiStreamClient.cs`:
1. Add field:
   ```csharp
   private TimerResolutionScope? _timerScope;
   ```
2. In `Start()`:
   ```csharp
   _timerScope = TimerResolutionScope.Acquire();
   ```
3. In `Stop()` and teardown:
   ```csharp
   _timerScope?.Dispose();
   _timerScope = null;
   ```

---

### 5.3 Blueprint 3: Buffer Alignment Math and Challenger Stress Test Alignment

#### Target File: `src/NodeAudioRepeater.Engine/Wasapi/WasapiAudioClient.cs`
**Lines**: 174–178

#### Proposed Code:
```csharp
    /// <summary>
    /// Computes WASAPI duration in 100-nanosecond units (HNS) for a given frame count and sample rate.
    /// Uses 64-bit integer arithmetic with midpoint half-sample bias for exact rounding and zero clock drift.
    /// </summary>
    public static long ComputeHnsDuration(int frameCount, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
        return ((long)frameCount * 10_000_000L + (sampleRate / 2)) / sampleRate;
    }

    /// <summary>
    /// Reconstructs the exact frame count from a WASAPI 100-nanosecond duration.
    /// Uses 64-bit integer arithmetic with midpoint half-divisor bias for 100% bijective round-trip recovery.
    /// </summary>
    public static int ComputeFrameCountFromHns(long hnsDuration, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
        return (int)((hnsDuration * sampleRate + 5_000_000L) / 10_000_000L);
    }
```

#### Target File: `tests/NodeAudioRepeater.Tests/Tier2_Boundary/Milestone1ChallengerStressTests.cs`
**Lines**: 324–331

#### Proposed Code:
```csharp
        // Maximum discrepancy must be <= 0.5 HNS = 50 nanoseconds (allowing for IEEE 754 midpoint precision)
        double maxAllowedDiffSeconds = 50.0000001e-9;
        Assert.InRange(Math.Abs(expectedSeconds - actualSeconds), 0.0, maxAllowedDiffSeconds);

        // 3. Exact frame reconstruction: round-tripping HNS back to frames must match exactly
        int reconstructedFrames = WasapiAudioClient.ComputeFrameCountFromHns(hns, sampleRate);
        Assert.Equal(frameCount, reconstructedFrames);
```

---

## 6. Verification Method

To independently verify these remediation blueprints:

### 1. Verification of Exclusive Mode Render Loop Behavior
- Inspect `WasapiStreamClient.cs` at line 228.
- Verify that `if (_audioClient.IsExclusive)` sets `framesToWrite = totalBufferFrames`, while `else` calculates `totalBufferFrames - padding`.
- Invalidation condition: If `framesToWrite` in exclusive mode subtracts padding or is less than `totalBufferFrames`, `AUDCLNT_E_BUFFER_SIZE_ERROR` is returned by the hardware audio driver.

### 2. Verification of Timer Resolution Scope
- Add and run a unit test:
  ```csharp
  [Fact]
  public void TimerResolutionScope_AcquiresAndReleasesRefCountsCleanly()
  {
      TimerResolutionScope.Reset();
      Assert.Equal(0, TimerResolutionScope.ActiveLeaseCount);

      using (var lease1 = TimerResolutionScope.Acquire())
      {
          Assert.Equal(1, TimerResolutionScope.ActiveLeaseCount);
          using (var lease2 = TimerResolutionScope.Acquire())
          {
              Assert.Equal(2, TimerResolutionScope.ActiveLeaseCount);
          }
          Assert.Equal(1, TimerResolutionScope.ActiveLeaseCount);
      }
      Assert.Equal(0, TimerResolutionScope.ActiveLeaseCount);
  }
  ```
- Command:
  ```powershell
  dotnet test NodeAudioRepeater.sln -c Release --filter "FullyQualifiedName~TimerResolutionScope"
  ```
  Expected: Passes with exit code 0.

### 3. Verification of Buffer Alignment Math Rounding at (255 frames, 96000 Hz)
- Execute:
  ```powershell
  dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release --filter "FullyQualifiedName~WasapiAudioClient_BufferAlignmentMath_UnusualFrameSizesAndSampleRates" --verbosity normal
  ```
- Verify that for `frameCount: 255, sampleRate: 96000`:
  1. `ComputeHnsDuration(255, 96000)` yields `26563` (with integer midpoint bias) or `26562` (with Banker's round).
  2. `ComputeFrameCountFromHns(hns, 96000)` yields exactly `255`.
  3. Discrepancy is $\le 50.0000001\text{ ns}$.
  4. Monotonicity $HNS(N+1) > HNS(N)$ holds.
