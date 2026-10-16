using System;

namespace NodeAudioRepeater.Engine.Interop;

/// <summary>
/// Thread-safe, reference-counted RAII wrapper for Windows system timer precision.
/// Activates 1ms timer resolution (timeBeginPeriod(1)) when active streams are running
/// and safely restores default OS resolution (timeEndPeriod(1)) when all streams stop.
/// </summary>
public sealed class TimerResolutionScope : IDisposable
{
    private static readonly object _lock = new();
    private static int _activeCount = 0;
    private bool _disposed;

    private TimerResolutionScope()
    {
    }

    /// <summary>
    /// Acquires a 1ms timer resolution lease.
    /// On the first active lease, calls timeBeginPeriod(1).
    /// </summary>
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
                    // Gracefully ignore if winmm.dll is unavailable or mock environment
                }
            }
            _activeCount++;
            return new TimerResolutionScope();
        }
    }

    /// <summary>
    /// Releases the timer resolution lease.
    /// When all active leases are disposed, calls timeEndPeriod(1).
    /// </summary>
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

    /// <summary>
    /// Gets the current number of active timer precision leases.
    /// </summary>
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

    /// <summary>
    /// Resets all leases and restores OS timer resolution. Useful for test cleanup.
    /// </summary>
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
