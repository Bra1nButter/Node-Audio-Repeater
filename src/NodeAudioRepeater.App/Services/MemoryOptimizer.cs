using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;

namespace NodeAudioRepeater.App.Services;

/// <summary>
/// Reclaims WPF/DirectX UI and cold CLR working-set pages when transitioning to Headless Tray Mode.
/// - When audio is actively streaming: runs strictly non-blocking concurrent Gen2 GC on a low-priority thread,
///   trims cold pages via EmptyWorkingSet, and IMMEDIATELY pre-touches active hot audio pages (~1-3 MB)
///   on the background thread so real-time WASAPI threads suffer ZERO page faults and ZERO stutter.
/// - When audio is stopped: performs full LOH compaction + Working Set trim (~8-15 MB idle footprint).
/// </summary>
public static class MemoryOptimizer
{
    private static readonly object _sync = new();
    private static CancellationTokenSource? _pendingCts;

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSizeEx(
        IntPtr hProcess,
        IntPtr dwMinimumWorkingSetSize,
        IntPtr dwMaximumWorkingSetSize,
        uint flags);

    public static void CancelPendingOptimization()
    {
        lock (_sync)
        {
            if (_pendingCts != null)
            {
                try { _pendingCts.Cancel(); } catch { }
                try { _pendingCts.Dispose(); } catch { }
                _pendingCts = null;
            }
        }
    }

    public static void OptimizeForBackgroundMode(
        bool isAudioEngineRunning = true,
        Action? touchHotAudioPages = null,
        int initialDelayMs = 350)
    {
        CancellationToken token;
        lock (_sync)
        {
            if (_pendingCts != null)
            {
                try { _pendingCts.Cancel(); } catch { }
                try { _pendingCts.Dispose(); } catch { }
            }
            _pendingCts = new CancellationTokenSource();
            token = _pendingCts.Token;
        }

        var thread = new Thread(() => ExecuteTrimWorker(isAudioEngineRunning, touchHotAudioPages, initialDelayMs, token))
        {
            Name = "MemoryOptimizer-TrayTrim",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        };
        thread.Start();
    }

    private static void ExecuteTrimWorker(
        bool isAudioEngineRunning,
        Action? touchHotAudioPages,
        int initialDelayMs,
        CancellationToken ct)
    {
        try
        {
            if (initialDelayMs > 0 && ct.WaitHandle.WaitOne(initialDelayMs))
                return;

            if (isAudioEngineRunning)
            {
                // Pass 1: Non-blocking concurrent Gen2 GC sweeps destroyed MainWindow VisualTree without STW freezes.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);

                if (ct.WaitHandle.WaitOne(250))
                    return;

                // Trim cold WPF / Direct3D / CLR startup pages, then immediately pre-touch hot audio buffers
                // from this background thread so WASAPI threads stay 100% glitch-free.
                TrimProcessWorkingSet();
                touchHotAudioPages?.Invoke();

                // Pass 2: Catch finalized unmanaged WPF/D3D COM wrappers released asynchronously.
                if (ct.WaitHandle.WaitOne(1400))
                    return;

                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
                if (ct.WaitHandle.WaitOne(200))
                    return;

                TrimProcessWorkingSet();
                touchHotAudioPages?.Invoke();
                return;
            }

            // Engine is stopped: safe to perform full LOH compaction + finalizer drain + Working Set trim.
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            if (ct.IsCancellationRequested) return;

            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            TrimProcessWorkingSet();
        }
        catch
        {
        }
    }

    private static void TrimProcessWorkingSet()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            using var currentProcess = Process.GetCurrentProcess();
            IntPtr handle = currentProcess.Handle;
            if (!EmptyWorkingSet(handle))
            {
                SetProcessWorkingSetSizeEx(handle, new IntPtr(-1), new IntPtr(-1), 0);
            }
        }
        catch
        {
        }
    }
}