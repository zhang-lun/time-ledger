using System.Text.RegularExpressions;

namespace TimeLedger.Core;

/// <summary>
/// MSIX/WindowsApps 打包应用路径归一化的唯一来源:去掉安装目录里的版本号/架构,化简为包族名
/// (<c>Name__Publisher</c>),使指纹在应用更新后保持稳定。采集端指纹计算(AppFingerprint)与
/// 导入端指纹对齐(TrackingRepository.Import)共用此规则,避免两处漂移。
/// </summary>
public static partial class PackagedAppPath
{
    /// <summary>
    /// 把含 <c>\WindowsApps\Name_Version_Arch__Publisher\</c> 的路径或指纹字符串归一化为
    /// <c>...\WindowsApps\Name__Publisher\...</c>;非打包字符串原样返回。大小写不敏感,可用于原始路径或已小写的指纹。
    /// </summary>
    public static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? value : PackagedFolder().Replace(value, "$1$2");

    // 匹配紧跟 \WindowsApps\ 之后、含版本号的包目录名:捕获 名字 与 __发布者,丢弃中间的版本+架构。
    [GeneratedRegex(@"(?<=\\WindowsApps\\)([^\\]+?)_\d[^\\]*?(__[^\\]+)(?=\\)", RegexOptions.IgnoreCase)]
    private static partial Regex PackagedFolder();
}
