using System.Diagnostics;
using System.Text;
using TimeLedger.Tracker.Native;

namespace TimeLedger.Tracker;

/// <summary>当前前台窗口对应的进程信息快照。</summary>
public sealed record ForegroundInfo(
    uint ProcessId,
    string ExeName,
    string? ExePath,
    string? WindowTitle,
    string? FileDescription,
    string? Company,
    string? ProductName,
    long StartTicks)
{
    /// <summary>
    /// 归一化指纹:优先 company+product+exeName,退化到 exeName+description,再退化到 exePath。
    /// </summary>
    public string Fingerprint => AppFingerprint.Compute(Company, ProductName, FileDescription, ExeName, ExePath);
}

/// <summary>读取前台窗口及其进程指纹信息。</summary>
public static class ProcessFingerprinter
{
    /// <summary>获取当前前台窗口的进程信息;失败返回 null。</summary>
    public static ForegroundInfo? Capture()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return null;

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return Build(proc, GetWindowTitle(hwnd));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 枚举所有"带主窗口"的进程(即已打开、未关闭的应用,含最小化)。
    /// 用于统计后台时长。
    /// </summary>
    public static IReadOnlyList<ForegroundInfo> EnumerateWindowed()
    {
        var list = new List<ForegroundInfo>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.MainWindowHandle == IntPtr.Zero) continue;
                var info = Build(proc, null);
                if (info is not null) list.Add(info);
            }
            catch
            {
                // 进程已退出或访问受限,忽略。
            }
            finally
            {
                proc.Dispose();
            }
        }
        return list;
    }

    /// <summary>
    /// 枚举需要计时的进程:所有「带主窗口」的(含最小化),外加命中 <paramref name="alwaysPathsLower"/>
    /// 的「无窗口」进程(关注/ALWAYS 应用)。这样纯后台、从不弹窗的关注程序也能被统计。
    /// 为避免对每个无窗口进程都取完整路径,先用进程名(小写、无扩展)做廉价预筛。
    /// </summary>
    public static IReadOnlyList<ForegroundInfo> EnumerateTracked(IReadOnlySet<string> alwaysPathsLower)
    {
        HashSet<string>? alwaysNames = null;
        if (alwaysPathsLower.Count > 0)
        {
            alwaysNames = new HashSet<string>();
            foreach (var p in alwaysPathsLower)
                alwaysNames.Add(System.IO.Path.GetFileNameWithoutExtension(p));
        }

        var list = new List<ForegroundInfo>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.MainWindowHandle == IntPtr.Zero)
                {
                    // 无窗口进程:仅当命中关注(名字预筛 → 完整路径确认)才纳入。
                    if (alwaysNames is null) continue;
                    if (!alwaysNames.Contains(proc.ProcessName.ToLowerInvariant())) continue;
                    var path = NativeMethods.GetProcessPath(proc.Id);
                    if (path is null || !alwaysPathsLower.Contains(path.ToLowerInvariant())) continue;
                }
                var info = Build(proc, null);
                if (info is not null) list.Add(info);
            }
            catch
            {
                // 进程已退出或访问受限,忽略。
            }
            finally
            {
                proc.Dispose();
            }
        }
        return list;
    }

    private static ForegroundInfo? Build(Process proc, string? windowTitle)
    {
        string exeName;
        string? exePath = null, fileDescription = null, company = null, productName = null;
        long startTicks = 0;
        try
        {
            exeName = proc.ProcessName + ".exe";
            try
            {
                // 进程启动时间作为进程身份的一部分,用于识别 PID 复用(避免把新进程错认成旧应用)。
                startTicks = proc.StartTime.ToUniversalTime().Ticks;
            }
            catch
            {
                // 部分进程(高权限/系统)无法读取启动时间,退化为 0(不参与复用校验)。
            }
            try
            {
                // 优先用 QueryFullProcessImageName(跨位数/后台进程更可靠),退化到 MainModule。
                exePath = NativeMethods.GetProcessPath(proc.Id) ?? proc.MainModule?.FileName;
                if (exePath is not null)
                {
                    // 版本信息按路径缓存,避免每次采样都读文件(支撑高频采样)。
                    var vi = VersionCache.GetOrAdd(exePath, ReadVersionInfo);
                    fileDescription = vi.Description;
                    company = vi.Company;
                    productName = vi.Product;
                }
            }
            catch
            {
                // 访问受限(如更高权限进程),退化到仅进程名。
            }
        }
        catch
        {
            return null;
        }

        return new ForegroundInfo((uint)proc.Id, exeName, exePath, windowTitle,
            fileDescription, company, productName, startTicks);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string? Description, string? Company, string? Product)> VersionCache = new();

    private static (string? Description, string? Company, string? Product) ReadVersionInfo(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return (NullIfEmpty(info.FileDescription), NullIfEmpty(info.CompanyName), NullIfEmpty(info.ProductName));
        }
        catch
        {
            return (null, null, null);
        }
    }

    private static string? GetWindowTitle(IntPtr hwnd)
    {
        var len = NativeMethods.GetWindowTextLength(hwnd);
        if (len <= 0) return null;
        var sb = new StringBuilder(len + 1);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return NullIfEmpty(sb.ToString());
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
