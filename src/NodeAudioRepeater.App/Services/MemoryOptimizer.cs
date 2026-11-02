using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace NodeAudioRepeater.App.Services;

/// <summary>
/// Compacts managed heaps (including Large Object Heap) and trims the OS Working Set
/// when the application transitions into background tray mode.
/// </summary>
public static class MemoryOptimizer
{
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

    public static void OptimizeForBackgroundMode()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

            if (OperatingSystem.IsWindows())
            {
                using var currentProcess = Process.GetCurrentProcess();
                IntPtr handle = currentProcess.Handle;
                try
                {
                    SetProcessWorkingSetSizeEx(handle, new IntPtr(-1), new IntPtr(-1), 0);
                }
                catch
                {
                }

                try
                {
                    EmptyWorkingSet(handle);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }
}