using System;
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
    private QualityMode _qualityMode = QualityMode.Manual;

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
            float clamped = Math.Clamp(value, 0.0f, 2.0f);
            if (SetProperty(ref _volume, clamped))
            {
                OnPropertyChanged(nameof(VolumePercentText));
                OnPropertyChanged(nameof(StatusText));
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
                OnChanged?.Invoke();
            }
        }
    }

    public int SampleRate
    {
        get => _sampleRate;
        set => SetProperty(ref _sampleRate, value);
    }

    public int BitDepth
    {
        get => _bitDepth;
        set => SetProperty(ref _bitDepth, value);
    }

    public int Channels
    {
        get => _channels;
        set => SetProperty(ref _channels, value);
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

    public string LatencyText => $"{((double)_bufferFrames / _sampleRate * 1000.0):0.0} ms ({_bufferFrames}f)";

    public QualityMode QualityMode
    {
        get => _qualityMode;
        set => SetProperty(ref _qualityMode, value);
    }

    public string QualityModeText => _qualityMode switch
    {
        QualityMode.AutoWorstSource => "Авто (худший)",
        QualityMode.AutoBestSource => "Авто (лучший)",
        _ => "Вручную"
    };

    public string StatusText => _isMuted ? "Мутирован" : _volume <= 0.001f ? "0% Громкости" : "Активен";

    public RelayCommand DeleteCommand { get; }

    public RouteRowViewModel(string connectionId, string sourceId, string sourceName, string targetId, string targetName)
    {
        ConnectionId = connectionId;
        _sourceNodeId = sourceId;
        _sourceName = sourceName;
        _targetNodeId = targetId;
        _targetName = targetName;

        DeleteCommand = new RelayCommand(() => OnDeleteRequested?.Invoke(this));
    }
}
