using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;

namespace NodeAudioRepeater.App.Services;

/// <summary>
/// Reclaims WPF/DirectX UI and cold CLR working-set pages when transitioning to Headless Tray Mode.
/// - When audio is streaming: runs on ThreadPriority.Lowest under SustainedLowLatency GC,
///   waits for MainWindow HWND/D3D teardown, performs one non-blocking Gen2 sweep + single Working Set trim,
///   and immediately pre-touches ALL active audio ring/scratch/WASAPI buffers to prevent audio-thread page faults.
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
        int initialDelayMs = 600)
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
            Priority = ThreadPriority.Lowest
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
                // Non-blocking concurrent Gen2 sweep frees dead MainWindow VisualTree without STW pauses.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);

                if (ct.WaitHandle.WaitOne(350))
                    return;

                // Single clean trim of cold WPF/Direct3D/startup pages, immediately followed by
                // pre-touching all hot audio ring/scratch/WASAPI buffers on this background thread.
                TrimProcessWorkingSet();
                touchHotAudioPages?.Invoke();
                return;
            }

            // Engine is stopped: full LOH compaction + finalizer drain + Working Set trim.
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