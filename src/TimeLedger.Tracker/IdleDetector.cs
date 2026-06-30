using TimeLedger.Tracker.Native;

namespace TimeLedger.Tracker;

/// <summary>基于 GetLastInputInfo 的系统空闲检测。</summary>
public static class IdleDetector
{
    /// <summary>返回距离最近一次键鼠输入的时长。</summary>
    public static TimeSpan GetIdleTime()
    {
        var info = new NativeMethods.LASTINPUTINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.LASTINPUTINFO>(),
        };
        if (!NativeMethods.GetLastInputInfo(ref info))
            return TimeSpan.Zero;

        var idleMs = (uint)Environment.TickCount - info.dwTime;
        return TimeSpan.FromMilliseconds(idleMs);
    }
}
