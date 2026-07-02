using System.Runtime.InteropServices;
using TimeLedger.Tracker.Native;

namespace TimeLedger.Tracker;

/// <summary>
/// 检测「当前前台程序」是否在发声,用于区分「人离开」与「在看/听前台的视频音乐」。
/// 只统计属于前台进程(按 PID,或与前台同一可执行文件路径的多进程应用)的音频会话:
/// 后台标签页/后台程序即使在放声音也不算,从而不会把「人离开」误判为「在场」。
/// </summary>
public static class AudioMonitor
{
    // 会话峰值高于此值即认为在发声(避开极小的底噪/浮点误差)。
    private const float PeakThreshold = 0.001f;

    /// <summary>前台程序当前是否在发声;任何异常(无设备/无会话等)按"无声音"处理。</summary>
    public static bool IsForegroundAudioPlaying()
    {
        // 取前台窗口所属进程及其可执行文件路径(多进程应用按路径归并)。
        var fgWnd = NativeMethods.GetForegroundWindow();
        if (fgWnd == IntPtr.Zero) return false;
        NativeMethods.GetWindowThreadProcessId(fgWnd, out var fgPid);
        if (fgPid == 0) return false;
        var fgPath = NativeMethods.GetProcessPath((int)fgPid);

        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? manager = null;
        IAudioSessionEnumerator? sessions = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            // eRender = 0(输出),eConsole = 0。
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device is null)
                return false;

            var mgrIid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref mgrIid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out var mgrObj) != 0 || mgrObj is null)
                return false;
            manager = (IAudioSessionManager2)mgrObj;

            if (manager.GetSessionEnumerator(out sessions) != 0 || sessions is null)
                return false;
            if (sessions.GetCount(out var count) != 0)
                return false;

            for (var i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out var sessionObj) != 0 || sessionObj is null)
                    continue;
                try
                {
                    var ctl = (IAudioSessionControl2)sessionObj;
                    if (ctl.GetProcessId(out var pid) != 0 || pid == 0)
                        continue;   // pid==0 为系统声音会话,跳过

                    // 只认前台进程:PID 相同,或与前台是同一可执行文件(浏览器等多进程应用)。
                    var belongsToForeground = pid == fgPid
                        || (fgPath is not null &&
                            string.Equals(NativeMethods.GetProcessPath((int)pid), fgPath, StringComparison.OrdinalIgnoreCase));
                    if (!belongsToForeground)
                        continue;

                    var meter = (IAudioMeterInformation)sessionObj;
                    if (meter.GetPeakValue(out var peak) == 0 && peak > PeakThreshold)
                        return true;
                }
                finally
                {
                    Marshal.ReleaseComObject(sessionObj);
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (sessions is not null) Marshal.ReleaseComObject(sessions);
            if (manager is not null) Marshal.ReleaseComObject(manager);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }
}

// 以下为 Core Audio(MMDevice / AudioSession)COM 互操作声明。
// 仅声明用到的方法;未用到的前置方法用占位符占住 vtable 槽位(COM vtable 按声明顺序映射,与参数无关)。

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumerator { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int streamFlags, out IntPtr sessionControl);
    [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int streamFlags, out IntPtr audioVolume);
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
}

[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    // 前 11 个方法(IAudioSessionControl 的 9 个 + IAudioSessionControl2 的前 2 个)用占位符占位。
    [PreserveSig] int NotImpl0();
    [PreserveSig] int NotImpl1();
    [PreserveSig] int NotImpl2();
    [PreserveSig] int NotImpl3();
    [PreserveSig] int NotImpl4();
    [PreserveSig] int NotImpl5();
    [PreserveSig] int NotImpl6();
    [PreserveSig] int NotImpl7();
    [PreserveSig] int NotImpl8();
    [PreserveSig] int NotImpl9();
    [PreserveSig] int NotImpl10();
    [PreserveSig] int GetProcessId(out uint pid);
}

[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioMeterInformation
{
    [PreserveSig] int GetPeakValue(out float peak);
}
