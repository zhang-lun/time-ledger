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
            var fingerprint = AppFingerprint.Compute(
                NullIfEmpty(info.CompanyName), NullIfEmpty(info.ProductName),
                NullIfEmpty(info.FileDescription), exeName, exePath);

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

    /// <summary>
    /// 改绑某个应用到新的可执行文件路径(MOD 换目录后手动修正):
    /// 读取新文件的版本元数据,按统一规则重算指纹,交由仓储更新代表性 executable。
    /// 历史统计因 executable_id 不变而完整保留。
    /// </summary>
    public RetargetResult RetargetApp(long appId, string newExePath)
    {
        string? fileDescription = null, company = null, productName = null;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(newExePath);
            fileDescription = NullIfEmpty(info.FileDescription);
            company = NullIfEmpty(info.CompanyName);
            productName = NullIfEmpty(info.ProductName);
        }
        catch
        {
            // 读取版本信息失败不阻断改绑;指纹仍可基于路径生成。
        }

        var exeName = Path.GetFileName(newExePath);
        var fingerprint = AppFingerprint.Compute(company, productName, fileDescription, exeName, newExePath);
        return _repo.RetargetApp(appId, newExePath, fingerprint, exeName, fileDescription, company, productName);
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
