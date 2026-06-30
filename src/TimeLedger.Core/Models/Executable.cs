namespace TimeLedger.Core.Models;

/// <summary>可执行文件指纹:采集端自动发现,归属到某个逻辑应用。</summary>
public sealed class Executable
{
    public long Id { get; set; }

    /// <summary>所属逻辑应用 Id。</summary>
    public long AppId { get; set; }

    /// <summary>归一化识别键(用于稳定识别同一程序)。</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>可执行文件名,如 game.exe。</summary>
    public string ExeName { get; set; } = string.Empty;

    /// <summary>完整路径(可能因换目录而变)。</summary>
    public string? ExePath { get; set; }

    /// <summary>文件版本信息中的描述。</summary>
    public string? FileDescription { get; set; }

    /// <summary>公司名。</summary>
    public string? Company { get; set; }

    /// <summary>产品名。</summary>
    public string? ProductName { get; set; }

    public long FirstSeen { get; set; }

    public long LastSeen { get; set; }
}
