using System;

namespace NodeAudioRepeater.App.ViewModels;

public sealed class NodePinViewModel : ViewModelBase
{
    private double _x;
    private double _y;
    private bool _isConnected;

    public string PinId { get; }
    public string Name { get; }
    public bool IsInput { get; }
    public NodeViewModel OwnerNode { get; }

    public double X
    {
        get => _x;
        set => SetProperty(ref _x, value);
    }

    public double Y
    {
        get => _y;
        set => SetProperty(ref _y, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        set => SetProperty(ref _isConnected, value);
    }

    public NodePinViewModel(NodeViewModel owner, string pinId, string name, bool isInput)
    {
        OwnerNode = owner ?? throw new ArgumentNullException(nameof(owner));
        PinId = pinId;
        Name = name;
        IsInput = isInput;
    }
}
