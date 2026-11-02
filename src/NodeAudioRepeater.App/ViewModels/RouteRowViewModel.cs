using System;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.ViewModels;

public sealed class RouteRowViewModel : ViewModelBase
{
    private string _sourceNodeId;
    private string _sourceName;
    private string _targetNodeId;
    private string _targetName;
    private float _volume = 1.0f;
    private bool _isMuted;
    private int _sampleRate = 48000;
    private int _bitDepth = 32;
    private int _channels = 2;
    private int _bufferFrames = 128;
    private AudioNodeType _targetNodeType = AudioNodeType.Mixer;
    private QualityMode _qualityMode = QualityMode.AutoBestSource;
    private bool _isUpdatingFromStore;

    public string ConnectionId { get; }
    public Action? OnChanged { get; set; }
    public Action<RouteRowViewModel>? OnDeleteRequested { get; set; }

    public string SourceNodeId
    {
        get => _sourceNodeId;
        set => SetProperty(ref _sourceNodeId, value);
    }

    public string SourceName
    {
        get => _sourceName;
        set => SetProperty(ref _sourceName, value);
    }

    public string TargetNodeId
    {
        get => _targetNodeId;
        set => SetProperty(ref _targetNodeId, value);
    }

    public string TargetName
    {
        get => _targetName;
        set => SetProperty(ref _targetName, value);
    }

    public float Volume
    {
        get => _volume;
        set
        {
            float safe = float.IsNaN(value) ? 0f : value;
            float clamped = Math.Clamp(safe, 0.0f, 2.0f);
            if (SetProperty(ref _volume, clamped))
            {
                OnPropertyChanged(nameof(VolumePercentText));
                OnPropertyChanged(nameof(StatusText));
                if (!_isUpdatingFromStore)
                    OnChanged?.Invoke();
            }
        }
    }

    public string VolumePercentText => $"{(int)Math.Round(_volume * 100)}%";

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (SetProperty(ref _isMuted, value))
            {
                OnPropertyChanged(nameof(StatusText));
                if (!_isUpdatingFromStore)
                    OnChanged?.Invoke();
            }
        }
    }

    public int SampleRate
    {
        get => _sampleRate;
        set
        {
            if (SetProperty(ref _sampleRate, value))
            {
                OnPropertyChanged(nameof(FormatText));
                OnPropertyChanged(nameof(LatencyText));
            }
        }
    }

    public int BitDepth
    {
        get => _bitDepth;
        set
        {
            if (SetProperty(ref _bitDepth, value))
                OnPropertyChanged(nameof(FormatText));
        }
    }

    public int Channels
    {
        get => _channels;
        set
        {
            if (SetProperty(ref _channels, value))
                OnPropertyChanged(nameof(FormatText));
        }
    }

    public string FormatText => $"{_sampleRate / 1000.0:0.#} kHz / {_bitDepth}-bit / {(_channels == 1 ? "Mono" : _channels == 2 ? "Stereo" : $"{_channels}ch")}";

    public int BufferFrames
    {
        get => _bufferFrames;
        set
        {
            if (SetProperty(ref _bufferFrames, value))
            {
                OnPropertyChanged(nameof(LatencyText));
            }
        }
    }

    public string LatencyText => $"{((double)_bufferFrames / Math.Max(1, _sampleRate) * 1000.0):0.0} ms ({_bufferFrames}f)";

    public AudioNodeType TargetNodeType
    {
        get => _targetNodeType;
        set
        {
            if (SetProperty(ref _targetNodeType, value))
                OnPropertyChanged(nameof(QualityModeText));
        }
    }

    public QualityMode QualityMode
    {
        get => _qualityMode;
        set
        {
            if (SetProperty(ref _qualityMode, value))
                OnPropertyChanged(nameof(QualityModeText));
        }
    }

    public string QualityModeText => _targetNodeType != AudioNodeType.Mixer
        ? "Аппаратный"
        : _qualityMode switch
        {
            QualityMode.AutoWorstSource => "Авто (худший)",
            QualityMode.AutoBestSource => "Авто (лучший)",
            _ => "Вручную"
        };

    public string StatusText => _isMuted ? "Мутирован" : _volume <= 0.001f ? "0% Громкости" : "Активен";

    public RelayCommand ToggleMuteCommand { get; }
    public RelayCommand ResetVolumeCommand { get; }
    public RelayCommand DeleteCommand { get; }

    public RouteRowViewModel(string connectionId, string sourceId, string sourceName, string targetId, string targetName)
    {
        ConnectionId = connectionId;
        _sourceNodeId = sourceId;
        _sourceName = sourceName;
        _targetNodeId = targetId;
        _targetName = targetName;

        ToggleMuteCommand = new RelayCommand(() => IsMuted = !IsMuted);
        ResetVolumeCommand = new RelayCommand(() => Volume = 1.0f);
        DeleteCommand = new RelayCommand(() => OnDeleteRequested?.Invoke(this));
    }

    public void SyncFromDomain(
        string sourceName,
        string targetName,
        float volume,
        bool isMuted,
        int sampleRate,
        int bitDepth,
        int channels,
        int bufferFrames,
        AudioNodeType targetNodeType,
        QualityMode qualityMode)
    {
        _isUpdatingFromStore = true;
        try
        {
            SourceName = sourceName;
            TargetName = targetName;
            Volume = volume;
            IsMuted = isMuted;
            SampleRate = sampleRate;
            BitDepth = bitDepth;
            Channels = channels;
            BufferFrames = bufferFrames;
            TargetNodeType = targetNodeType;
            QualityMode = qualityMode;
        }
        finally
        {
            _isUpdatingFromStore = false;
        }
    }
}