using System;
using System.Runtime.InteropServices;

namespace NodeAudioRepeater.Engine.Interop;

public enum AvrtPriority
{
    Low = -1,
    Normal = 0,
    High = 1,
    Critical = 2
}

public static class NativeMethods
{
    private const string AvrtDll = "avrt.dll";
    private const string WinMmDll = "winmm.dll";

    [DllImport(AvrtDll, SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr AvSetMmThreadCharacteristics(string taskName, ref int taskIndex);

    [DllImport(AvrtDll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

    [DllImport(AvrtDll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AvSetMmThreadPriority(IntPtr avrtHandle, AvrtPriority priority);

    [DllImport(WinMmDll, EntryPoint = "timeBeginPeriod", SetLastError = true)]
    public static extern uint TimeBeginPeriod(uint uMilliseconds);

    [DllImport(WinMmDll, EntryPoint = "timeEndPeriod", SetLastError = true)]
    public static extern uint TimeEndPeriod(uint uMilliseconds);

    /// <summary>
    /// Safely elevates the current thread to MMCSS Pro Audio real-time scheduling.
    /// Gracefully degrades if MMCSS is unavailable.
    /// </summary>
    public static IntPtr EnableProAudioMmcss(out int taskIndex)
    {
        taskIndex = 0;
        try
        {
            IntPtr handle = AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
            if (handle != IntPtr.Zero)
            {
                AvSetMmThreadPriority(handle, AvrtPriority.High);
            }
            return handle;
        }
        catch
        {
            taskIndex = 0;
            return IntPtr.Zero;
        }
    }

    /// <summary>
    /// Safely reverts MMCSS thread priority.
    /// </summary>
    public static void RevertMmcss(IntPtr handle)
    {
        if (handle != IntPtr.Zero)
        {
            try
            {
                AvRevertMmThreadCharacteristics(handle);
            }
            catch
            {
            }
        }
    }
}
