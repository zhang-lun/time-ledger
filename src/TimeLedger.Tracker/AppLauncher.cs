using System.Diagnostics;
using TimeLedger.Core.Data;
using TimeLedger.Core.Models;

namespace TimeLedger.Tracker;

/// <summary>启动器模式:从软件内启动目标程序,自动加入白名单并跟踪。</summary>
public sealed class AppLauncher
{
    private readonly TrackingRepository _repo;

    public AppLauncher(TrackingRepository repo) => _repo = repo;

    /// <summary>
    /// 启动指定可执行文件:拉起进程后解析其指纹,登记 app 并置为白名单(ALWAYS)。
    /// 计时仍由 <see cref="TrackingService"/> 按统一规则进行。
    /// </summary>
    public Process? LaunchAndTrack(string exePath, string? arguments = null, string? workingDir = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments ?? string.Empty,
            WorkingDirectory = workingDir ?? Path.GetDirectoryName(exePath) ?? string.Empty,
            UseShellExecute = true,
        };

        var process = Process.Start(psi);
        if (process is null) return null;

        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            var exeName = Path.GetFileName(exePath);
            var fingerprint = BuildFingerprint(info, exeName, exePath);

            var (_, appId, _, _) = _repo.ResolveExecutable(
                fingerprint, exeName, exePath,
                NullIfEmpty(info.FileDescription),
                NullIfEmpty(info.CompanyName),
                NullIfEmpty(info.ProductName));

            _repo.SetTrackMode(appId, TrackMode.Always);
        }
        catch
        {
            // 指纹解析失败不影响进程启动;首次成为前台时采集端会兜底登记。
        }

        return process;
    }

    private static string BuildFingerprint(FileVersionInfo info, string exeName, string exePath)
    {
        if (!string.IsNullOrWhiteSpace(info.CompanyName) && !string.IsNullOrWhiteSpace(info.ProductName))
            return $"cp:{info.CompanyName}|{info.ProductName}".ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(info.FileDescription))
            return $"nd:{exeName}|{info.FileDescription}".ToLowerInvariant();
        return $"p:{exePath}".ToLowerInvariant();
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
