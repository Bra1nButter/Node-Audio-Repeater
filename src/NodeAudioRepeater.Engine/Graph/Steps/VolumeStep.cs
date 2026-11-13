using System;
using System.Threading;
using NodeAudioRepeater.Core.Dsp;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Applies anti-click volume gain smoothing ([0.0, 2.0] for devices, [0.0, 4.0] / 400% for repeaters),
/// soft-knee peak limiting, and optional sub-audible Keep-Alive pilot tone injection (18 Hz @ -46 dBFS) after peak metering.
/// </summary>
public sealed class VolumeStep : IGraphExecutionStep
{
    /// <summary>
    /// Sub-audible 18 Hz frequency (below the 20 Hz human hearing threshold).
    /// </summary>
    public const double KeepAliveFrequencyHz = 18.0;

    /// <summary>
    /// -46.02 dBFS amplitude (0.005f, ~164 LSB in 16-bit PCM, ~41,943 LSB in 24-bit PCM):
    /// 20x stronger (+26 dB louder) than -72 dBFS so hardware standby detectors on active speakers,
    /// soundbars, Bluetooth receivers, and optical DACs reliably stay awake, while remaining sub-audible at 18 Hz.
    /// </summary>
    public const float KeepAliveAmplitude = 0.005f;

    private readonly IVolumeController _volumeController;
    private readonly IPeakLimiter? _peakLimiter;
    private readonly int _slot;
    private readonly int _channels;
    private float _envelopePeak;
    private float _maxPeakSinceLastPoll;
    private volatile bool _enableKeepAlive;
    private double _keepAlivePhase;

    public string StepName { get; }
    public IVolumeController Controller => _volumeController;
    public float LastPeak => Volatile.Read(ref _maxPeakSinceLastPoll);

    public bool EnableKeepAlive
    {
        get => _enableKeepAlive;
        set => _enableKeepAlive = value;
    }

    public VolumeStep(
        string entityName,
        IVolumeController volumeController,
        IPeakLimiter? peakLimiter,
        int slot,
        int channels,
        bool enableKeepAlive = false)
    {
        StepName = $"Volume:{entityName}";
        _volumeController = volumeController ?? throw new ArgumentNullException(nameof(volumeController));
        _peakLimiter = peakLimiter;
        _slot = slot;
        _channels = Math.Max(1, channels);
        _enableKeepAlive = enableKeepAlive;
    }

    public void Execute(GraphExecutionContext context)
    {
        int frames = context.GetSlotFrames(_slot);
        int maxFrames = context.Pool.SlotCapacityFloats / _channels;
        if (frames > maxFrames) frames = maxFrames;

        int totalSamples = frames * _channels;
        Span<float> buffer = context.Pool.GetSlot(_slot, totalSamples);

        _volumeController.Process(buffer, frames, _channels);
        _peakLimiter?.Process(buffer, frames, _channels);

        // 1. Measure true signal peak BEFORE adding the sub-audible keep-alive pilot tone
        // so the visual VU meter only reflects actual audio.
        float blockPeak = 0f;
        for (int i = 0; i < totalSamples; i++)
        {
            float abs = MathF.Abs(buffer[i]);
            if (abs > blockPeak) blockPeak = abs;
        }

        if (float.IsNaN(blockPeak)) blockPeak = 0f;
        else if (blockPeak > 4.0f) blockPeak = 4.0f;

        int sampleRate = Math.Max(8000, _volumeController.SampleRate);
        float decayCoeff = MathF.Exp(-frames / (sampleRate * 0.12f));

        if (blockPeak >= _envelopePeak)
        {
            _envelopePeak = blockPeak;
        }
        else
        {
            _envelopePeak *= decayCoeff;
            if (_envelopePeak < 0.0001f) _envelopePeak = 0f;
        }

        float currentMax = Volatile.Read(ref _maxPeakSinceLastPoll);
        float candidate = MathF.Max(blockPeak, _envelopePeak);
        if (candidate >= currentMax)
        {
            Volatile.Write(ref _maxPeakSinceLastPoll, candidate);
        }

        // 2. Inject phase-continuous 18 Hz (-46 dBFS) Keep-Alive pilot tone when active and unmuted
        if (_enableKeepAlive && !_volumeController.IsMuted)
        {
            double phaseStep = (2.0 * Math.PI * KeepAliveFrequencyHz) / sampleRate;
            double phase = _keepAlivePhase;
            int idx = 0;

            for (int f = 0; f < frames; f++)
            {
                float pilot = (float)Math.Sin(phase) * KeepAliveAmplitude;
                phase += phaseStep;
                if (phase >= 2.0 * Math.PI)
                {
                    phase -= 2.0 * Math.PI;
                }

                for (int ch = 0; ch < _channels; ch++)
                {
                    buffer[idx++] += pilot;
                }
            }

            _keepAlivePhase = phase;
        }
    }

    public float ConsumePeak()
    {
        float peak = Volatile.Read(ref _maxPeakSinceLastPoll);
        Volatile.Write(ref _maxPeakSinceLastPoll, _envelopePeak);
        return peak;
    }
}