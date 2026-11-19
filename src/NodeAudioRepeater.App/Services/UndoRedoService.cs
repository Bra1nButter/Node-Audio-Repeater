using System;
using System.Collections.Generic;

namespace NodeAudioRepeater.App.Services;

public sealed record UndoRedoSnapshot(
    string PresetJson,
    int MasterBufferFrameSize,
    bool IsAllSystemDevicesShown,
    string Description,
    bool IsGlobalAutoBuffer = false);

/// <summary>
/// Classic bounded Undo / Redo history manager (default capacity = 30 actions)
/// with time-window coalescing for continuous interactions (e.g. volume faders / typing).
/// </summary>
public sealed class UndoRedoService
{
    public const int DefaultCapacity = 30;
    private static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(600);

    private readonly LinkedList<UndoRedoSnapshot> _undoStack = new();
    private readonly LinkedList<UndoRedoSnapshot> _redoStack = new();
    private UndoRedoSnapshot? _currentSnapshot;
    private string? _lastCoalesceKey;
    private DateTimeOffset _lastCoalesceTime;

    public int MaxCapacity { get; }
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;
    public UndoRedoSnapshot? CurrentSnapshot => _currentSnapshot;

    public UndoRedoService(int maxCapacity = DefaultCapacity)
    {
        if (maxCapacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxCapacity), "History capacity must be positive.");
        MaxCapacity = maxCapacity;
    }

    public void Initialize(UndoRedoSnapshot initialSnapshot)
    {
        ArgumentNullException.ThrowIfNull(initialSnapshot);
        _undoStack.Clear();
        _redoStack.Clear();
        _lastCoalesceKey = null;
        _currentSnapshot = initialSnapshot;
    }

    public bool RecordChange(
        UndoRedoSnapshot newSnapshot,
        string? coalesceKey = null,
        DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(newSnapshot);

        if (_currentSnapshot == null)
        {
            _currentSnapshot = newSnapshot;
            return false;
        }

        if (SnapshotsEqual(_currentSnapshot, newSnapshot))
        {
            return false;
        }

        DateTimeOffset now = timestamp ?? DateTimeOffset.UtcNow;
        bool canCoalesce = !string.IsNullOrEmpty(coalesceKey) &&
                           string.Equals(_lastCoalesceKey, coalesceKey, StringComparison.Ordinal) &&
                           (now - _lastCoalesceTime) <= CoalesceWindow &&
                           _undoStack.Count > 0;

        if (canCoalesce)
        {
            _currentSnapshot = newSnapshot;
            _lastCoalesceTime = now;
            _redoStack.Clear();
            return false;
        }

        _undoStack.AddLast(_currentSnapshot);
        while (_undoStack.Count > MaxCapacity)
        {
            _undoStack.RemoveFirst();
        }

        _redoStack.Clear();
        _currentSnapshot = newSnapshot;
        _lastCoalesceKey = coalesceKey;
        _lastCoalesceTime = now;
        return true;
    }

    public bool TryUndo(out UndoRedoSnapshot? targetSnapshot)
    {
        if (_undoStack.Count == 0)
        {
            targetSnapshot = null;
            return false;
        }

        targetSnapshot = _undoStack.Last!.Value;
        _undoStack.RemoveLast();

        if (_currentSnapshot != null)
        {
            _redoStack.AddLast(_currentSnapshot);
            while (_redoStack.Count > MaxCapacity)
            {
                _redoStack.RemoveFirst();
            }
        }

        _currentSnapshot = targetSnapshot;
        _lastCoalesceKey = null;
        return true;
    }

    public bool TryRedo(out UndoRedoSnapshot? targetSnapshot)
    {
        if (_redoStack.Count == 0)
        {
            targetSnapshot = null;
            return false;
        }

        targetSnapshot = _redoStack.Last!.Value;
        _redoStack.RemoveLast();

        if (_currentSnapshot != null)
        {
            _undoStack.AddLast(_currentSnapshot);
            while (_undoStack.Count > MaxCapacity)
            {
                _undoStack.RemoveFirst();
            }
        }

        _currentSnapshot = targetSnapshot;
        _lastCoalesceKey = null;
        return true;
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        _currentSnapshot = null;
        _lastCoalesceKey = null;
    }

    private static bool SnapshotsEqual(UndoRedoSnapshot a, UndoRedoSnapshot b) =>
        a.MasterBufferFrameSize == b.MasterBufferFrameSize &&
        a.IsGlobalAutoBuffer == b.IsGlobalAutoBuffer &&
        a.IsAllSystemDevicesShown == b.IsAllSystemDevicesShown &&
        string.Equals(a.PresetJson, b.PresetJson, StringComparison.Ordinal);
}