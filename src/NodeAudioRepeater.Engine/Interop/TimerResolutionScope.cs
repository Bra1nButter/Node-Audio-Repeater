using System;

namespace NodeAudioRepeater.Engine.Interop;

/// <summary>
/// Thread-safe, reference-counted RAII wrapper for Windows system timer precision.
/// </summary>
public sealed class TimerResolutionScope : IDisposable
{
    private static readonly object _lock = new();
    private static int _activeCount;
    private bool _disposed;

    private TimerResolutionScope()
    {
    }

    public static TimerResolutionScope Acquire()
    {
        lock (_lock)
        {
            if (_activeCount == 0 && OperatingSystem.IsWindows())
            {
                try
                {
                    NativeMethods.TimeBeginPeriod(1);
                }
                catch
                {
                }
            }
            _activeCount++;
            return new TimerResolutionScope();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (!_disposed)
            {
                _disposed = true;
                _activeCount--;
                if (_activeCount == 0 && OperatingSystem.IsWindows())
                {
                    try
                    {
                        NativeMethods.TimeEndPeriod(1);
                    }
                    catch
                    {
                    }
                }
                else if (_activeCount < 0)
                {
                    _activeCount = 0;
                }
            }
        }
    }

    public static int ActiveLeaseCount
    {
        get
        {
            lock (_lock)
            {
                return _activeCount;
            }
        }
    }

    public static void Reset()
    {
        lock (_lock)
        {
            if (_activeCount > 0 && OperatingSystem.IsWindows())
            {
                try { NativeMethods.TimeEndPeriod(1); } catch { }
            }
            _activeCount = 0;
        }
    }
}