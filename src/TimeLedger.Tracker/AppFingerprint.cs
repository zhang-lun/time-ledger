namespace TimeLedger.Tracker;

using System.Text.RegularExpressions;

/// <summary>
/// 可执行文件归一化指纹的唯一来源,采集端(<see cref="ProcessFingerprinter"/>)与
/// 启动器(<see cref="AppLauncher"/>)共用,避免两处规则漂移导致同一程序被识别为两个。
/// </summary>
public static partial class AppFingerprint
{
    /// <summary>
    /// 计算指纹。识别键的稳定性 vs 唯一性权衡:
    /// 1) 优先完整 exe 路径(p:)——唯一标识"装在某目录的这一份程序"。这对同一引擎 MOD 出来、
    ///    公司名/产品名/文件名都相同、仅安装目录不同的游戏至关重要,可彻底避免相互覆盖。
    ///    代价:整体移动安装目录会被视为新条目(可接受)。
    ///    打包(MSIX/WindowsApps)应用先归一化去掉目录里的版本号(见 <see cref="NormalizePackagedPath"/>),
    ///    否则每次应用更新都会因目录名变化被认成新程序。
    /// 2) 拿不到路径时(如部分受限的后台进程)退化到 company+product+exeName。
    /// 3) 再退化到 exeName+description,最后到 exeName。
    /// </summary>
    public static string Compute(string? company, string? product, string? description, string exeName, string? exePath)
    {
        var normPath = NormalizePackagedPath(exePath);
        if (!string.IsNullOrWhiteSpace(normPath))
            return $"p:{normPath}".ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(company) && !string.IsNullOrWhiteSpace(product))
            return $"cp:{company}|{product}|{exeName}".ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(description))
            return $"nd:{exeName}|{description}".ToLowerInvariant();
        return $"n:{exeName}".ToLowerInvariant();
    }

    /// <summary>
    /// 归一化打包应用(MSIX)的安装路径:把 <c>\WindowsApps\Name_Version_Arch__Publisher\</c>
    /// 目录名里的版本号/架构去掉,化简为包族名 <c>Name__Publisher</c>,使指纹在应用更新后保持稳定。
    /// 非打包路径原样返回。
    /// </summary>
    public static string? NormalizePackagedPath(string? exePath)
        => string.IsNullOrWhiteSpace(exePath) ? exePath : PackagedFolder().Replace(exePath, "$1$2");

    // 匹配紧跟 \WindowsApps\ 之后、含版本号的包目录名:捕获 名字 与 __发布者,丢弃中间的版本+架构。
    [GeneratedRegex(@"(?<=\\WindowsApps\\)([^\\]+?)_\d[^\\]*?(__[^\\]+)(?=\\)", RegexOptions.IgnoreCase)]
    private static partial Regex PackagedFolder();
}
