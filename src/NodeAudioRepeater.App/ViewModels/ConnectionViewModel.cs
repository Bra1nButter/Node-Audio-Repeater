using System;
using System.Windows;
using System.Windows.Media;

namespace NodeAudioRepeater.App.ViewModels;

public sealed class ConnectionViewModel : ViewModelBase
{
    private NodePinViewModel _sourcePin;
    private NodePinViewModel _targetPin;
    private double _x1;
    private double _y1;
    private double _x2;
    private double _y2;
    private float _volume = 1.0f;
    private bool _isMuted;
    private bool _isSelected;
    private bool _isHovered;
    private bool _isUpdatingFromStore;

    public string Id { get; }

    public NodePinViewModel SourcePin
    {
        get => _sourcePin;
        private set => _sourcePin = value;
    }

    public NodePinViewModel TargetPin
    {
        get => _targetPin;
        private set => _targetPin = value;
    }

    public Action? OnChanged { get; set; }

    public double X1
    {
        get => _x1;
        set { if (SetProperty(ref _x1, value)) OnPropertyChanged(nameof(BezierPathGeometry)); }
    }

    public double Y1
    {
        get => _y1;
        set { if (SetProperty(ref _y1, value)) OnPropertyChanged(nameof(BezierPathGeometry)); }
    }

    public double X2
    {
        get => _x2;
        set { if (SetProperty(ref _x2, value)) OnPropertyChanged(nameof(BezierPathGeometry)); }
    }

    public double Y2
    {
        get => _y2;
        set { if (SetProperty(ref _y2, value)) OnPropertyChanged(nameof(BezierPathGeometry)); }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            float safe = float.IsNaN(value) ? 0.0f : value;
            float clamped = Math.Clamp(safe, 0.0f, 2.0f);
            if (SetProperty(ref _volume, clamped))
            {
                OnPropertyChanged(nameof(VolumePercentText));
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
                if (!_isUpdatingFromStore)
                    OnChanged?.Invoke();
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool IsHovered
    {
        get => _isHovered;
        set => SetProperty(ref _isHovered, value);
    }

    public Geometry BezierPathGeometry
    {
        get
        {
            double dx = Math.Abs(_x2 - _x1);
            double offset = Math.Max(40.0, dx * 0.5);

            var figure = new PathFigure
            {
                StartPoint = new Point(_x1, _y1),
                IsClosed = false
            };

            var segment = new BezierSegment(
                new Point(_x1 + offset, _y1),
                new Point(_x2 - offset, _y2),
                new Point(_x2, _y2),
                true);

            figure.Segments.Add(segment);

            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            geometry.Freeze();
            return geometry;
        }
    }

    public ConnectionViewModel(string id, NodePinViewModel sourcePin, NodePinViewModel targetPin)
    {
        Id = id ?? Guid.NewGuid().ToString();
        _sourcePin = sourcePin ?? throw new ArgumentNullException(nameof(sourcePin));
        _targetPin = targetPin ?? throw new ArgumentNullException(nameof(targetPin));

        _sourcePin.IsConnected = true;
        _targetPin.IsConnected = true;
        _sourcePin.OnPositionChanged += UpdatePositions;
        _targetPin.OnPositionChanged += UpdatePositions;

        UpdatePositions();
    }

    public void RebindPins(NodePinViewModel newSourcePin, NodePinViewModel newTargetPin)
    {
        if (!ReferenceEquals(_sourcePin, newSourcePin))
        {
            _sourcePin.OnPositionChanged -= UpdatePositions;
            _sourcePin = newSourcePin;
            _sourcePin.IsConnected = true;
            _sourcePin.OnPositionChanged += UpdatePositions;
        }

        if (!ReferenceEquals(_targetPin, newTargetPin))
        {
            _targetPin.OnPositionChanged -= UpdatePositions;
            _targetPin = newTargetPin;
            _targetPin.IsConnected = true;
            _targetPin.OnPositionChanged += UpdatePositions;
        }

        UpdatePositions();
    }

    public void SyncFromDomain(float volume, bool isMuted, NodePinViewModel sourcePin, NodePinViewModel targetPin)
    {
        _isUpdatingFromStore = true;
        try
        {
            RebindPins(sourcePin, targetPin);
            Volume = volume;
            IsMuted = isMuted;
        }
        finally
        {
            _isUpdatingFromStore = false;
        }
    }

    public void DetachPinListeners()
    {
        _sourcePin.OnPositionChanged -= UpdatePositions;
        _targetPin.OnPositionChanged -= UpdatePositions;
    }

    public void UpdatePositions()
    {
        X1 = _sourcePin.X;
        Y1 = _sourcePin.Y;
        X2 = _targetPin.X;
        Y2 = _targetPin.Y;
    }
}