# Handoff Report: Volume Fader, Soft-Knee Limiter & Quality Mode Resolver

**Explorer**: `m2_explorer_3` (Volume, Limiter & Quality Mode Explorer)  
**Milestone**: Milestone 2 — Real-Time Audio DSP & Format Pipeline  
**Target Component**: `NodeAudioRepeater.Core/Dsp` and `NodeAudioRepeater.Core/Models`  
**Date**: 2026-10-16  

---

## 1. Observation

### 1.1 Requirements & Scope Traceability
From `ORIGINAL_REQUEST.md` and `PROJECT.md`:
- **Dynamic Volume Adjustment with Anti-Click Ramp** (`ORIGINAL_REQUEST.md` line 15, `PROJECT.md` line 27 & 69):
  - Fader gain range: $0.0$ to $2.0$ (up to $+6.0206\text{ dB}$, where $\text{dB} = 20\log_{10}(2.0)$).
  - Parameter interpolation across audio buffer frames: buffer-linear ramp $g(n) = g_{\text{start}} + \frac{n+1}{N}(g_{\text{target}} - g_{\text{start}})$ to eliminate clicks, pops, and zipper noise.
  - Smooth mute/unmute transition envelope: $\approx 5\text{ ms}$ raised-cosine curve with zero boundary derivatives.
- **Soft-Knee Peak Limiter & Dynamic Range Protection** (`ORIGINAL_REQUEST.md` line 43, `PROJECT.md` line 28 & 69):
  - Transparent saturation curve protecting DACs/fixed-point output stages from harsh digital clipping or wrapping when gain $> 1.0$ ($0\text{ dB}$ to $+6\text{ dB}$).
  - Hyperbolic tangent $\tanh$ or polynomial soft-knee curve with zero lookahead latency for sub-millisecond buffer cycles.
  - Bit-exact linear transparency below threshold $T$ (e.g. $T = 0.8 \approx -1.94\text{ dB}$).
- **Quality Mode Resolver** (`ORIGINAL_REQUEST.md` lines 18 & 42, `PROJECT.md` line 29 & 70):
  - Three operational modes: `Manual`, `AutoWorstSource`, and `AutoBestSource`.
  - `AutoWorstSource`: dynamically selects lowest sample rate ($\min f_s$), lowest bit depth ($\min B$), and lowest channel count ($\min C$) across all active incoming routes to maximize compatibility and performance.
  - `AutoBestSource`: dynamically selects highest sample rate ($\max f_s$), highest bit depth ($\max B$), and highest channel count ($\max C$) to preserve maximal fidelity.

### 1.2 Existing Codebase State
- `src/NodeAudioRepeater.Core/Models/AudioFormat.cs`: Immutable record defining `SampleRate`, `BitDepth`, `Channels`, `Encoding`, `ChannelMask`, with canonical float helpers.
- `src/NodeAudioRepeater.Core/Models/AudioEncoding.cs`: Enum with `Pcm = 1`, `IeeeFloat = 3`, `Extensible = 0xFFFE`, and standard GUIDs.
- `src/NodeAudioRepeater.Engine/Wasapi/BufferConverter.cs`: Hardware buffer conversion to/from IEEE Float32 spans (`Span<float>`).
- Solution status: Clean build, 183/183 existing tests passing via `dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release`.
- Peer modules:
  - `m2_explorer_1`: Polyphase Kaiser sinc resampler & PI watermark controller.
  - `m2_explorer_2`: Bit-depth converter (TPDF dither) & ITU-R BS.775 channel matrix.

---

## 2. Logic Chain

### 2.1 Dynamic Volume Control with Anti-Click Ramping
1. **The Zipper Noise Mechanism**:
   When fader gain $g$ is updated abruptly between buffers (e.g., from $0.5$ to $1.2$), applying the new gain immediately causes a discontinuous amplitude jump $\Delta s[0] = (g_{\text{target}} - g_{\text{start}}) \cdot s[0]$. In the frequency domain, step discontinuities act like an impulse, generating wideband spectral splatter heard as audible clicks or zipper noise when moving a slider.

2. **Buffer-Linear Parameter Interpolation**:
   Let $N$ be the frame count of the audio buffer ($N \in \{64, 128, 256, 512, \dots\}$) and $C$ be the number of audio channels.
   For each frame index $n \in [0, N-1]$:
   $$\Delta g = \frac{g_{\text{target}} - g_{\text{start}}}{N}$$
   $$g[n] = g_{\text{start}} + (n + 1) \cdot \Delta g$$
   For each interleaved channel sample $c \in [0, C-1]$ at frame $n$:
   $$\text{buffer}[n \cdot C + c] \leftarrow \text{buffer}[n \cdot C + c] \cdot g[n]$$
   At the end of the buffer ($n = N-1$):
   $$g[N-1] = g_{\text{start}} + N \cdot \left(\frac{g_{\text{target}} - g_{\text{start}}}{N}\right) = g_{\text{target}}$$
   The instantaneous state variable `_currentGain` is updated to $g_{\text{target}}$.
   If the fader moves again in the subsequent buffer, interpolation starts seamlessly from the exact terminal gain of the previous buffer, guaranteeing $C^0$ sample-level continuity across buffer boundaries with zero zipper artifacts.

3. **Smooth Mute / Unmute Envelope (~5ms Raised Cosine)**:
   A standard linear mute ramp produces non-zero derivatives at start and stop ($\frac{dg}{dt} \ne 0$), creating audible high-frequency clicks on sharp mute clicks. A raised-cosine (Hann-like) envelope provides continuous first derivatives ($C^1$ smoothness):
   At stream sample rate $f_s$, the envelope duration $T_{\text{mute}} = 0.005\text{ s}$ equates to:
   $$N_{\text{mute}} = \max\left(1, \text{round}\left(f_s \times 0.005\right)\right)$$
   (e.g., $N_{\text{mute}} = 240$ frames at $48\text{ kHz}$; $N_{\text{mute}} = 221$ frames at $44.1\text{ kHz}$; $N_{\text{mute}} = 480$ frames at $96\text{ kHz}$).
   We track an angular phase $\phi \in [0, \pi]$:
   - When **unmuted and steady**: $\phi = 0 \implies g_{\text{mute}}(0) = \frac{1}{2}(1 + \cos 0) = 1.0$.
   - When **muted and steady**: $\phi = \pi \implies g_{\text{mute}}(\pi) = \frac{1}{2}(1 + \cos \pi) = 0.0$.
   - When muting: $\phi$ increments by $\Delta \phi = \frac{\pi}{N_{\text{mute}}}$ until clamped to $\pi$.
   - When unmuting: $\phi$ decrements by $\Delta \phi$ until clamped to $0$.
   Instantaneous mute gain:
   $$g_{\text{mute}}(\phi) = \frac{1}{2}\left(1 + \cos \phi\right)$$
   Derivative:
   $$\frac{d g_{\text{mute}}}{d\phi} = -\frac{1}{2}\sin \phi$$
   At $\phi = 0$ (unmute start/end): $-\frac{1}{2}\sin(0) = 0$.  
   At $\phi = \pi$ (mute start/end): $-\frac{1}{2}\sin(\pi) = 0$.  
   Because the derivative is identically zero at both endpoints, high-frequency transients are completely suppressed.
   Furthermore, if the user toggles mute rapidly mid-ramp, $\phi$ simply reverses direction from its current angle, preventing any audio glitch.

4. **Combined Gain**:
   The total applied gain at frame $n$ is:
   $$g_{\text{total}}[n] = g_{\text{fader}}[n] \times g_{\text{mute}}[n]$$

5. **Performance Fast Paths**:
   - **Muted Steady State** ($\phi = \pi$): `buffer.Clear()`, zero floating-point arithmetic.
   - **Unity Gain Steady State** ($\phi = 0 \land g_{\text{current}} = g_{\text{target}} = 1.0$): Passthrough NO-OP, zero CPU cycles.
   - **Constant Gain Steady State** ($\phi = 0 \land g_{\text{current}} = g_{\text{target}} \ne 1.0$): Vectorized SIMD scaling using `TensorPrimitives.Multiply(buffer, g, buffer)`.
   - **Ramping State**: Per-frame scalar loop updating $g_{\text{fader}}$ and $g_{\text{mute}}$.

---

### 2.2 Soft-Knee Peak Limiter & Dynamic Range Protection
1. **The Clipping Problem**:
   With fader gain up to $2.0$ ($+6.02\text{ dB}$) or when summing multiple input signals in an M:N matrix, sample amplitudes can exceed $[-1.0, 1.0]$. In fixed-point output DACs (16-bit or 24-bit PCM), amplitudes $> 1.0$ are hard-clipped:
   $$y = \text{clamp}(x, -1, 1)$$
   Hard clipping creates odd harmonics ($3\text{rd}, 5\text{th}, 7\text{th}, \dots$), causing harsh acoustic distortion.
   If integer wrapping occurs, overflow causes inverted square-wave clicks.

2. **Zero-Latency Transparent Soft-Knee Saturation**:
   Traditional lookahead limiters require $1\text{ ms}$ to $5\text{ ms}$ of buffer delay, which violates our sub-millisecond Exclusive-mode latency requirement. A memoryless piecewise soft-knee saturator has **zero latency**, acts immediately on transient peaks, and provides:
   - **Bit-exact linear identity below threshold $T$**: For $|x| \le T$, $y = x$ ($0.000000\%$ THD).
   - **$C^1$ Smooth Transition at $T$**: Continuous value and slope.
   - **Asymptotic Ceiling at $1.0$**: Output is mathematically bounded in $(-1.0, 1.0)$.
   
   The transfer function with knee threshold $T \in [0.5, 0.95]$ (default $T = 0.8 \approx -1.9382\text{ dB}$):
   $$y(x) = \begin{cases} x & \text{if } |x| \le T \\ \text{sgn}(x) \cdot \left[ T + (1 - T) \tanh\left(\frac{|x| - T}{1 - T}\right) \right] & \text{if } |x| > T \end{cases}$$

3. **Mathematical Proof of Continuity and Boundedness**:
   - At boundary $|x| \to T^+$:
     $$u = \frac{T - T}{1 - T} = 0 \implies \tanh(0) = 0 \implies y = \text{sgn}(x) \cdot T = x$$
     $C^0$ continuous.
   - Derivative at $|x| > T$:
     $$\frac{dy}{dx} = (1 - T) \cdot \frac{1}{1 - T} \cdot \text{sech}^2\left(\frac{|x| - T}{1 - T}\right) = \text{sech}^2\left(\frac{|x| - T}{1 - T}\right)$$
     As $|x| \to T^+$: $\text{sech}^2(0) = 1.0$.
     As $|x| \to T^-$: $\frac{d}{dx}[x] = 1.0$.
     The first derivative is continuous everywhere ($C^1$ smooth).
   - As $|x| \to \infty$:
     $$\lim_{u \to \infty} \tanh(u) = 1.0 \implies |y| \to T + (1 - T) \cdot 1.0 = 1.0$$
     Because $\tanh(u) < 1.0$ for all finite $u$:
     $$\forall x \in \mathbb{R}: |y(x)| < 1.0$$
     At maximum fader gain $+6.02\text{ dB}$ ($x = 2.0$ with $T = 0.8$):
     $$u = \frac{2.0 - 0.8}{0.2} = 6.0 \implies \tanh(6.0) \approx 0.9999877$$
     $$y = 0.8 + 0.2 \times 0.9999877 = 0.9999975$$
     Harsh digital clipping and integer wrapping are mathematically impossible.

4. **Multi-Channel Stereo Linking**:
   If channels are limited independently, a loud transient on the Left channel would compress Left while leaving Right untouched, causing an unnatural shift in the stereo image.
   In **Stereo-Linked Mode** (default):
   For each frame $n$:
   $$P = \max_{c = 0 \dots C-1} |x[n \cdot C + c]|$$
   If $P \le T$: frame passes through without modification.
   If $P > T$:
   $$y_P = T + (1 - T) \tanh\left(\frac{P - T}{1 - T}\right)$$
   $$k = \frac{y_P}{P} < 1.0$$
   Scale all channels in the frame uniformly:
   $$x[n \cdot C + c] \leftarrow x[n \cdot C + c] \cdot k$$
   Because all channels in frame $n$ are multiplied by the exact same scalar $k$, the inter-channel ratios $\frac{x_i}{x_j}$ are preserved identically. The stereo image and acoustic panning remain rock solid!

---

### 2.3 Quality Mode Resolver
1. **Requirements & Domain Constraints**:
   A node in the routing graph connects multiple incoming audio streams ($K \ge 0$). Each input has an `AudioFormat` ($f_s$, $B$, $C$, $\text{Encoding}$).
   The resolver determines the active internal processing or target output format:
   - `Manual`: Strict adherence to user configuration.
   - `AutoWorstSource`: Lowest Common Denominator (LCD).
   - `AutoBestSource`: Highest Fidelity (HF).

2. **Resolution Rules**:
   | Attribute | AutoWorstSource | AutoBestSource | Manual |
   |---|---|---|---|
   | **Sample Rate ($f_s$)** | $\min_{k} (f_{s, k})$ | $\max_{k} (f_{s, k})$ | User configured |
   | **Bit Depth ($B$)** | $\min_{k} (B_k)$ | $\max_{k} (B_k)$ | User configured |
   | **Channels ($C$)** | $\min_{k} (C_k)$ | $\max_{k} (C_k)$ | User configured |
   | **Encoding** | $B = 32 \implies \text{IeeeFloat}$, else $\text{Pcm}$ | $B = 32 \implies \text{IeeeFloat}$, else $\text{Pcm}$ | Matched to $B$ |
   | **Channel Mask** | Standard mask for $C$ | Standard mask for $C$ | Standard mask for $C$ |

3. **Boundary Conditions**:
   - $K = 0$ (no linked inputs): Gracefully falls back to standard canonical format: `AudioFormat.Canonical(48000, 2)` (48 kHz, 32-bit Float, Stereo).
   - $K = 1$: Both `AutoWorstSource` and `AutoBestSource` evaluate to the format of that single source.
   - Hardware Target Device Constraints: If the physical DAC supports a restricted set of formats (e.g. only 44.1k and 48k, or max 2 channels), the resolver applies an optional constraint filter, selecting the nearest valid supported format without throwing exceptions.

---

## 3. Caveats
1. **Piecewise $\tanh$ vs True-Peak Inter-Sample Overs**:
   The memoryless soft-knee saturation curve operates on discrete audio samples ($x[n]$). In extreme cases of high-frequency synthesis near Nyquist with heavy limiting, inter-sample peaks in the continuous reconstruction domain could marginally exceed $1.0$. If DAC inter-sample peak protection is required, setting the saturation ceiling $M = 0.98$ ($-0.17\text{ dBFS}$) or threshold $T = 0.75$ guarantees inter-sample safety with zero DSP lookahead delay.
2. **Double vs Single Precision Arithmetic**:
   All buffer DSP operations use IEEE 754 32-bit `float` (`MathF.Tanh`, `MathF.Cos`, `Span<float>`). 32-bit float provides $24$ bits of mantissa ($144\text{ dB}$ of dynamic range), which exceeds 16-bit and 24-bit physical DAC hardware noise floors while maximizing SIMD vectorization throughput.
3. **Mute Envelope Duration vs Tiny Buffer Sizes**:
   At $48\text{ kHz}$ and a 64-frame buffer size ($1.33\text{ ms}$), a $5\text{ ms}$ mute envelope spans $\approx 3.75$ buffer callbacks. The proposed phase accumulator $\phi$ correctly persists across buffer boundaries until clamping at $\pi$, eliminating any risk of premature cutoff or clicks.

---

## 4. Conclusion & Concrete C# Specifications

We recommend adding the following models and DSP classes to `NodeAudioRepeater.Core`:

### 4.1 Models: `QualityMode.cs`
**File**: `src/NodeAudioRepeater.Core/Models/QualityMode.cs`
```csharp
namespace NodeAudioRepeater.Core.Models;

/// <summary>
/// Strategy for negotiating audio stream format parameters across multiple linked sources.
/// </summary>
public enum QualityMode
{
    /// <summary>
    /// User explicitly specifies fixed sample rate, bit depth, and channel count.
    /// </summary>
    Manual = 0,

    /// <summary>
    /// Dynamically selects the lowest sample rate, lowest bit depth, and lowest channel count
    /// among all linked sources to maximize compatibility and minimize CPU load.
    /// </summary>
    AutoWorstSource = 1,

    /// <summary>
    /// Dynamically selects the highest sample rate, highest bit depth, and highest channel count
    /// among all linked sources to maximize audio fidelity.
    /// </summary>
    AutoBestSource = 2
}
```

### 4.2 Interfaces: `IVolumeController.cs`, `IPeakLimiter.cs`, `IQualityModeResolver.cs`
**File**: `src/NodeAudioRepeater.Core/Dsp/IVolumeController.cs`
```csharp
using System;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Per-route real-time audio volume controller providing anti-click linear interpolation
/// and smooth raised-cosine mute/unmute envelopes.
/// </summary>
public interface IVolumeController
{
    /// <summary>
    /// Target fader gain in linear amplitude [0.0, 2.0] (+6.02 dB max).
    /// </summary>
    float Gain { get; set; }

    /// <summary>
    /// Target fader gain in decibels [-96.0 dB to +6.02 dB].
    /// </summary>
    float GainDecibels { get; set; }

    /// <summary>
    /// Current instantaneous fader gain applied to the latest audio frame.
    /// </summary>
    float CurrentGain { get; }

    /// <summary>
    /// Gets or sets whether the route is muted.
    /// </summary>
    bool IsMuted { get; set; }

    /// <summary>
    /// True if the mute envelope has completely decayed to silence.
    /// </summary>
    bool IsFullyMuted { get; }

    /// <summary>
    /// Stream sample rate in Hertz (e.g. 44100, 48000, 96000).
    /// </summary>
    int SampleRate { get; set; }

    /// <summary>
    /// Duration of the smooth mute/unmute raised-cosine transition in milliseconds (default: 5.0ms).
    /// </summary>
    float MuteEnvelopeDurationMs { get; set; }

    /// <summary>
    /// Processes an interleaved multi-channel Float32 buffer in-place with anti-click gain smoothing.
    /// </summary>
    void Process(Span<float> buffer, int frameCount, int channelCount);

    /// <summary>
    /// Resets instantaneous state without audio ramping.
    /// </summary>
    void Reset(float initialGain = 1.0f, bool muted = false);
}
```

**File**: `src/NodeAudioRepeater.Core/Dsp/IPeakLimiter.cs`
```csharp
using System;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Real-time zero-latency soft-knee peak limiter and dynamic range protection stage.
/// </summary>
public interface IPeakLimiter
{
    /// <summary>
    /// Linear knee threshold above which soft saturation begins (default: 0.8f / -1.94 dB).
    /// </summary>
    float Threshold { get; set; }

    /// <summary>
    /// Knee threshold in decibels [-20.0 dB to 0.0 dB].
    /// </summary>
    float ThresholdDecibels { get; set; }

    /// <summary>
    /// When true, applies identical gain attenuation across all channels to preserve stereo/surround imaging.
    /// </summary>
    bool IsStereoLinked { get; set; }

    /// <summary>
    /// Sticky flag indicating whether any sample exceeded the linear threshold since the last reset.
    /// </summary>
    bool HasClipped { get; }

    /// <summary>
    /// Clears the sticky clip flag.
    /// </summary>
    void ResetClip();

    /// <summary>
    /// Limits an interleaved multi-channel Float32 buffer in-place without heap allocations.
    /// </summary>
    void Process(Span<float> buffer, int frameCount, int channelCount);
}
```

**File**: `src/NodeAudioRepeater.Core/Dsp/IQualityModeResolver.cs`
```csharp
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Resolves target stream formats according to the active QualityMode and incoming source formats.
/// </summary>
public interface IQualityModeResolver
{
    /// <summary>
    /// Evaluates the resolved AudioFormat based on linked sources and quality mode.
    /// </summary>
    AudioFormat Resolve(
        QualityMode mode,
        IReadOnlyList<AudioFormat> sourceFormats,
        AudioFormat? manualFormat = null);
}
```

---

### 4.3 Implementation: `VolumeSmoother.cs`
**File**: `src/NodeAudioRepeater.Core/Dsp/VolumeSmoother.cs`
```csharp
using System;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// High-performance zero-allocation volume fader with frame-by-frame linear interpolation
/// and a 5ms raised-cosine mute/unmute transition envelope.
/// </summary>
public sealed class VolumeSmoother : IVolumeController
{
    private const float MinDecibels = -96.0f;
    private const float MaxGainLinear = 2.0f; // +6.0206 dB
    private const float MinGainLinear = 0.0f;

    private float _currentGain = 1.0f;
    private float _targetGain = 1.0f;
    private bool _isMuted = false;
    private float _mutePhase = 0.0f; // 0 = unmuted, MathF.PI = fully muted
    private int _sampleRate = 48000;
    private float _muteDurationMs = 5.0f;

    public VolumeSmoother(float initialGain = 1.0f, bool muted = false, int sampleRate = 48000, float muteDurationMs = 5.0f)
    {
        _sampleRate = sampleRate > 0 ? sampleRate : 48000;
        _muteDurationMs = muteDurationMs > 0.0f ? muteDurationMs : 5.0f;
        Reset(initialGain, muted);
    }

    public float Gain
    {
        get => _targetGain;
        set => _targetGain = Math.Clamp(value, MinGainLinear, MaxGainLinear);
    }

    public float GainDecibels
    {
        get => _targetGain <= 0.0000158489f ? MinDecibels : 20.0f * MathF.Log10(_targetGain);
        set
        {
            if (value <= MinDecibels)
                _targetGain = 0.0f;
            else
                _targetGain = Math.Clamp(MathF.Pow(10.0f, value / 20.0f), MinGainLinear, MaxGainLinear);
        }
    }

    public float CurrentGain => _currentGain;

    public bool IsMuted
    {
        get => _isMuted;
        set => _isMuted = value;
    }

    public bool IsFullyMuted => _isMuted && _mutePhase >= MathF.PI - 1e-4f;

    public int SampleRate
    {
        get => _sampleRate;
        set => _sampleRate = value > 0 ? value : 48000;
    }

    public float MuteEnvelopeDurationMs
    {
        get => _muteDurationMs;
        set => _muteDurationMs = value > 0.0f ? value : 5.0f;
    }

    public void Reset(float initialGain = 1.0f, bool muted = false)
    {
        _targetGain = Math.Clamp(initialGain, MinGainLinear, MaxGainLinear);
        _currentGain = _targetGain;
        _isMuted = muted;
        _mutePhase = muted ? MathF.PI : 0.0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Process(Span<float> buffer, int frameCount, int channelCount)
    {
        if (frameCount <= 0 || channelCount <= 0)
            return;

        int totalSamples = frameCount * channelCount;
        if (buffer.Length < totalSamples)
            throw new ArgumentException("Buffer span is smaller than requested frame and channel count.", nameof(buffer));

        // Fast path 1: Fully muted steady state
        if (_isMuted && _mutePhase >= MathF.PI)
        {
            buffer.Slice(0, totalSamples).Clear();
            _currentGain = _targetGain;
            return;
        }

        // Fast path 2: Unmuted steady state at unity gain
        if (!_isMuted && _mutePhase <= 0.0f && _currentGain == 1.0f && _targetGain == 1.0f)
        {
            return; // 0 CPU operations, pure passthrough
        }

        // Fast path 3: Unmuted steady state at constant gain
        if (!_isMuted && _mutePhase <= 0.0f && _currentGain == _targetGain)
        {
            if (_currentGain == 0.0f)
            {
                buffer.Slice(0, totalSamples).Clear();
            }
            else
            {
                TensorPrimitives.Multiply(buffer.Slice(0, totalSamples), _currentGain, buffer.Slice(0, totalSamples));
            }
            return;
        }

        // General path: Frame-by-frame interpolation and mute envelope
        int muteFrames = Math.Max(1, (int)MathF.Round(_sampleRate * (_muteDurationMs / 1000.0f)));
        float deltaPhase = MathF.PI / muteFrames;

        float startGain = _currentGain;
        float targetGain = _targetGain;
        float gainStep = (targetGain - startGain) / frameCount;

        float phase = _mutePhase;
        bool isMuted = _isMuted;

        for (int frame = 0; frame < frameCount; frame++)
        {
            // Interpolate linear fader gain
            float faderGain = startGain + (frame + 1) * gainStep;

            // Step raised-cosine mute envelope
            if (isMuted)
            {
                if (phase < MathF.PI)
                {
                    phase += deltaPhase;
                    if (phase > MathF.PI) phase = MathF.PI;
                }
            }
            else
            {
                if (phase > 0.0f)
                {
                    phase -= deltaPhase;
                    if (phase < 0.0f) phase = 0.0f;
                }
            }

            // Raised cosine: g_mute = 0.5 * (1 + cos(phi))
            float muteGain = 0.5f * (1.0f + MathF.Cos(phase));
            float combinedGain = faderGain * muteGain;

            int sampleOffset = frame * channelCount;
            for (int ch = 0; ch < channelCount; ch++)
            {
                buffer[sampleOffset + ch] *= combinedGain;
            }
        }

        _currentGain = targetGain;
        _mutePhase = phase;
    }
}
```

---

### 4.4 Implementation: `SoftKneePeakLimiter.cs`
**File**: `src/NodeAudioRepeater.Core/Dsp/SoftKneePeakLimiter.cs`
```csharp
using System;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Real-time zero-latency soft-knee peak saturator and digital protection limiter.
/// Operates with 0.0% THD below threshold T, smoothly saturating peaks up to +6dB and beyond.
/// </summary>
public sealed class SoftKneePeakLimiter : IPeakLimiter
{
    private float _threshold = 0.8f; // -1.9382 dB
    private float _invOneMinusThreshold = 1.0f / (1.0f - 0.8f);
    private bool _isStereoLinked = true;
    private volatile bool _hasClipped = false;

    public SoftKneePeakLimiter(float threshold = 0.8f, bool isStereoLinked = true)
    {
        Threshold = threshold;
        IsStereoLinked = isStereoLinked;
    }

    public float Threshold
    {
        get => _threshold;
        set
        {
            float clamped = Math.Clamp(value, 0.1f, 0.99f);
            _threshold = clamped;
            _invOneMinusThreshold = 1.0f / (1.0f - clamped);
        }
    }

    public float ThresholdDecibels
    {
        get => 20.0f * MathF.Log10(_threshold);
        set => Threshold = MathF.Pow(10.0f, Math.Clamp(value, -20.0f, 0.0f) / 20.0f);
    }

    public bool IsStereoLinked
    {
        get => _isStereoLinked;
        set => _isStereoLinked = value;
    }

    public bool HasClipped => _hasClipped;

    public void ResetClip() => _hasClipped = false;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Process(Span<float> buffer, int frameCount, int channelCount)
    {
        if (frameCount <= 0 || channelCount <= 0)
            return;

        int totalSamples = frameCount * channelCount;
        if (buffer.Length < totalSamples)
            throw new ArgumentException("Buffer span is smaller than requested frame and channel count.", nameof(buffer));

        float t = _threshold;
        float invOneMinusT = _invOneMinusThreshold;
        float oneMinusT = 1.0f - t;

        if (_isStereoLinked)
        {
            for (int frame = 0; frame < frameCount; frame++)
            {
                int baseIndex = frame * channelCount;
                float peak = 0.0f;

                for (int ch = 0; ch < channelCount; ch++)
                {
                    float abs = MathF.Abs(buffer[baseIndex + ch]);
                    if (abs > peak)
                        peak = abs;
                }

                if (peak > t)
                {
                    _hasClipped = true;
                    float u = (peak - t) * invOneMinusT;
                    float saturatedPeak = t + oneMinusT * MathF.Tanh(u);
                    float scale = saturatedPeak / peak;

                    for (int ch = 0; ch < channelCount; ch++)
                    {
                        buffer[baseIndex + ch] *= scale;
                    }
                }
            }
        }
        else
        {
            for (int i = 0; i < totalSamples; i++)
            {
                float s = buffer[i];
                float abs = MathF.Abs(s);

                if (abs > t)
                {
                    _hasClipped = true;
                    float u = (abs - t) * invOneMinusT;
                    float saturated = t + oneMinusT * MathF.Tanh(u);
                    buffer[i] = MathF.Sign(s) * saturated;
                }
            }
        }
    }
}
```

---

### 4.5 Implementation: `QualityModeResolver.cs`
**File**: `src/NodeAudioRepeater.Core/Dsp/QualityModeResolver.cs`
```csharp
using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Deterministic format negotiator resolving Manual, AutoWorstSource, and AutoBestSource configurations.
/// </summary>
public sealed class QualityModeResolver : IQualityModeResolver
{
    private static readonly AudioFormat DefaultFallback = AudioFormat.Canonical(48000, 2);

    public AudioFormat Resolve(
        QualityMode mode,
        IReadOnlyList<AudioFormat> sourceFormats,
        AudioFormat? manualFormat = null)
    {
        return mode switch
        {
            QualityMode.Manual => manualFormat ?? DefaultFallback,
            QualityMode.AutoWorstSource => ResolveWorst(sourceFormats, manualFormat),
            QualityMode.AutoBestSource => ResolveBest(sourceFormats, manualFormat),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported QualityMode.")
        };
    }

    private static AudioFormat ResolveWorst(IReadOnlyList<AudioFormat> sources, AudioFormat? fallback)
    {
        if (sources == null || sources.Count == 0)
            return fallback ?? DefaultFallback;

        int minSampleRate = int.MaxValue;
        int minBitDepth = int.MaxValue;
        int minChannels = int.MaxValue;

        for (int i = 0; i < sources.Count; i++)
        {
            var src = sources[i];
            if (src.SampleRate < minSampleRate) minSampleRate = src.SampleRate;
            if (src.BitDepth < minBitDepth) minBitDepth = src.BitDepth;
            if (src.Channels < minChannels) minChannels = src.Channels;
        }

        var encoding = minBitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
        var subFormat = minBitDepth == 32 ? AudioSubFormats.IeeeFloat : AudioSubFormats.Pcm;

        return new AudioFormat(minSampleRate, minBitDepth, minChannels, encoding, subFormat);
    }

    private static AudioFormat ResolveBest(IReadOnlyList<AudioFormat> sources, AudioFormat? fallback)
    {
        if (sources == null || sources.Count == 0)
            return fallback ?? DefaultFallback;

        int maxSampleRate = int.MinValue;
        int maxBitDepth = int.MinValue;
        int maxChannels = int.MinValue;

        for (int i = 0; i < sources.Count; i++)
        {
            var src = sources[i];
            if (src.SampleRate > maxSampleRate) maxSampleRate = src.SampleRate;
            if (src.BitDepth > maxBitDepth) maxBitDepth = src.BitDepth;
            if (src.Channels > maxChannels) maxChannels = src.Channels;
        }

        var encoding = maxBitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;
        var subFormat = maxBitDepth == 32 ? AudioSubFormats.IeeeFloat : AudioSubFormats.Pcm;

        return new AudioFormat(maxSampleRate, maxBitDepth, maxChannels, encoding, subFormat);
    }
}
```

---

## 5. Verification Method

To independently verify the algorithms, performance invariants, and mathematical guarantees, implement and run the following tests in `tests/NodeAudioRepeater.Tests`:

### 5.1 Test Specification: `VolumeSmootherTests.cs`
**File**: `tests/NodeAudioRepeater.Tests/Tier1_Feature/VolumeSmootherTests.cs`
1. `VolumeSmoother_UnityGain_BitExactIdentity`:
   - Fill buffer with sine wave.
   - Run `Process(buffer, 128, 2)` at `Gain = 1.0f`.
   - Assert all output samples match input samples exactly.
2. `VolumeSmoother_BufferLinearRamp_SmoothInterpolationWithoutJumps`:
   - Set initial gain $0.0f$, target gain $2.0f$, $N=100$ frames, $C=1$, constant input sample $1.0f$.
   - Assert sample $n$ equals $\frac{n+1}{100} \times 2.0f$.
   - Assert difference between consecutive samples $|x[n] - x[n-1]|$ is constant $\Delta g = 0.02f$.
3. `VolumeSmoother_MuteEnvelope_CosineRamp_ReachesSilenceAt5ms`:
   - Sample rate $48000\text{ Hz}$, $5\text{ ms} = 240$ frames.
   - Trigger `IsMuted = true`.
   - Process $240$ frames of constant $1.0f$.
   - Assert output at frame 0 is $< 1.0f$, output at frame 239 is $0.0f$, derivative is 0 at both boundaries.
   - Assert subsequent buffer is completely zeroed out by fast path.
4. `VolumeSmoother_UnmuteEnvelope_RestoresPreviousTargetGain`:
   - Set fader `Gain = 1.8f`. Mute until fully silent.
   - Trigger `IsMuted = false`. Process $240$ frames.
   - Assert final frame reaches $1.8f$ smoothly.
5. `VolumeSmoother_RapidMuteToggle_ZeroClicksOrDiscontinuities`:
   - Toggle `IsMuted` true, process 64 frames (mid-ramp), toggle false, process 64 frames.
   - Assert $\max |s[n] - s[n-1]| < 0.05$ across all frames.

### 5.2 Test Specification: `SoftKneePeakLimiterTests.cs`
**File**: `tests/NodeAudioRepeater.Tests/Tier1_Feature/SoftKneePeakLimiterTests.cs`
1. `SoftKneePeakLimiter_BelowThreshold_BitExactIdentity`:
   - Threshold $T = 0.8f$. Feed samples ranging in $[-0.79f, +0.79f]$.
   - Assert output is bit-for-bit identical to input, `HasClipped == false`.
2. `SoftKneePeakLimiter_AboveThreshold_SmoothlyCompressesWithoutHardClip`:
   - Feed peak amplitude $2.0f$ ($+6.02\text{ dB}$).
   - Assert max output sample is strictly $< 1.0f$ and $> 0.8f$.
   - Assert output sample at $2.0f$ is $\approx 0.9999975f$.
   - Assert `HasClipped == true`.
3. `SoftKneePeakLimiter_StereoLinked_PreservesSpatialImage`:
   - Input stereo frame: $L = 1.6f, R = 0.8f$. Channel ratio $\frac{L}{R} = 2.0$.
   - Process with `IsStereoLinked = true`.
   - Assert output channel ratio $\frac{L_{\text{out}}}{R_{\text{out}}} == 2.0$ within floating point epsilon ($10^{-6}$).
4. `SoftKneePeakLimiter_ExtremeGain_StrictCeiling`:
   - Feed extreme amplitudes $+20\text{ dB}$ ($x = 10.0f$) and $+40\text{ dB}$ ($x = 100.0f$).
   - Assert all output values satisfy $|y| < 1.0f$.

### 5.3 Test Specification: `QualityModeResolverTests.cs`
**File**: `tests/NodeAudioRepeater.Tests/Tier1_Feature/QualityModeResolverTests.cs`
1. `QualityModeResolver_AutoWorstSource_ResolvesLowestCommonDenominator`:
   - Sources:
     - Source 1: $44.1\text{ kHz}$, $16\text{-bit}$, $2\text{ ch}$
     - Source 2: $96.0\text{ kHz}$, $24\text{-bit}$, $6\text{ ch}$
     - Source 3: $48.0\text{ kHz}$, $32\text{-bit}$, $1\text{ ch}$
   - Assert resolved format is $44.1\text{ kHz}$, $16\text{-bit PCM}$, $1\text{ ch}$ (Mono).
2. `QualityModeResolver_AutoBestSource_ResolvesHighestFidelity`:
   - Sources: Same 3 sources.
   - Assert resolved format is $96.0\text{ kHz}$, $32\text{-bit Float}$, $6\text{ ch}$ (5.1 Surround).
3. `QualityModeResolver_EmptySources_ReturnsDefaultFallback`:
   - Empty source list.
   - Assert resolved format is $48.0\text{ kHz}$, $32\text{-bit Float}$, $2\text{ ch}$.
4. `QualityModeResolver_Manual_ReturnsSpecifiedFormat`:
   - Mode `QualityMode.Manual`, manual format $88.2\text{ kHz}$, $24\text{-bit}$, $4\text{ ch}$.
   - Assert resolved format matches manual format regardless of incoming sources.

### 5.4 Test Execution Command
Run the test runner to verify compilation and test execution:
```powershell
dotnet test tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj -c Release --logger "console;verbosity=normal"
```
Pass condition: All tests pass with exit code `0`.
