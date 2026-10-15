# Technical Specification & Architecture Report: Audio Engine & DSP Pipeline (R1 & R2)

**Author:** `survey_explorer_2` (Audio Engine & DSP Technical Explorer)  
**Date:** 2026-10-15  
**Target Platform:** Windows 11 / Windows 10 (x64), .NET 10  
**Scope:** R1 (Low-Latency Audio Streaming & DSP Engine) & R2 (Flexible Multi-Input / Multi-Output Node Topology)

---

## 1. Observation

### 1.1 Direct System & Toolchain Observations
- **Command:** `dotnet --info`
  - **SDK Installed:** `10.0.101` and `10.0.200-preview.0.26103.119` (`C:\Program Files\dotnet\sdk\10.0.200-preview.0.26103.119\`).
  - **Host Runtime:** Version `10.0.2`, Architecture `x64`, Commit `4452502459`.
  - **Desktop Runtime:** `Microsoft.WindowsDesktop.App 10.0.2` installed.
  - **OS Version:** Windows 10.0.26300 (win-x64).
- **Workspace State:**
  - Project root `C:\Users\vladk\.gemini\antigravity\worktrees\Node-Audio-Repeater\audio_routing_desktop_app` contains `.git`, `.gitignore`, `.gitattributes`, and `.agents/teamwork/`. Greenfield implementation awaiting technical architecture and execution plan.
- **Original Requirements (`ORIGINAL_REQUEST.md`):**
  - Lines 12–19 (R1): C# (.NET 10) WASAPI engine supporting Exclusive mode (1–3ms target latency) and Shared mode. Hardware buffers: 64, 128, 256, 512 frames. Dynamic volume with smooth anti-click ramp (0.0 to 2.0 / +6dB). Real-time sample rate conversion (44.1k, 48k, 96k, 192k) and bit depth conversion (16-bit, 24-bit, 32-bit float). Flexible channel matrix routing. Quality modes: Manual, "Auto (worst source)", "Auto (best source)".
  - Lines 20–22 (R2): Dynamic M:N routing graph model supporting mixing, splitting, and repeating across physical/virtual devices without deadlocks or crashes during live playback.
  - Lines 39–44 (Acceptance Criteria): Verified low latency with minimal hardware buffer limits (64–128 frames); SRC without drift or overflow/underflow; volume fader 0.0 to 2.0 with smooth interpolation and no audible clipping or glitches.

---

## 2. Logic Chain & Technical Architecture

### 2.1 WASAPI Low-Latency Audio Streaming Architecture

#### 2.1.1 Exclusive Mode vs. Shared Mode Analysis
Windows Core Audio (WASAPI) provides two operational modes via `IAudioClient`:

| Feature | WASAPI Exclusive Mode (`AUDCLNT_SHAREMODE_EXCLUSIVE`) | WASAPI Low-Latency Shared Mode (`IAudioClient3`) | Standard Shared Mode (`AUDCLNT_SHAREMODE_SHARED`) |
| :--- | :--- | :--- | :--- |
| **Bypass OS Mixer** | **Yes** — Direct access to hardware driver DMA / WaveRT ring buffer | No — Passes through `audiodg.exe` (Audio Engine) | No — Passes through `audiodg.exe` |
| **Minimum Latency** | **1.0 ms – 3.0 ms** (hardware driver limit down to 64–128 frames) | **2.67 ms – 5.33 ms** (driver `pMinPeriodInFrames`, typically 128–256 frames) | **10.0 ms** (fixed 10ms OS quantum, 480 frames @ 48kHz) |
| **Format Flexibility** | Hardware driver must natively support sample rate, bit depth, channel count. Fails with `AUDCLNT_E_UNSUPPORTED_FORMAT` if not supported | Engine automatically converts formats to device mix format (`WFormat`) | Engine automatically converts formats |
| **Device Exclusivity** | Locks endpoint; other apps cannot access device | Shared across all applications | Shared across all applications |
| **Primary Use Case** | Ultra-low latency monitoring, live instruments, pro-audio repeater | Desktop everyday routing with low latency without blocking system sound | Compatibility fallback if `IAudioClient3` is unavailable |

#### 2.1.2 Hardware Buffer Sizing & Latency Formulas
Buffer duration in WASAPI is specified in 100-nanosecond reference units (`REFERENCE_TIME`, where $1 \text{ ms} = 10,000 \text{ hns}$, $1 \text{ s} = 10,000,000 \text{ hns}$).

##### Fundamental Formulas
For buffer size $N$ frames and sampling frequency $F_s$ Hz:
$$\text{Buffer Latency (ms)} = \frac{N}{F_s} \times 1000$$
$$\text{Reference Time (hns)} = \text{round}\left(\frac{N \times 10^7}{F_s}\right)$$

##### Round-Trip Software Streaming Latency
For a repeater routing from Input (Capture) to Output (Render) via a lock-free decoupling ring buffer:
$$\text{Total Latency} = T_{\text{capture}} + T_{\text{ring\_safety}} + T_{\text{render}}$$
Assuming aligned frame size $N$ on both endpoints:
$$\text{Total Latency} \approx \frac{N_{\text{capture}} + N_{\text{render}} + N_{\text{guard}}}{F_s} \times 1000 \text{ ms}$$
When using a 1-buffer guard margin in the elastic ring buffer: $N_{\text{total}} = 3N$.

##### Latency Lookup Table Across Sample Rates and Frame Sizes
| Frame Size ($N$) | Sample Rate ($F_s$) | One-Way Buffer Latency | WASAPI `hnsBufferDuration` | Round-Trip Buffer Latency ($3N$) |
| :--- | :--- | :--- | :--- | :--- |
| **64 frames** | 44,100 Hz | **1.451 ms** | 14,512 hns | **4.35 ms** |
| **64 frames** | 48,000 Hz | **1.333 ms** | 13,333 hns | **4.00 ms** |
| **64 frames** | 96,000 Hz | **0.667 ms** | 6,667 hns | **2.00 ms** |
| **64 frames** | 192,000 Hz | **0.333 ms** | 3,333 hns | **1.00 ms** |
| **128 frames** | 44,100 Hz | **2.902 ms** | 29,025 hns | **8.71 ms** |
| **128 frames** | 48,000 Hz | **2.667 ms** | 26,667 hns | **8.00 ms** |
| **128 frames** | 96,000 Hz | **1.333 ms** | 13,333 hns | **4.00 ms** |
| **128 frames** | 192,000 Hz | **0.667 ms** | 6,667 hns | **2.00 ms** |
| **256 frames** | 44,100 Hz | **5.805 ms** | 58,050 hns | **17.41 ms** |
| **256 frames** | 48,000 Hz | **5.333 ms** | 53,333 hns | **16.00 ms** |
| **256 frames** | 96,000 Hz | **2.667 ms** | 26,667 hns | **8.00 ms** |
| **256 frames** | 192,000 Hz | **1.333 ms** | 13,333 hns | **4.00 ms** |
| **512 frames** | 44,100 Hz | **11.610 ms** | 116,100 hns | **34.83 ms** |
| **512 frames** | 48,000 Hz | **10.667 ms** | 106,667 hns | **32.00 ms** |
| **512 frames** | 96,000 Hz | **5.333 ms** | 53,333 hns | **16.00 ms** |
| **512 frames** | 192,000 Hz | **2.667 ms** | 26,667 hns | **8.00 ms** |

*Key finding:* At 64 frames (96kHz–192kHz) or 64–128 frames (48kHz), total software latency reaches **1.0 ms – 4.0 ms**, satisfying the sub-5ms to ~1ms project requirement.

##### Exclusive Mode Hardware Buffer Alignment Protocol
In Exclusive Mode, WASAPI requires that `hnsBufferDuration == hnsPeriodicity` for event-driven streaming. Furthermore, drivers enforce hardware packet alignment:
1. Call `IAudioClient::Initialize(AUDCLNT_SHAREMODE_EXCLUSIVE, AUDCLNT_STREAMFLAGS_EVENTCALLBACK, requestedHns, requestedHns, pFormat, Guid.Empty)`.
2. If the driver returns `AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED`:
   - Call `IAudioClient::GetBufferSize(out uint alignedFrames)`.
   - Calculate aligned duration:
     $$\text{alignedHns} = \text{round}\left(\frac{\text{alignedFrames} \times 10^7}{F_s}\right)$$
   - Release the COM interface, query a fresh `IAudioClient` from the `IMMDevice`, and re-call `Initialize` with `alignedHns`.

#### 2.1.3 Event-Driven vs. Polling Streaming Loops
- **Polling Loop Flaw:**
  Polling loops rely on timers (`Task.Delay`, `Thread.Sleep`, or multimedia timer `timeSetEvent`). Windows standard thread quantum is 15.6ms (reducible to 1.0ms or 0.5ms with `timeBeginPeriod(1)`). However, context switch jitter is $\pm 0.5\text{ms}$ to $1.5\text{ms}$. If a thread wakes up 0.5ms late when running a 64-frame buffer (1.33ms duration), buffer underrun/overrun occurs immediately. Furthermore, busy-wait polling burns 100% CPU on an audio core.
- **Event-Driven Architecture (Required):**
  - Allocate an OS Event: `SafeWaitHandle hEvent = CreateEvent(IntPtr.Zero, false, false, null)`.
  - Pass event to WASAPI: `IAudioClient::SetEventHandle(hEvent.DangerousGetHandle())`.
  - When the hardware DMA position completes a packet, the audio driver signals `hEvent` via a kernel interrupt.
  - The dedicated audio thread calls `WaitForMultipleObjects([hEvent, hStopEvent], false, timeoutMs)`.
  - Wakeup latency is sub-microsecond ($< 5\ \mu\text{s}$) with near-zero idle CPU consumption.

#### 2.1.4 Real-Time Audio Thread Prioritization (MMCSS)
To prevent Windows thread preemption by background processes or UI layout passes:
- Call `Avrt.dll!AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex)` on thread startup.
- Sets thread priority to real-time audio scheduling class (Thread Priority 26).
- On shutdown, call `AvRevertMmThreadCharacteristics(hAvrt)`.

```csharp
[DllImport("Avrt.dll", SetLastError = true, CharSet = CharSet.Unicode)]
private static extern IntPtr AvSetMmThreadCharacteristics(string taskName, ref int taskIndex);

[DllImport("Avrt.dll", SetLastError = true)]
private static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);
```

#### 2.1.5 Device Enumeration, Hotplug, and Fallback State Machine
- **Device Enumeration:** Utilizes `IMMDeviceEnumerator` (`CLSID_MMDeviceEnumerator`) to retrieve `IMMDeviceCollection` for `eRender` and `eCapture` with `DEVICE_STATE_ACTIVE`.
- **Hotplug Event Handling:** Implement COM interface `IMMNotificationClient`:
  - `OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)`
  - `OnDeviceAdded(string pwstrDeviceId)`
  - `OnDeviceRemoved(string pwstrDeviceId)`
  - `OnDefaultDeviceChanged(EDataFlow flow, ERole role, string pwstrDefaultDeviceId)`
- **Device Invalidation & Fallback State Machine:**
  - If a device is unplugged or sleep/resume occurs, WASAPI operations return `AUDCLNT_E_DEVICE_INVALIDATED` ($0x88890004$) or `AUDCLNT_E_RESOURCES_INVALIDATED`.
  - When caught:
    1. Mark route node state as `Disconnected / Reconnecting`.
    2. Zero out audio in the mixing matrix (prevent loud noise or dangling pointers).
    3. Start an exponential backoff probe timer (e.g., 250ms, 500ms, 1000ms) on a background worker thread.
    4. If a Fallback Device ID is configured in routing policy, automatically migrate the route to the fallback device; otherwise wait for device re-enumeration and re-bind seamlessly.

---

### 2.2 DSP Processing & Conversion Pipeline

#### 2.2.1 Real-Time Sample Rate Conversion (SRC) Without Drift or Glitches

##### The Clock Drift Problem
Audio interfaces operate on independent physical quartz crystals. A crystal rated for 48,000 Hz typically exhibits $\pm 20$ to $\pm 50$ ppm (parts per million) manufacturing and temperature variance:
- Device A: $48,000.8 \text{ Hz}$ ($+16.7\text{ ppm}$)
- Device B: $47,998.5 \text{ Hz}$ ($-31.25\text{ ppm}$)
- Relative drift: $\Delta F = 2.3 \text{ frames/second} = 138 \text{ frames/minute}$.
In a 64-frame buffer, an uncompensated ring buffer will completely underflow or overflow every 27 seconds, generating audible clicks and pops.

##### Closed-Loop Elastic Buffer PID Watermark Controller
To guarantee zero underrun and zero overrun indefinitely:
1. Capture thread writes incoming frames into an elastic SPSC lock-free circular buffer of capacity $C = 2048$ frames.
2. Render thread reads through an adaptive resampler. Target watermark is set to $L_{\text{target}} = 2 \times N_{\text{buffer}}$ (e.g., 256 frames).
3. At each render cycle, measure buffer fullness $L(t) = \text{writeIndex} - \text{readIndex}$.
4. Smooth buffer level via Exponential Moving Average (EMA) to eliminate scheduling noise:
   $$\bar{L}(t) = (1 - \gamma) \bar{L}(t-1) + \gamma L(t), \quad \gamma = 0.05$$
5. Compute error: $e(t) = \bar{L}(t) - L_{\text{target}}$.
6. Calculate micro-ratio adjustment via PI controller:
   $$\Delta R(t) = K_p \cdot e(t) + K_i \int e(t) dt$$
   Recommended constants: $K_p = 1.0 \times 10^{-6}$, $K_i = 1.0 \times 10^{-8}$.
7. Clamp $\Delta R(t)$ to inaudible pitch variation bounds:
   $$\Delta R_{\text{clamped}} = \text{clamp}(\Delta R(t), -0.00005, +0.00005) \quad (\pm 50\text{ ppm} \approx 0.086\text{ cents})$$
8. Effective resampling ratio:
   $$R_{\text{effective}}(t) = \left(\frac{F_{\text{target}}}{F_{\text{source}}}\right) \cdot (1 + \Delta R_{\text{clamped}})$$

##### High-Fidelity Resampling Algorithms
1. **Windowed Polyphase Sinc Resampler (Arbitrary & Standard Rates):**
   - Ideal bandlimited impulse response:
     $$h(t) = 2 f_c \frac{\sin(2\pi f_c t)}{2\pi f_c t} \cdot w(t)$$
     where $f_c = 0.5 \times \min(1.0, R) \times 0.95$ (0.95 Nyquist guardband prevents aliasing).
   - Window $w(t)$: Kaiser window ($\beta = 8.5$, attenuation $> 90\text{ dB}$) or 4-term Blackman-Harris window.
   - Implementation: Polyphase filter bank with $P = 64$ sub-filter branches, each with $M = 32$ taps.
   - Sub-sample precision: Fractional delay between phases interpolated via 2-point linear or 4-point cubic spline.
   - SIMD Vectorization: Dot-product loop vectorized with AVX2/FMA (`Vector256.MultiplyAdd`).
2. **Cubic Hermite Interpolator (Low-CPU Drift Correction):**
   When nominal rates match ($F_{\text{in}} = F_{\text{out}}$) and only micro-drift compensation is active:
   4-point 3rd-order Hermite spline:
   $$c_0 = x_0$$
   $$c_1 = 0.5 \cdot (x_1 - x_{-1})$$
   $$c_2 = x_{-1} - 2.5 \cdot x_0 + 2.0 \cdot x_1 - 0.5 \cdot x_2$$
   $$c_3 = 0.5 \cdot (x_2 - x_{-1}) + 1.5 \cdot (x_0 - x_1)$$
   $$y(\mu) = ((c_3 \cdot \mu + c_2) \cdot \mu + c_1) \cdot \mu + c_0 \quad (\mu \in [0, 1))$$

#### 2.2.2 Bit-Depth Conversions, Normalization & Dithering
- **Canonical Internal Format:** 32-bit IEEE 754 Floating Point (`float32`, range $[-1.0f, +1.0f]$).
  - Provides 24 bits of linear precision ($144.5\text{ dB}$) plus 8-bit dynamic exponent ($>1500\text{ dB}$).
  - Allows summation of multiple full-scale streams without integer clipping.

##### Decoder Formulas (Input to Float32)
- **16-bit Signed Integer (PCM16):**
  $$f = \frac{\text{pcm16}}{32768.0f}$$
- **24-bit Signed Integer Packed (3 bytes $b_0, b_1, b_2$ little-endian):**
  $$\text{raw24} = (b_0) \mid (b_1 \ll 8) \mid ((\text{sbyte})b_2 \ll 16)$$
  $$f = \frac{\text{raw24}}{8388608.0f}$$
- **32-bit Float:** Direct copy / span transfer.

##### Encoder Formulas with TPDF Dithering (Float32 to Output)
When quantizing 32-bit float to 16-bit or 24-bit integer, simple rounding introduces signal-correlated harmonic distortion at low amplitudes.
- **TPDF (Triangular Probability Density Function) Dither:**
  Generate two uniform random variables $r_1, r_2 \in [0.0, 1.0)$ via high-speed xorshift PRNG:
  $$\text{dither} = (r_1 - r_2) \cdot \text{LSB}$$
  - For 16-bit: $\text{LSB} = \frac{1.0}{32768.0} \approx 3.0517578 \times 10^{-5}$
  - For 24-bit: $\text{LSB} = \frac{1.0}{8388608.0} \approx 1.1920929 \times 10^{-7}$
- **Quantization:**
  $$x_{\text{dithered}} = x + \text{dither}$$
  $$\text{pcm16} = \text{clamp}\left(\text{round}(x_{\text{dithered}} \times 32767.0f), -32768, 32767\right)$$

#### 2.2.3 Channel Matrix Routing and Downmix/Upmix Mathematics
The routing engine provides an $M \times N$ matrix transformation for each link:
$$Y[c_{\text{out}}, i] = \sum_{c_{\text{in}}=0}^{C_{\text{in}}-1} W[c_{\text{out}}, c_{\text{in}}] \cdot X[c_{\text{in}}, i]$$

##### Standard Channel Mapping Coefficients (ITU-R BS.775)
- **Mono to Stereo (Center Panned, Constant Power $-3\text{ dB}$):**
  $$W_{\text{mono}\to\text{stereo}} = \begin{bmatrix} 0.7071 \\ 0.7071 \end{bmatrix}$$
- **Stereo to Mono (Constant Power Sum):**
  $$W_{\text{stereo}\to\text{mono}} = \begin{bmatrix} 0.7071 & 0.7071 \end{bmatrix} \quad (\text{or } [0.5, 0.5] \text{ arithmetic mean})$$
- **Stereo Pass-Through (Unity):**
  $$W_{\text{stereo}\to\text{stereo}} = \begin{bmatrix} 1.0 & 0.0 \\ 0.0 & 1.0 \end{bmatrix}$$
- **5.1 Surround to Stereo Downmix (ITU-R BS.775 standard):**
  Channels: $[FL, FR, FC, LFE, BL, BR]$
  $$W_{5.1\to\text{stereo}} = \begin{bmatrix} 1.0 & 0.0 & 0.7071 & 0.0 & 0.7071 & 0.0 \\ 0.0 & 1.0 & 0.7071 & 0.0 & 0.0 & 0.7071 \end{bmatrix}$$
- **Arbitrary Custom Matrix:** Any cell $W[c_{\text{out}}, c_{\text{in}}]$ can be configured from $0.0$ to $2.0$ via UI or string route rules.

#### 2.2.4 Per-Route Volume Control with Anti-Click/Pop Smoothing
- **Fader Range:** $0.0$ to $2.0$ ($0.0 = -\infty\text{ dB}$, $1.0 = 0\text{ dB}$, $2.0 = +6.02\text{ dB}$).
- **The Click Phenomenon:** A discontinuous gain update between buffer $k-1$ and buffer $k$ creates a step edge $\Delta = (g_{\text{target}} - g_{\text{current}}) \cdot x[0]$. The Fourier transform of a step discontinuity is $\mathcal{O}(1/\omega)$, injecting audible high-frequency clicks across the audible spectrum.
- **Buffer-Linear Gain Interpolation Algorithm:**
  For a buffer chunk of $N$ frames, each frame $i \in [0, N-1]$ applies interpolated gain:
  $$\text{step} = \frac{g_{\text{target}} - g_{\text{current}}}{N}$$
  $$g[i] = g_{\text{current}} + (i + 1) \cdot \text{step}$$
  $$y[i] = x[i] \cdot g[i]$$
  $$g_{\text{current}} = g_{\text{target}}$$
  - Optimization: If $|g_{\text{target}} - g_{\text{current}}| < 10^{-6}$, bypass interpolation and use SIMD vectorized scalar multiply `Avx.Multiply(vectorX, vectorGain)`.
- **Soft Knee Peak Limiter (Protection for Gain $> 1.0$ / +6dB):**
  When signals sum or are boosted above $1.0$ ($0\text{ dBFS}$), hard clipping produces harsh odd-harmonic distortion. A transparent cubic soft saturation knee protects peaks:
  $$f(x) = \begin{cases} x & |x| \le 0.85 \\ \text{sign}(x) \cdot \left(0.85 + 0.15 \cdot \tanh\left(\frac{|x| - 0.85}{0.15}\right)\right) & |x| > 0.85 \end{cases}$$

#### 2.2.5 Quality Modes Resolution Logic
Each destination node or link can operate under one of three quality modes:
1. **Manual Mode:** Output sample rate and bit depth are statically locked to user configuration (e.g., $96\text{ kHz} / 24\text{-bit}$). All connected inputs are converted to this format.
2. **"Auto (worst source)" Mode:**
   Given active input source set $S = \{s_1, s_2, \dots, s_k\}$ feeding node $N$:
   $$F_{s,\text{target}} = \min_{s \in S} (F_s(s))$$
   $$\text{BitDepth}_{\text{target}} = \min_{s \in S} (\text{BitDepth}(s))$$
   *Purpose:* Minimum fidelity matching prevents wasted CPU cycles upsampling high-frequency noise or running high DSP oversampling when constrained by low-quality incoming streams (e.g. 16kHz communications microphone).
3. **"Auto (best source)" Mode:**
   $$F_{s,\text{target}} = \max_{s \in S} (F_s(s))$$
   $$\text{BitDepth}_{\text{target}} = \max_{s \in S} (\text{BitDepth}(s))$$
   *Purpose:* Maximum fidelity matching preserves pristine dynamic range and sample resolution of high-end DACs/ADCs (e.g. 192kHz/24-bit studio input).
4. **Dynamic Re-evaluation:**
   When an input source is connected or disconnected, the topology manager computes the new target $(F_s, \text{BitDepth})$. If changed, it updates the resampler and bit depth converters without stopping unrelated streams.

---

### 2.3 Dynamic M:N Routing Graph Architecture

#### 2.3.1 Data Structures
The routing topology is modeled as a Directed Acyclic Graph (DAG):
- **Graph Elements:**
  - $V_{\text{in}}$: Input Device Endpoints (WASAPI Capture).
  - $V_{\text{node}}$: Intermediate Processing / Repeater / Mixer Nodes.
  - $V_{\text{out}}$: Output Device Endpoints (WASAPI Render).
  - $E$: Directed Routes $(u, v)$ with properties:
    - `TargetGain` (float, $0.0 - 2.0$)
    - `CurrentGain` (float)
    - `Muted` (bool)
    - `Matrix` (ChannelMatrix: $C_{\text{out}} \times C_{\text{in}}$)
    - `Resampler` (AdaptiveResampler instance)
    - `RingBuffer` (LockFreeSpscRingBuffer<float>)

```csharp
public sealed record RouteDescriptor(
    string RouteId,
    string SourceNodeId,
    string DestinationNodeId,
    float Volume,
    bool Muted,
    float[,] ChannelMatrix
);

public sealed class ActiveRoute
{
    public readonly string RouteId;
    public readonly int SourceChannels;
    public readonly int DestinationChannels;
    public readonly float[] MatrixWeights; // Row-major flattened
    public readonly LockFreeSpscRingBuffer<float> InterNodeFifo;
    public readonly AdaptiveResampler Resampler;
    
    // Sample-accurate fader state
    public float CurrentGain;
    public float TargetGain; // Read via Volatile.Read
    public int Muted;        // 0 = unmuted, 1 = muted (atomic int)
}
```

#### 2.3.2 Lock-Free Real-Time Audio Constraints & Execution Model
To achieve deterministic 1–3ms latency without glitches, the audio callback thread strictly adheres to **Real-Time Audio Thread Invariants**:
1. **NO Garbage Collection (GC) Allocations:** Zero `new`, zero boxing, zero LINQ, zero string operations.
2. **NO Locks or Blocking Synchronization:** Zero `lock`, `Monitor`, `Mutex`, `Semaphore`, `ReaderWriterLockSlim`, or `Thread.Sleep`.
3. **NO I/O or System Calls:** Zero file logging, console writes, or network sockets.
4. **NO Unbounded Loops:** All processing bounded by buffer size $N$.

#### 2.3.3 Read-Copy-Update (RCU) Topological Dynamic Updates
To allow the UI or user to add/remove routes, re-patch cables, and change routing nodes dynamically during live playback:
1. The audio render thread references an immutable `GraphExecutionPlan`:
   ```csharp
   private volatile GraphExecutionPlan _activePlan;
   ```
2. When the UI or configuration changes the graph:
   - UI thread compiles a new `GraphExecutionPlan` containing all active `ActiveRoute` links, pre-allocated scratch buffers, and initialized resamplers.
   - Atomically swap the active plan pointer:
     ```csharp
     Interlocked.Exchange(ref _activePlan, newPlan);
     ```
   - Audio thread reads the reference once per buffer invocation:
     ```csharp
     var plan = Volatile.Read(ref _activePlan);
     ```
   - The audio thread never blocks. The previous plan reference is safely reclaimed after a generational grace period.

#### 2.3.4 Sample-Accurate Lock-Free Parameter Updates (Volume & Mute)
For interactive volume slider changes and mute toggles:
- Bypasses graph recompilation.
- UI thread executes:
  ```csharp
  Volatile.Write(ref route.TargetGain, newVolume);
  ```
- Audio render loop reads `TargetGain` at buffer start and executes smooth frame interpolation to eliminate pops.

#### 2.3.5 Lock-Free SPSC Circular Buffer (Cache-Line Padded)
Between capture and render threads, an ultra-fast Single-Producer Single-Consumer (SPSC) ring buffer transports multichannel Float32 audio:
- **Index Masking:** Capacity is a power of 2 ($2^K$). Index wrapping uses bitwise AND: `index & (Capacity - 1)`.
- **Cache-Line Padding:** Read and write indices are separated by 64 bytes (`[StructLayout(LayoutKind.Explicit)]`) to prevent CPU core false sharing.
- **Memory Barriers:** Write index updated with `Volatile.Write` (Release semantics); read index updated with `Volatile.Write` (Release semantics).

---

## 3. Caveats & Edge Cases

1. **Hardware Driver Exclusivity Constraints:**
   - Some consumer USB DACs or realtek drivers reject Exclusive Mode buffer requests below a hardware-enforced packet floor (e.g. 128 or 256 frames). The engine must always fall back gracefully to `IAudioClient::GetDevicePeriod` aligned frames if `AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED` or `AUDCLNT_E_UNSUPPORTED_FORMAT` is returned.
2. **Exclusive Mode Device Hijacking:**
   - Exclusive mode prevents other Windows applications (e.g. YouTube, Spotify) from using that specific audio endpoint. When maximum compatibility is required, the user should be prompted or default to `IAudioClient3` low-latency shared mode.
3. **Severe Clock Drift Scenarios (Virtual Audio Cables):**
   - Certain software virtual audio cables (e.g. VB-Audio Cable) have unanchored or bursting software clocks that can drift by $>500\text{ ppm}$ under CPU load. The adaptive resampler's clamp limit ($\pm 50\text{ ppm}$) prevents audible pitch wobbles, but if drift exceeds this for extended periods, an occasional micro-fade drop/insert (zero-crossing fade of 32 frames) must be triggered to prevent buffer exhaustion.
4. **Thread Scheduling on Efficiency (E-Cores):**
   - On modern Intel Hybrid CPUs (12th-14th Gen, Core Ultra), Windows may schedule background audio worker threads on low-frequency E-cores. Utilizing MMCSS (`AvSetMmThreadCharacteristics("Pro Audio")`) is essential to bind audio callbacks to high-performance cores with elevated thread priority.

---

## 4. Conclusion & Architectural Recommendation

1. **Audio Driver & Streaming Subsystem:**
   - Target .NET 10 with direct C# COM Interop (`[GeneratedComInterface]` or high-performance P/Invoke) against `IAudioClient`, `IAudioClient3`, `IAudioRenderClient`, `IAudioCaptureClient`, and `IMMDeviceEnumerator`.
   - Provide user-selectable operational modes: **Exclusive Mode** (targeting 64–128 frames, $\approx 1.33\text{ms} - 2.67\text{ms}$ latency) and **Low-Latency Shared Mode** via `IAudioClient3` (targeting $\approx 2.67\text{ms} - 5.33\text{ms}$).
   - Enforce Event-Driven callback streaming with MMCSS Pro Audio thread scheduling; prohibit polling loops.
2. **DSP Pipeline Subsystem:**
   - Standardize on an internal 32-bit Float pipeline with AVX2 SIMD acceleration.
   - Implement closed-loop elastic buffer watermark regulation with a Kaiser-windowed polyphase sinc resampler ($\pm 50\text{ ppm}$ adaptive ratio) to eliminate clock drift underrun/overrun.
   - Implement TPDF dither for 16-bit and 24-bit PCM render quantization.
   - Implement ITU-R BS.775 channel downmix/upmix matrixing and buffer-linear volume smoothing ($0.0 - 2.0 / +6\text{dB}$) with soft knee saturation.
   - Support Manual, "Auto (worst source)", and "Auto (best source)" format resolution.
3. **M:N Graph Topology & Concurrency:**
   - Decouple Capture and Render threads using cache-line padded SPSC lock-free ring buffers.
   - Apply Read-Copy-Update (RCU) atomic pointer swapping (`Interlocked.Exchange`) for live topology edits and `Volatile` writes for sample-accurate volume adjustments.
   - Zero heap allocation in all audio processing loops.

---

## 5. Verification Method

### 5.1 Verification Commands
Once the implementation is populated, independent verification can be performed using standard .NET CLI commands:
```powershell
# 1. Build solution in Release mode
dotnet build -c Release

# 2. Run automated DSP & Audio Engine unit and integration tests
dotnet test -c Release --verbosity normal

# 3. Target specific DSP math and buffer verification tests
dotnet test --filter "Category=DSP|Category=Resampler|Category=VolumeSmoothing"
```

### 5.2 Verification Test Matrix
1. **Latency Verification:**
   - Calculate and verify buffer durations for 64, 128, 256, 512 frames across 44.1k, 48k, 96k, 192k against formulas in Section 2.1.2.
2. **Sample Rate Converter & Clock Drift Verification:**
   - Feed synthetic sine wave ($1\text{ kHz}$) from simulated $44.1\text{ kHz}$ source with $+50\text{ ppm}$ clock drift into $48.0\text{ kHz}$ sink. Verify zero dropped/repeated frames and SNR $> 85\text{ dB}$ over $100,000$ simulated frames.
3. **Volume Anti-Click Verification:**
   - Execute step gain changes from $1.0 \to 0.0$ and $0.0 \to 2.0$ across a 64-frame buffer. Verify frame-by-frame first derivative continuity ($\Delta y[i] < \epsilon$) and verify peak limiting clamp at $\pm 1.0$.
4. **Auto Quality Mode Resolution Verification:**
   - Link Source A ($44.1\text{ kHz} / 16\text{-bit}$) and Source B ($96\text{ kHz} / 24\text{-bit}$) to Node C:
     - "Auto (worst)": Target format resolves to $44.1\text{ kHz} / 16\text{-bit}$.
     - "Auto (best)": Target format resolves to $96\text{ kHz} / 24\text{-bit}$.
5. **Lock-Free Concurrency & Stress Verification:**
   - Concurrently modify routes, add/remove links, and adjust volume sliders at 100 Hz from UI threads while audio render thread processes 64-frame buffers. Verify zero deadlocks, zero exceptions, and zero buffer overruns.

### 5.3 Invalidation Conditions
- Any occurrence of memory allocation (`new`) inside audio processing loops (`AudioCallback`, `ProcessBuffer`).
- Any blocking lock (`lock`, `Monitor.Enter`) in the audio streaming path.
- Failure to handle `AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED` in Exclusive Mode.
- Uncompensated clock drift resulting in ring buffer underflow/overflow during continuous streaming.
