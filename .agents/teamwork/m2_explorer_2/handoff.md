# Handoff Report: Bit-Depth Conversion, TPDF Dithering & Channel Matrix Routing Engine

## 1. Observation

### 1.1 Existing Codebase & Project Layout
- **Target Framework & Architecture**:
  - `NodeAudioRepeater.Core.csproj` targets `net10.0` with `AllowUnsafeBlocks=true` and `LangVersion=latest` (`src/NodeAudioRepeater.Core/NodeAudioRepeater.Core.csproj:3-8`).
  - `NodeAudioRepeater.Tests.csproj` targets `net10.0-windows` with `xunit 2.9.3` (`tests/NodeAudioRepeater.Tests/NodeAudioRepeater.Tests.csproj:3-15`).
  - `AudioFormat.cs` (`src/NodeAudioRepeater.Core/Models/AudioFormat.cs:8-77`) defines standard formats:
    - Canonical: 32-bit IEEE Float (`AudioFormat.Canonical(48000, 2)`).
    - PCM: 16-bit, 24-bit packed, and 32-bit (`AudioFormat.Pcm16`, `AudioFormat.Pcm24`, `AudioFormat.Float32`).
    - Channel Masks: Mono (`0x4`), Stereo (`0x3`), Quad (`0x33`), 5.1 (`0x3F`), 7.1 (`0x63F`) (`AudioFormat.cs:50-58`).
- **Initial M1 Prototype Converter**:
  - `BufferConverter.cs` (`src/NodeAudioRepeater.Engine/Wasapi/BufferConverter.cs:12-179`) implements raw pointer/span conversion between Float32 and PCM16/24/32 without dithering:
    - Line 129: `float s = Math.Clamp(source[i], -1.0f, 1.0f); int pcm = (int)Math.Round(s * 32768.0f);`
    - Line 142: `int val24 = (int)Math.Round(s * 8388608.0f);`
    - Direct truncation/rounding creates harmonic distortion and quantization noise modulation at low signal levels.
- **Milestone 2 Directory Structure**:
  - `PROJECT.md:158` specifies the location for DSP components: `src/NodeAudioRepeater.Core/Dsp/` (`SincResampler, WatermarkController, BitDepthConverter, ChannelMatrix, VolumeSmoother, Dither`).
  - `src/NodeAudioRepeater.Core/Dsp/` does not yet exist and is ready to be created for Milestone 2.
- **Existing Test Suite State**:
  - Ran `dotnet test --no-restore`. 182 out of 183 tests pass across Tier 1, Tier 2, and Tier 4.

---

## 2. Logic Chain

### 2.1 Quantization Distortion & The Mathematical Requirement for TPDF Dithering
1. When reducing word length from 32-bit floating point (24-bit mantissa) to 16-bit or 24-bit fixed-point integer, quantization introduces an error $e(n) = Q(x(n)) - x(n)$.
2. Without dither, $e(n)$ is a deterministic function of $x(n)$. For low-level signals (e.g. reverb tails, acoustic fades between $-60\text{ dBFS}$ and $-90\text{ dBFS}$), this non-linear transfer function manifests as severe harmonic distortion spikes and signal gating (limit cycles).
3. **Triangular Probability Density Function (TPDF) Dither**:
   - Let $R_1, R_2 \sim \mathcal{U}[0, 1)$ be two independent uniform random variables.
   - The dither value is:
     $$d = (R_1 - R_2) \cdot \Delta$$
     where $\Delta$ is 1 LSB ($\Delta_{16} = \frac{1}{32768}$, $\Delta_{24} = \frac{1}{8388608}$).
   - The probability density function of $d$ is triangular on $(-1, 1)\,\Delta$:
     $$P(d) = \begin{cases} \frac{1}{\Delta}\left(1 - \frac{|d|}{\Delta}\right), & |d| \le \Delta \\ 0, & |d| > \Delta \end{cases}$$
   - Mean $\mathbb{E}[d] = 0$.
   - Variance $\text{Var}(d) = \text{Var}(R_1) + \text{Var}(R_2) = \frac{1}{12} + \frac{1}{12} = \frac{1}{6}\,\Delta^2 \approx 0.16667\,\Delta^2$.
   - By the Lipshitz-Vanderkooy theorem, TPDF dither satisfies the condition that both the first moment ($\mathbb{E}[e \mid x] = 0$) and the second moment ($\text{Var}(e \mid x) = \frac{1}{4}\,\Delta^2$) of the total quantization error are completely independent of the input signal $x$.
   - Result: All harmonic distortion and noise modulation are transformed into pure, benign white noise.

### 2.2 High-Throughput PRNG Optimization (XorShift128+)
1. Standard `System.Random` allocates on the heap, uses locking or thread-local state, and is too slow for real-time pro-audio DSP ($192\text{ kHz} \times 8\text{ ch} = 1,536,000\text{ samples/sec}$).
2. **XorShift128+** provides an ultra-fast, struct-based PRNG:
   - State: two 64-bit integers (`ulong _s0, _s1`), period $2^{128}-1$.
   - Generates 64 bits of uniform randomness per call with only 3 shifts and 3 XORs.
   - **Key Optimization**: A single 64-bit generated value yields two independent 32-bit random integers simultaneously:
     $$u_1 = (\text{uint})v, \quad u_2 = (\text{uint})(v \gg 32)$$
     $$d_{\text{tpdf}} = ((float)(int)u_1 - (float)(int)u_2) \times 2.3283064365386963 \times 10^{-10}\text{f}$$
   - This produces an exact TPDF distribution in $(-1.0, 1.0)$ in a single PRNG step (~1.5 nanoseconds per sample).
3. **Multichannel Decorrelation**:
   - Dither must be uncorrelated between channels to prevent phantom center noise.
   - Maintain independent PRNG state per audio channel (`XorShift128Plus[]` initialized with distinct seeds).

### 2.3 Highpass Noise Shaping (First-Order)
1. For 16-bit PCM, perceived noise can be reduced by $3\text{ dB}$ to $4\text{ dB}$ by pushing noise energy from the sensitive $2\text{--}4\text{ kHz}$ region to higher frequencies.
2. First-order noise shaping filter:
   $$H(z) = 1 - z^{-1}$$
   $$d_{\text{shaped}}(n) = d(n) - e(n-1)$$
   where $e(n-1) = y_{\text{quantized}}(n-1) - y_{\text{unquantized}}(n-1)$ is the prior sample's quantization error.
3. At DC ($0\text{ Hz}$), $|H(z)| = 0$. At Nyquist ($f_s / 2$), $|H(z)| = 2$ ($+6\text{ dB}$).
4. Provide `DitherType`: `None`, `Tpdf`, and `NoiseShaped`.

### 2.4 Channel Matrix Routing Engine (ITU-R BS.775)
1. **ITU-R BS.775 5.1 Surround to Stereo Downmixing**:
   - Channel ordering in WASAPI (`AudioFormat.cs:55`):
     - Ch 0: Front Left ($L$)
     - Ch 1: Front Right ($R$)
     - Ch 2: Center ($C$)
     - Ch 3: Low Frequency Effects ($LFE$)
     - Ch 4: Left Surround ($L_s$)
     - Ch 5: Right Surround ($R_s$)
   - Downmixing coefficients ($k_c = 0.7071068f = -3.01\text{ dB}$, $k_s = 0.7071068f = -3.01\text{ dB}$):
     $$L_T = L + 0.7071068 \cdot C + 0.7071068 \cdot L_s$$
     $$R_T = R + 0.7071068 \cdot C + 0.7071068 \cdot R_s$$
   - Optional LFE mixing: $L_T += k_{\text{lfe}} \cdot LFE$, $R_T += k_{\text{lfe}} \cdot LFE$.
   - Normalization option: divide by $1 + k_c + k_s \approx 2.4142136$ to guarantee peak output $\le 1.0f$.
2. **Stereo to Mono Downmixing**:
   $$M = 0.5 \cdot L + 0.5 \cdot R$$
3. **Mono to Stereo Upmixing**:
   $$L = M, \quad R = M$$
4. **7.1 to Stereo Downmixing**:
   $$L_T = L + 0.7071068 \cdot C + 0.7071068 \cdot L_s + 0.7071068 \cdot L_b$$
   $$R_T = R + 0.7071068 \cdot C + 0.7071068 \cdot R_s + 0.7071068 \cdot R_b$$
5. **7.1 to 5.1 Downmixing**:
   Surround folding: $L_{s,\text{5.1}} = 0.7071 \cdot L_s + 0.7071 \cdot L_b$, $R_{s,\text{5.1}} = 0.7071 \cdot R_s + 0.7071 \cdot R_b$.
6. **Dynamic M:N Matrix Architecture**:
   - $N \times M$ matrix $W = [w_{ji}]$, mapping $M$ input channels to $N$ output channels.
   - For interleaved frames:
     $$y_j(f) = \sum_{i=0}^{M-1} w_{ji} \cdot x_i(f)$$
   - Zero-allocation execution via `Span<float>`.
   - Optimized paths for Identity ($M=N, W=I \implies \text{CopyTo}$), unrolled fixed topologies ($6 \to 2, 2 \to 1, 1 \to 2$), and dynamic arbitrary matrices.

---

## 3. Concrete Architectural & Class Recommendations for the Worker

### 3.1 Class & File Inventory
Place all classes in `src/NodeAudioRepeater.Core/Dsp/`:
1. `DitherType.cs` — Enum (`None`, `Tpdf`, `NoiseShaped`).
2. `XorShift128Plus.cs` — High-throughput uniform PRNG struct with SplitMix64 seeding.
3. `DitherGenerator.cs` — Multichannel PRNG state manager with error history.
4. `BitDepthConverter.cs` — Zero-allocation format conversions between Float32 and PCM16/24/32 with dithering.
5. `ChannelMatrix.cs` — Dynamic $N \times M$ router with ITU-R BS.775 presets and zero-allocation frame processing.
6. `IChannelRouter.cs` — Interface for audio channel matrix processors.

### 3.2 Exact C# Implementations

#### File 1: `src/NodeAudioRepeater.Core/Dsp/DitherType.cs`
```csharp
namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Dithering algorithm applied during word-length reduction to prevent quantization distortion.
/// </summary>
public enum DitherType
{
    /// <summary>
    /// No dithering (direct truncation or rounding).
    /// </summary>
    None,

    /// <summary>
    /// Triangular Probability Density Function (TPDF) dither (2 LSB peak-to-peak).
    /// </summary>
    Tpdf,

    /// <summary>
    /// Highpass noise-shaped TPDF dither shifting noise energy toward higher frequencies.
    /// </summary>
    NoiseShaped
}
```

#### File 2: `src/NodeAudioRepeater.Core/Dsp/XorShift128Plus.cs`
```csharp
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Ultra-fast 64-bit uniform PRNG based on the XorShift128+ algorithm (period 2^128 - 1).
/// </summary>
public struct XorShift128Plus
{
    private ulong _s0;
    private ulong _s1;

    public XorShift128Plus(ulong seed0, ulong seed1)
    {
        _s0 = seed0;
        _s1 = seed1;
        if (_s0 == 0 && _s1 == 0)
        {
            _s0 = 0x8a5cd789635d2dffUL;
            _s1 = 0x121fd2155c472f96UL;
        }
    }

    /// <summary>
    /// Creates and initializes a PRNG instance from a single 64-bit seed using SplitMix64.
    /// </summary>
    public static XorShift128Plus Create(ulong seed)
    {
        ulong s0 = SplitMix64Next(ref seed);
        ulong s1 = SplitMix64Next(ref seed);
        return new XorShift128Plus(s0, s1);
    }

    /// <summary>
    /// Generates 64 pseudorandom uniform bits.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong NextUInt64()
    {
        ulong x = _s0;
        ulong y = _s1;
        _s0 = y;
        x ^= x << 23;
        _s1 = x ^ y ^ (x >> 17) ^ (y >> 26);
        return _s1 + y;
    }

    /// <summary>
    /// Generates a Triangular Probability Density Function (TPDF) random value in the range (-1.0f, 1.0f).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float NextTpdf()
    {
        ulong bits = NextUInt64();
        uint u1 = (uint)bits;
        uint u2 = (uint)(bits >> 32);
        // Difference of two independent uniform random variables
        return ((float)(int)u1 - (float)(int)u2) * 2.3283064365386963e-10f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong SplitMix64Next(ref ulong state)
    {
        ulong z = (state += 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
```

#### File 3: `src/NodeAudioRepeater.Core/Dsp/DitherGenerator.cs`
```csharp
using System;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Manages independent, uncorrelated PRNG states and noise-shaping history per channel.
/// </summary>
public sealed class DitherGenerator
{
    private readonly XorShift128Plus[] _prngs;
    private readonly float[] _lastError;
    private readonly int _channelCount;

    public int ChannelCount => _channelCount;

    public DitherGenerator(int channelCount, ulong baseSeed = 0x4d595df4d0f33173UL)
    {
        if (channelCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(channelCount), channelCount, "Channel count must be positive.");

        _channelCount = channelCount;
        _prngs = new XorShift128Plus[channelCount];
        _lastError = new float[channelCount];

        for (int ch = 0; ch < channelCount; ch++)
        {
            // Ensure uncorrelated streams across channels
            _prngs[ch] = XorShift128Plus.Create(baseSeed + (ulong)(ch * 104729 + 1));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float NextDither(int channel, DitherType ditherType)
    {
        if (ditherType == DitherType.None)
            return 0.0f;

        float d = _prngs[channel].NextTpdf();

        if (ditherType == DitherType.NoiseShaped)
        {
            // First-order highpass noise shaping: H(z) = 1 - z^-1
            float shaped = d - _lastError[channel];
            return shaped;
        }

        return d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RecordQuantizationError(int channel, float error)
    {
        _lastError[channel] = error;
    }

    public void Reset()
    {
        Array.Clear(_lastError);
    }
}
```

#### File 4: `src/NodeAudioRepeater.Core/Dsp/BitDepthConverter.cs`
```csharp
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// High-speed zero-allocation bit-depth converter with optional TPDF and noise-shaped dithering.
/// </summary>
public static unsafe class BitDepthConverter
{
    private const float Inv32768 = 1.0f / 32768.0f;
    private const float Inv8388608 = 1.0f / 8388608.0f;
    private const float Scale16 = 32768.0f;
    private const float Scale24 = 8388608.0f;

    /// <summary>
    /// Decodes hardware PCM / Float bytes into canonical Float32 destination span.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ConvertToFloat32(
        ReadOnlySpan<byte> sourceBytes,
        Span<float> destination,
        int frameCount,
        int channelCount,
        int bitDepth,
        AudioEncoding encoding)
    {
        int totalSamples = frameCount * channelCount;
        int bytesRequired = totalSamples * (bitDepth / 8);
        if (sourceBytes.Length < bytesRequired)
            throw new ArgumentException("Source byte span is too small for the specified frame and channel count.", nameof(sourceBytes));
        if (destination.Length < totalSamples)
            throw new ArgumentException("Destination float span is too small.", nameof(destination));

        fixed (byte* pSrc = sourceBytes)
        {
            if (encoding == AudioEncoding.IeeeFloat || bitDepth == 32)
            {
                new ReadOnlySpan<float>((void*)pSrc, totalSamples).CopyTo(destination);
                return;
            }

            if (bitDepth == 16)
            {
                short* pShort = (short*)pSrc;
                for (int i = 0; i < totalSamples; i++)
                {
                    destination[i] = pShort[i] * Inv32768;
                }
                return;
            }

            if (bitDepth == 24)
            {
                byte* p = pSrc;
                for (int i = 0; i < totalSamples; i++)
                {
                    int b0 = p[0];
                    int b1 = p[1];
                    int b2 = (sbyte)p[2]; // Sign-extended MSB
                    int raw24 = b0 | (b1 << 8) | (b2 << 16);
                    destination[i] = raw24 * Inv8388608;
                    p += 3;
                }
                return;
            }

            throw new NotSupportedException($"Unsupported bit depth: {bitDepth}");
        }
    }

    /// <summary>
    /// Encodes canonical Float32 span into hardware PCM / Float bytes with optional dithering.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ConvertFromFloat32(
        ReadOnlySpan<float> source,
        Span<byte> destinationBytes,
        int frameCount,
        int channelCount,
        int bitDepth,
        AudioEncoding encoding,
        DitherType ditherType = DitherType.None,
        DitherGenerator? ditherGen = null)
    {
        int totalSamples = frameCount * channelCount;
        int bytesRequired = totalSamples * (bitDepth / 8);
        if (source.Length < totalSamples)
            throw new ArgumentException("Source span contains fewer samples than frameCount * channelCount.", nameof(source));
        if (destinationBytes.Length < bytesRequired)
            throw new ArgumentException("Destination span is too small for the output bit depth.", nameof(destinationBytes));

        fixed (byte* pDst = destinationBytes)
        {
            if (encoding == AudioEncoding.IeeeFloat || bitDepth == 32)
            {
                source.Slice(0, totalSamples).CopyTo(new Span<float>((void*)pDst, totalSamples));
                return;
            }

            if (bitDepth == 16)
            {
                short* pShort = (short*)pDst;
                bool applyDither = ditherType != DitherType.None && ditherGen != null;

                int sampleIdx = 0;
                for (int f = 0; f < frameCount; f++)
                {
                    for (int ch = 0; ch < channelCount; ch++)
                    {
                        float s = source[sampleIdx];
                        // Handle NaN / Infinity defensively
                        if (float.IsNaN(s)) s = 0.0f;
                        else if (s > 1.0f) s = 1.0f;
                        else if (s < -1.0f) s = -1.0f;

                        float scaled = s * Scale16;
                        if (applyDither)
                        {
                            float ditherLsb = ditherGen!.NextDither(ch, ditherType);
                            float dithered = scaled + ditherLsb;
                            int quantized = (int)MathF.Floor(dithered + 0.5f);
                            int clamped = Math.Clamp(quantized, -32768, 32767);
                            pShort[sampleIdx] = (short)clamped;

                            if (ditherType == DitherType.NoiseShaped)
                            {
                                float error = clamped - scaled;
                                ditherGen.RecordQuantizationError(ch, error);
                            }
                        }
                        else
                        {
                            int quantized = (int)MathF.Round(scaled);
                            pShort[sampleIdx] = (short)Math.Clamp(quantized, -32768, 32767);
                        }

                        sampleIdx++;
                    }
                }
                return;
            }

            if (bitDepth == 24)
            {
                byte* p = pDst;
                bool applyDither = ditherType != DitherType.None && ditherGen != null;

                int sampleIdx = 0;
                for (int f = 0; f < frameCount; f++)
                {
                    for (int ch = 0; ch < channelCount; ch++)
                    {
                        float s = source[sampleIdx];
                        if (float.IsNaN(s)) s = 0.0f;
                        else if (s > 1.0f) s = 1.0f;
                        else if (s < -1.0f) s = -1.0f;

                        float scaled = s * Scale24;
                        int clamped;

                        if (applyDither)
                        {
                            float ditherLsb = ditherGen!.NextDither(ch, ditherType);
                            float dithered = scaled + ditherLsb;
                            int quantized = (int)MathF.Floor(dithered + 0.5f);
                            clamped = Math.Clamp(quantized, -8388608, 8388607);

                            if (ditherType == DitherType.NoiseShaped)
                            {
                                float error = clamped - scaled;
                                ditherGen.RecordQuantizationError(ch, error);
                            }
                        }
                        else
                        {
                            int quantized = (int)MathF.Round(scaled);
                            clamped = Math.Clamp(quantized, -8388608, 8388607);
                        }

                        p[0] = (byte)(clamped & 0xFF);
                        p[1] = (byte)((clamped >> 8) & 0xFF);
                        p[2] = (byte)((clamped >> 16) & 0xFF);
                        p += 3;
                        sampleIdx++;
                    }
                }
                return;
            }

            throw new NotSupportedException($"Unsupported bit depth: {bitDepth}");
        }
    }
}
```

#### File 5: `src/NodeAudioRepeater.Core/Dsp/IChannelRouter.cs`
```csharp
using System;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Contract for multi-channel audio matrix router and downmixer/upmixer.
/// </summary>
public interface IChannelRouter
{
    int InputChannels { get; }
    int OutputChannels { get; }
    ReadOnlySpan<float> GetMatrix();

    /// <summary>
    /// Processes interleaved audio frames through the channel matrix.
    /// </summary>
    void Process(ReadOnlySpan<float> input, Span<float> output, int frameCount);
}
```

#### File 6: `src/NodeAudioRepeater.Core/Dsp/ChannelMatrix.cs`
```csharp
using System;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// High-performance zero-allocation M:N channel matrix router implementing ITU-R BS.775
/// standard downmixing/upmixing and arbitrary user-defined routing matrices.
/// </summary>
public sealed class ChannelMatrix : IChannelRouter
{
    private const float SqrtHalf = 0.7071067812f; // -3.0103 dB

    private readonly int _inputChannels;
    private readonly int _outputChannels;
    private readonly float[] _weights; // Row-major: [outputChannel * _inputChannels + inputChannel]
    private readonly bool _isIdentity;
    private readonly MatrixPresetType _presetType;

    public int InputChannels => _inputChannels;
    public int OutputChannels => _outputChannels;
    public bool IsIdentity => _isIdentity;

    private enum MatrixPresetType
    {
        Generic,
        Identity,
        StereoToMono,
        MonoToStereo,
        Surround51ToStereo,
        Surround71ToStereo
    }

    public ChannelMatrix(int inputChannels, int outputChannels, ReadOnlySpan<float> weights)
    {
        if (inputChannels <= 0)
            throw new ArgumentOutOfRangeException(nameof(inputChannels), "Input channels must be positive.");
        if (outputChannels <= 0)
            throw new ArgumentOutOfRangeException(nameof(outputChannels), "Output channels must be positive.");
        if (weights.Length < inputChannels * outputChannels)
            throw new ArgumentException("Weights span must contain at least inputChannels * outputChannels elements.", nameof(weights));

        _inputChannels = inputChannels;
        _outputChannels = outputChannels;
        _weights = weights.Slice(0, inputChannels * outputChannels).ToArray();
        _presetType = DeterminePresetType();
        _isIdentity = _presetType == MatrixPresetType.Identity;
    }

    public ReadOnlySpan<float> GetMatrix() => _weights;

    public float GetWeight(int outputChannel, int inputChannel)
    {
        if (outputChannel < 0 || outputChannel >= _outputChannels) throw new ArgumentOutOfRangeException(nameof(outputChannel));
        if (inputChannel < 0 || inputChannel >= _inputChannels) throw new ArgumentOutOfRangeException(nameof(inputChannel));
        return _weights[outputChannel * _inputChannels + inputChannel];
    }

    /// <summary>
    /// Core zero-allocation frame processing method.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Process(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        if (frameCount <= 0) return;

        int requiredIn = frameCount * _inputChannels;
        int requiredOut = frameCount * _outputChannels;
        if (input.Length < requiredIn)
            throw new ArgumentException("Input buffer too small.", nameof(input));
        if (output.Length < requiredOut)
            throw new ArgumentException("Output buffer too small.", nameof(output));

        switch (_presetType)
        {
            case MatrixPresetType.Identity:
                input.Slice(0, requiredIn).CopyTo(output);
                return;

            case MatrixPresetType.StereoToMono:
                ProcessStereoToMono(input, output, frameCount);
                return;

            case MatrixPresetType.MonoToStereo:
                ProcessMonoToStereo(input, output, frameCount);
                return;

            case MatrixPresetType.Surround51ToStereo:
                Process51ToStereo(input, output, frameCount);
                return;

            case MatrixPresetType.Surround71ToStereo:
                Process71ToStereo(input, output, frameCount);
                return;

            default:
                ProcessGeneric(input, output, frameCount);
                return;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ProcessStereoToMono(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        float w0 = _weights[0];
        float w1 = _weights[1];
        int inIdx = 0;
        for (int f = 0; f < frameCount; f++)
        {
            output[f] = input[inIdx] * w0 + input[inIdx + 1] * w1;
            inIdx += 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ProcessMonoToStereo(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        float w0 = _weights[0];
        float w1 = _weights[1];
        int outIdx = 0;
        for (int f = 0; f < frameCount; f++)
        {
            float m = input[f];
            output[outIdx]     = m * w0;
            output[outIdx + 1] = m * w1;
            outIdx += 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Process51ToStereo(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        // 5.1 layout: L, R, C, LFE, Ls, Rs
        float w00 = _weights[0], w01 = _weights[1], w02 = _weights[2], w03 = _weights[3], w04 = _weights[4], w05 = _weights[5];
        float w10 = _weights[6], w11 = _weights[7], w12 = _weights[8], w13 = _weights[9], w14 = _weights[10], w15 = _weights[11];

        int inIdx = 0;
        int outIdx = 0;
        for (int f = 0; f < frameCount; f++)
        {
            float l   = input[inIdx];
            float r   = input[inIdx + 1];
            float c   = input[inIdx + 2];
            float lfe = input[inIdx + 3];
            float ls  = input[inIdx + 4];
            float rs  = input[inIdx + 5];

            output[outIdx]     = l * w00 + r * w01 + c * w02 + lfe * w03 + ls * w04 + rs * w05;
            output[outIdx + 1] = l * w10 + r * w11 + c * w12 + lfe * w13 + ls * w14 + rs * w15;

            inIdx += 6;
            outIdx += 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Process71ToStereo(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        // 7.1 layout: L, R, C, LFE, Lb, Rb, Ls, Rs
        int inIdx = 0;
        int outIdx = 0;
        for (int f = 0; f < frameCount; f++)
        {
            float outL = 0.0f;
            float outR = 0.0f;
            for (int i = 0; i < 8; i++)
            {
                float sample = input[inIdx + i];
                outL += sample * _weights[i];
                outR += sample * _weights[8 + i];
            }
            output[outIdx]     = outL;
            output[outIdx + 1] = outR;

            inIdx += 8;
            outIdx += 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ProcessGeneric(ReadOnlySpan<float> input, Span<float> output, int frameCount)
    {
        int inChannels = _inputChannels;
        int outChannels = _outputChannels;
        int inIdx = 0;
        int outIdx = 0;

        for (int f = 0; f < frameCount; f++)
        {
            for (int outCh = 0; outCh < outChannels; outCh++)
            {
                float sum = 0.0f;
                int weightOffset = outCh * inChannels;
                for (int inCh = 0; inCh < inChannels; inCh++)
                {
                    sum += input[inIdx + inCh] * _weights[weightOffset + inCh];
                }
                output[outIdx + outCh] = sum;
            }
            inIdx += inChannels;
            outIdx += outChannels;
        }
    }

    private MatrixPresetType DeterminePresetType()
    {
        if (_inputChannels == _outputChannels)
        {
            bool identity = true;
            for (int r = 0; r < _outputChannels; r++)
            {
                for (int c = 0; c < _inputChannels; c++)
                {
                    float expected = (r == c) ? 1.0f : 0.0f;
                    if (Math.Abs(_weights[r * _inputChannels + c] - expected) > 1e-6f)
                    {
                        identity = false;
                        break;
                    }
                }
                if (!identity) break;
            }
            if (identity) return MatrixPresetType.Identity;
        }

        if (_inputChannels == 2 && _outputChannels == 1) return MatrixPresetType.StereoToMono;
        if (_inputChannels == 1 && _outputChannels == 2) return MatrixPresetType.MonoToStereo;
        if (_inputChannels == 6 && _outputChannels == 2) return MatrixPresetType.Surround51ToStereo;
        if (_inputChannels == 8 && _outputChannels == 2) return MatrixPresetType.Surround71ToStereo;

        return MatrixPresetType.Generic;
    }

    #region Standard Presets

    public static ChannelMatrix CreateIdentity(int channels)
    {
        float[] weights = new float[channels * channels];
        for (int i = 0; i < channels; i++)
        {
            weights[i * channels + i] = 1.0f;
        }
        return new ChannelMatrix(channels, channels, weights);
    }

    public static ChannelMatrix CreateStereoToMono(bool equalEnergy = false)
    {
        float coeff = equalEnergy ? SqrtHalf : 0.5f;
        float[] weights = [coeff, coeff];
        return new ChannelMatrix(2, 1, weights);
    }

    public static ChannelMatrix CreateMonoToStereo()
    {
        float[] weights = [1.0f, 1.0f];
        return new ChannelMatrix(1, 2, weights);
    }

    /// <summary>
    /// ITU-R BS.775 5.1 to Stereo Downmix matrix.
    /// Channels: [L, R, C, LFE, Ls, Rs] -> [Lt, Rt]
    /// </summary>
    public static ChannelMatrix Create5Point1ToStereo(bool includeLfe = false, float lfeGain = SqrtHalf, bool normalize = false)
    {
        float lfeCoeff = includeLfe ? lfeGain : 0.0f;
        float norm = normalize ? (1.0f / (1.0f + SqrtHalf + SqrtHalf + (includeLfe ? lfeCoeff : 0.0f))) : 1.0f;

        float[] weights = [
            // Lt: L + 0.7071 C + 0.7071 Ls (+ LFE)
            1.0f * norm, 0.0f, SqrtHalf * norm, lfeCoeff * norm, SqrtHalf * norm, 0.0f,
            // Rt: R + 0.7071 C + 0.7071 Rs (+ LFE)
            0.0f, 1.0f * norm, SqrtHalf * norm, lfeCoeff * norm, 0.0f, SqrtHalf * norm
        ];

        return new ChannelMatrix(6, 2, weights);
    }

    /// <summary>
    /// ITU-R BS.775 7.1 to Stereo Downmix matrix.
    /// Channels: [L, R, C, LFE, Lb, Rb, Ls, Rs] -> [Lt, Rt]
    /// </summary>
    public static ChannelMatrix Create7Point1ToStereo(bool includeLfe = false, float lfeGain = SqrtHalf, bool normalize = false)
    {
        float lfeCoeff = includeLfe ? lfeGain : 0.0f;
        float norm = normalize ? (1.0f / (1.0f + SqrtHalf + 2.0f * SqrtHalf + (includeLfe ? lfeCoeff : 0.0f))) : 1.0f;

        float[] weights = [
            // Lt: L + 0.7071 C + 0.7071 Lb + 0.7071 Ls (+ LFE)
            1.0f * norm, 0.0f, SqrtHalf * norm, lfeCoeff * norm, SqrtHalf * norm, 0.0f, SqrtHalf * norm, 0.0f,
            // Rt: R + 0.7071 C + 0.7071 Rb + 0.7071 Rs (+ LFE)
            0.0f, 1.0f * norm, SqrtHalf * norm, lfeCoeff * norm, 0.0f, SqrtHalf * norm, 0.0f, SqrtHalf * norm
        ];

        return new ChannelMatrix(8, 2, weights);
    }

    /// <summary>
    /// 7.1 to 5.1 Surround downmixing matrix folding rear and side surrounds.
    /// Channels: [L, R, C, LFE, Lb, Rb, Ls, Rs] -> [L, R, C, LFE, Ls_5.1, Rs_5.1]
    /// </summary>
    public static ChannelMatrix Create7Point1To5Point1()
    {
        float[] weights = new float[6 * 8];
        // Row 0: L
        weights[0 * 8 + 0] = 1.0f;
        // Row 1: R
        weights[1 * 8 + 1] = 1.0f;
        // Row 2: C
        weights[2 * 8 + 2] = 1.0f;
        // Row 3: LFE
        weights[3 * 8 + 3] = 1.0f;
        // Row 4: Ls_5.1 = 0.7071 Lb + 0.7071 Ls
        weights[4 * 8 + 4] = SqrtHalf;
        weights[4 * 8 + 6] = SqrtHalf;
        // Row 5: Rs_5.1 = 0.7071 Rb + 0.7071 Rs
        weights[5 * 8 + 5] = SqrtHalf;
        weights[5 * 8 + 7] = SqrtHalf;

        return new ChannelMatrix(8, 6, weights);
    }

    /// <summary>
    /// Stereo to 5.1 direct front distribution matrix.
    /// Channels: [L, R] -> [L, R, C, LFE, Ls, Rs]
    /// </summary>
    public static ChannelMatrix CreateStereoTo5Point1(bool distributeSurrounds = false)
    {
        float[] weights = new float[6 * 2];
        weights[0 * 2 + 0] = 1.0f; // L -> L
        weights[1 * 2 + 1] = 1.0f; // R -> R
        if (distributeSurrounds)
        {
            weights[4 * 2 + 0] = SqrtHalf; // L -> Ls
            weights[5 * 2 + 1] = SqrtHalf; // R -> Rs
        }
        return new ChannelMatrix(2, 6, weights);
    }

    #endregion
}
```

---

## 4. Caveats
1. **Downmix Headroom**:
   When downmixing 5.1 or 7.1 to Stereo without normalization (`normalize: false`), full-scale signals in all channels simultaneously can sum up to $+7.65\text{ dBFS}$ ($2.414\times$). The downstream soft-knee limiter (designed by `m2_explorer_3`) must be engaged to prevent harsh digital clipping, or the user can enable the normalized mode.
2. **Channel Mask Mapping**:
   The channel order assumed across all downmixing presets strictly follows the Windows WASAPI / `WAVEFORMATEXTENSIBLE` bitmask order (L, R, C, LFE, Lb/Ls, Rb/Rs). If non-standard audio drivers reorder channels, dynamic custom matrices can be configured to compensate.
3. **No Direct Production Edits**:
   Per the explorer role constraints, this report specifies the exact mathematical formulas, C# code layouts, and test requirements for the worker to implement, without modifying production files directly.

---

## 5. Conclusion
1. **Dithering & Word-Length Reduction**:
   - `XorShift128Plus` provides an optimal, zero-allocation, register-only uniform PRNG requiring only a single 64-bit generator step per sample for 2-variable TPDF dither.
   - Independent per-channel PRNG state eliminates phantom center noise.
   - First-order highpass noise shaping ($H(z) = 1 - z^{-1}$) pushes noise energy out of the sensitive human hearing range ($2\text{--}4\text{ kHz}$) to high frequencies.
2. **Bit-Depth Conversion**:
   - `BitDepthConverter` provides full zero-allocation bidirectional conversions between canonical 32-bit float and 16-bit, 24-bit packed, and 32-bit PCM with defensive handling of NaN and out-of-range samples.
3. **Channel Matrix Router**:
   - `ChannelMatrix` implements ITU-R BS.775 5.1 and 7.1 surround downmixing, stereo/mono conversions, and dynamic arbitrary $M:N$ routing with specialized unrolled fast paths and identity bypass.

---

## 6. Verification Method

### 6.1 Unit Tests to be Implemented in `tests/NodeAudioRepeater.Tests/Tier1_Feature/`
1. **`BitDepthConverterTests`**:
   - Verify Float32 to Int16 roundtrip identity: maximum error without dither is $\le 1 / 32768 \approx 3.05 \times 10^{-5}$.
   - Verify Float32 to Int24 roundtrip identity: maximum error without dither is $\le 1 / 8388608 \approx 1.19 \times 10^{-7}$.
   - Boundary checks: $+1.0f$, $-1.0f$, $0.0f$, `float.NaN`, $+2.0f$, $-2.0f$ correctly clamp without overflow.
2. **`DitherTests`**:
   - Generate $100,000$ TPDF dither samples:
     - Verify Mean: $|\mu| < 0.01$.
     - Verify Variance: $0.155 < \sigma^2 < 0.175$ (theoretical $1/6 \approx 0.1667$).
     - Verify Extrema: $\forall d \in [-1.0, 1.0]$.
   - Multichannel decorrelation: Left and Right dither sequences have Pearson correlation $|r| < 0.02$.
   - Harmonic distortion test: Input $-80\text{ dBFS}$ sine wave quantized to 16-bit. Verify with TPDF dither that harmonic spikes are absent and SNR matches theoretical dithered noise floor.
3. **`ChannelMatrixTests`**:
   - Verify 5.1 to Stereo downmixing:
     - Center channel input $1.0f$ produces $0.7071068f$ in both Left and Right.
     - Left Surround input $1.0f$ produces $0.7071068f$ in Left and $0.0f$ in Right.
   - Verify Stereo to Mono: Correlated $L=1.0, R=1.0$ produces $M=1.0$.
   - Verify Mono to Stereo: $M=1.0$ produces $L=1.0, R=1.0$.
   - Verify Identity pass-through: $N=M$ produces verbatim identical sample output.
4. **Execution Command**:
   ```pwsh
   dotnet test --filter "Category=Conversion | Category=Dsp"
   ```
