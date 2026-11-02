using System;
using System.Windows;
using System.Windows.Media;

namespace NodeAudioRepeater.App.ViewModels;

public sealed class ConnectionViewModel : ViewModelBase
{
    private double _x1;
    private double _y1;
    private double _x2;
    private double _y2;
    private float _volume = 1.0f;
    private bool _isMuted;
    private bool _isSelected;

    public string Id { get; }
    public NodePinViewModel SourcePin { get; }
    public NodePinViewModel TargetPin { get; }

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
                OnChanged?.Invoke();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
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
        SourcePin = sourcePin ?? throw new ArgumentNullException(nameof(sourcePin));
        TargetPin = targetPin ?? throw new ArgumentNullException(nameof(targetPin));

        SourcePin.IsConnected = true;
        TargetPin.IsConnected = true;

        UpdatePositions();
    }

    public void UpdatePositions()
    {
        X1 = SourcePin.X;
        Y1 = SourcePin.Y;
        X2 = TargetPin.X;
        Y2 = TargetPin.Y;
    }
}