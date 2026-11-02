using System;

namespace NodeAudioRepeater.App.ViewModels;

public sealed class NodePinViewModel : ViewModelBase
{
    private string _name;
    private double _x;
    private double _y;
    private double _relativeX;
    private double _relativeY;
    private bool _hasMeasuredVisualOffset;
    private bool _isConnected;

    public string PinId { get; }
    public bool IsInput { get; }
    public NodeViewModel OwnerNode { get; }

    public Action? OnPositionChanged { get; set; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public double X
    {
        get => _x;
        set
        {
            if (SetProperty(ref _x, value))
            {
                OnPositionChanged?.Invoke();
            }
        }
    }

    public double Y
    {
        get => _y;
        set
        {
            if (SetProperty(ref _y, value))
            {
                OnPositionChanged?.Invoke();
            }
        }
    }

    public double RelativeX => _relativeX;
    public double RelativeY => _relativeY;
    public bool HasMeasuredVisualOffset => _hasMeasuredVisualOffset;

    public bool IsConnected
    {
        get => _isConnected;
        set => SetProperty(ref _isConnected, value);
    }

    public NodePinViewModel(NodeViewModel owner, string pinId, string name, bool isInput)
    {
        OwnerNode = owner ?? throw new ArgumentNullException(nameof(owner));
        PinId = pinId;
        _name = name;
        IsInput = isInput;
    }

    public void SetVisualRelativeOffset(double relativeX, double relativeY)
    {
        if (double.IsNaN(relativeX) || double.IsInfinity(relativeX) ||
            double.IsNaN(relativeY) || double.IsInfinity(relativeY))
        {
            return;
        }

        _relativeX = relativeX;
        _relativeY = relativeY;
        _hasMeasuredVisualOffset = true;
        UpdateAbsolutePositionFromOwner();
    }

    public void SetFallbackRelativeOffset(double relativeX, double relativeY)
    {
        if (!_hasMeasuredVisualOffset)
        {
            _relativeX = relativeX;
            _relativeY = relativeY;
        }
        UpdateAbsolutePositionFromOwner();
    }

    public void UpdateAbsolutePositionFromOwner()
    {
        X = OwnerNode.X + _relativeX;
        Y = OwnerNode.Y + _relativeY;
    }
}