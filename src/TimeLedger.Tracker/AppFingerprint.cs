namespace TimeLedger.Tracker;

/// <summary>
/// 可执行文件归一化指纹的唯一来源,采集端(<see cref="ProcessFingerprinter"/>)与
/// 启动器(<see cref="AppLauncher"/>)共用,避免两处规则漂移导致同一程序被识别为两个。
/// </summary>
public static class AppFingerprint
{
    /// <summary>
    /// 计算指纹。识别键的稳定性 vs 唯一性权衡:
    /// 1) 优先完整 exe 路径(p:)——唯一标识"装在某目录的这一份程序"。这对同一引擎 MOD 出来、
    ///    公司名/产品名/文件名都相同、仅安装目录不同的游戏至关重要,可彻底避免相互覆盖。
    ///    代价:整体移动安装目录会被视为新条目(可接受)。
    /// 2) 拿不到路径时(如部分受限的后台进程)退化到 company+product+exeName。
    /// 3) 再退化到 exeName+description,最后到 exeName。
    /// </summary>
    public static string Compute(string? company, string? product, string? description, string exeName, string? exePath)
    {
        if (!string.IsNullOrWhiteSpace(exePath))
            return $"p:{exePath}".ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(company) && !string.IsNullOrWhiteSpace(product))
            return $"cp:{company}|{product}|{exeName}".ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(description))
            return $"nd:{exeName}|{description}".ToLowerInvariant();
        return $"n:{exeName}".ToLowerInvariant();
    }
}
