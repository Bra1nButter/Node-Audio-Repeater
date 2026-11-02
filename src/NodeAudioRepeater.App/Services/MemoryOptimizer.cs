using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace NodeAudioRepeater.App.Services;

/// <summary>
/// Manages memory optimization when transitioning into background tray mode.
/// When real-time audio is streaming, uses strictly non-blocking concurrent GC and avoids
/// EmptyWorkingSet so that active WASAPI ring buffers and DSP pages never suffer page faults or STW pauses.
/// </summary>
public static class MemoryOptimizer
{
    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    public static void OptimizeForBackgroundMode(bool isAudioEngineRunning = true)
    {
        if (isAudioEngineRunning)
        {
            // Audio engine is actively streaming low-latency buffers:
            // Run a non-blocking, non-compacting background GC on a thread-pool thread
            // and DO NOT evict physical Working Set pages, preventing page faults and audio stutter.
            _ = Task.Run(() =>
            {
                try
                {
                    GC.Collect(1, GCCollectionMode.Optimized, blocking: false, compacting: false);
                }
                catch
                {
                }
            });
            return;
        }

        // Audio engine is stopped: safe to compact heaps and trim unused UI working set pages in background.
        _ = Task.Run(() =>
        {
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: true);

                if (OperatingSystem.IsWindows())
                {
                    using var currentProcess = Process.GetCurrentProcess();
                    EmptyWorkingSet(currentProcess.Handle);
                }
            }
            catch
            {
            }
        });
    }
}