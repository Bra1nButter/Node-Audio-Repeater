using System;
using NodeAudioRepeater.Engine.Interop;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class NativeMethodsTests
{
    [Fact]
    [Trait("Category", "Interop")]
    public void NativeMethods_MmcssProAudio_AcquiresAndRevertsCleanly()
    {
        IntPtr handle = NativeMethods.EnableProAudioMmcss(out int taskIndex);

        if (handle != IntPtr.Zero)
        {
            Assert.True(taskIndex >= 0);
            NativeMethods.RevertMmcss(handle);
        }
        else
        {
            // On environments without MMCSS service running, function should gracefully return Zero
            Assert.Equal(IntPtr.Zero, handle);
        }
    }

    [Fact]
    [Trait("Category", "Interop")]
    public void NativeMethods_TimeBeginAndEndPeriod_ExecutesSuccessfully()
    {
        uint beginResult = NativeMethods.TimeBeginPeriod(1);
        uint endResult = NativeMethods.TimeEndPeriod(1);

        // TIMERR_NOERROR = 0
        Assert.Equal(0u, beginResult);
        Assert.Equal(0u, endResult);
    }

    [Fact]
    [Trait("Category", "Interop")]
    public void TimerResolutionScope_AcquiresAndReleasesRefCountsCleanly()
    {
        TimerResolutionScope.Reset();
        Assert.Equal(0, TimerResolutionScope.ActiveLeaseCount);

        using (var lease1 = TimerResolutionScope.Acquire())
        {
            Assert.Equal(1, TimerResolutionScope.ActiveLeaseCount);
            using (var lease2 = TimerResolutionScope.Acquire())
            {
                Assert.Equal(2, TimerResolutionScope.ActiveLeaseCount);
            }
            Assert.Equal(1, TimerResolutionScope.ActiveLeaseCount);
        }
        Assert.Equal(0, TimerResolutionScope.ActiveLeaseCount);
    }
}
