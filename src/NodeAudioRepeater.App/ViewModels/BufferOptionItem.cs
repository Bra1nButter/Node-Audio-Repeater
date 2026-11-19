using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.ViewModels;

/// <summary>
/// Value-equatable ComboBox option for Global and Per-Node buffer selectors (Общий / Авто / 64..2048).
/// </summary>
public sealed class BufferOptionItem : IEquatable<BufferOptionItem>
{
    public static readonly BufferOptionItem GlobalOption = new(NodeBufferMode.Global, null, "Общий");
    public static readonly BufferOptionItem AutoOption = new(NodeBufferMode.Auto, null, "Авто");

    public static readonly IReadOnlyList<BufferOptionItem> GlobalOptions =
    [
        AutoOption,
        new BufferOptionItem(NodeBufferMode.Manual, 64, "64"),
        new BufferOptionItem(NodeBufferMode.Manual, 128, "128"),
        new BufferOptionItem(NodeBufferMode.Manual, 256, "256"),
        new BufferOptionItem(NodeBufferMode.Manual, 512, "512"),
        new BufferOptionItem(NodeBufferMode.Manual, 1024, "1024"),
        new BufferOptionItem(NodeBufferMode.Manual, 2048, "2048")
    ];

    public static readonly IReadOnlyList<BufferOptionItem> NodeOptions =
    [
        GlobalOption,
        AutoOption,
        new BufferOptionItem(NodeBufferMode.Manual, 64, "64"),
        new BufferOptionItem(NodeBufferMode.Manual, 128, "128"),
        new BufferOptionItem(NodeBufferMode.Manual, 256, "256"),
        new BufferOptionItem(NodeBufferMode.Manual, 512, "512"),
        new BufferOptionItem(NodeBufferMode.Manual, 1024, "1024"),
        new BufferOptionItem(NodeBufferMode.Manual, 2048, "2048")
    ];

    public NodeBufferMode Mode { get; }
    public int? FrameSize { get; }
    public string DisplayName { get; }

    public BufferOptionItem(NodeBufferMode mode, int? frameSize, string displayName)
    {
        Mode = mode;
        FrameSize = frameSize;
        DisplayName = displayName;
    }

    public static BufferOptionItem ForGlobal(bool isAuto, int frameSize)
    {
        if (isAuto) return AutoOption;
        foreach (var opt in GlobalOptions)
        {
            if (opt.Mode == NodeBufferMode.Manual && opt.FrameSize == frameSize)
                return opt;
        }
        int snapped = AutoBufferPolicy.SnapUpToStandardSize(frameSize);
        foreach (var opt in GlobalOptions)
        {
            if (opt.Mode == NodeBufferMode.Manual && opt.FrameSize == snapped)
                return opt;
        }
        return GlobalOptions[1];
    }

    public static BufferOptionItem ForNode(NodeBufferMode mode, int manualFrameSize)
    {
        if (mode == NodeBufferMode.Global) return GlobalOption;
        if (mode == NodeBufferMode.Auto) return AutoOption;

        foreach (var opt in NodeOptions)
        {
            if (opt.Mode == NodeBufferMode.Manual && opt.FrameSize == manualFrameSize)
                return opt;
        }
        int snapped = AutoBufferPolicy.SnapUpToStandardSize(manualFrameSize);
        foreach (var opt in NodeOptions)
        {
            if (opt.Mode == NodeBufferMode.Manual && opt.FrameSize == snapped)
                return opt;
        }
        return GlobalOption;
    }

    public bool Equals(BufferOptionItem? other) =>
        other is not null && Mode == other.Mode && FrameSize == other.FrameSize;

    public override bool Equals(object? obj) => Equals(obj as BufferOptionItem);

    public override int GetHashCode() => HashCode.Combine(Mode, FrameSize);

    public override string ToString() => DisplayName;
}