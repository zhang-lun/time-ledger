using Microsoft.Win32;

namespace TimeLedger.App;

/// <summary>开机自启管理:通过 HKCU 的 Run 注册表项实现(无需管理员权限)。</summary>
public static class AutoStartManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Debug 与 Release 用不同的 value name,避免开发版/正式版互相覆盖开机自启。
    private static string ValueName => AppPaths.AutoStartKey;

    /// <summary>开机自启时传入的参数,程序据此静默启动到托盘(不弹主窗口)。</summary>
    public const string MinimizedArg = "--minimized";

    /// <summary>当前是否已设置开机自启,且指向当前可执行文件。</summary>
    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
        var val = key?.GetValue(ValueName) as string;
        return !string.IsNullOrWhiteSpace(val);
    }

    /// <summary>启用或关闭开机自启。</summary>
    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (key is null) return;
        if (enabled)
        {
            var exe = CurrentExePath();
            if (!string.IsNullOrWhiteSpace(exe))
                key.SetValue(ValueName, $"\"{exe}\" {MinimizedArg}");
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>
    /// 若本版本的开机自启已开启,则把注册表路径刷新为当前真实 exe 路径(自愈)。
    /// 解决"安装位置变化"或"旧路径残留"导致开机找不到程序的问题。
    /// </summary>
    public static void RefreshIfEnabled()
    {
        if (IsEnabled()) SetEnabled(true);
    }

    /// <summary>
    /// 当前进程真实可执行文件路径。用 <see cref="Environment.ProcessPath"/>,
    /// 它对自包含单文件发布版也能正确返回 exe 本身(MainModule.FileName 在单文件下会返回临时解压路径)。
    /// </summary>
    private static string? CurrentExePath()
    {
        var p = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(p)) return p;
        return System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
    }
}
