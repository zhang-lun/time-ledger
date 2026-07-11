namespace TimeLedger.Core.Models;

/// <summary>
/// 导出文件的自描述数据包(见 docs/DESIGN.md §12.6)。以「段」为事实源导出,
/// 应用/可执行文件作为被引用的字典。导入端按 <see cref="ExportExecutable.Fingerprint"/>
/// (完整 exe 路径)对齐:路径完全相同才视为同一应用,否则新建;段按全局 uuid 去重。
/// </summary>
public sealed class ExportBundle
{
    /// <summary>格式版本,便于将来兼容旧文件。</summary>
    public int Schema { get; set; } = 1;

    /// <summary>导出时间(Unix 秒)。</summary>
    public long ExportedAt { get; set; }

    /// <summary>导出来源设备标识(仅记录,不参与对齐)。</summary>
    public string SourceDevice { get; set; } = string.Empty;

    public List<ExportApp> Apps { get; set; } = new();

    public List<ExportExecutable> Executables { get; set; } = new();

    public List<ExportSegment> Segments { get; set; } = new();

    /// <summary>自定义分组(按名字跨机对齐)。</summary>
    public List<ExportGroup> Groups { get; set; } = new();

    /// <summary>分组成员关系(引用 <see cref="ExportGroup.Id"/> 与 <see cref="ExportApp.Id"/>,导入端重映射)。</summary>
    public List<ExportGroupMember> GroupMembers { get; set; } = new();
}

/// <summary>导出的逻辑应用。<see cref="Id"/> 为文件内引用键,导入端重映射到本机自增 id。</summary>
public sealed class ExportApp
{
    public long Id { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string TrackMode { get; set; } = "DEFAULT";
    public bool IsHidden { get; set; }
    public long CreatedAt { get; set; }
}

/// <summary>导出的可执行文件指纹。<see cref="Fingerprint"/> 是跨机对齐的唯一自然键。</summary>
public sealed class ExportExecutable
{
    public long Id { get; set; }
    public long AppId { get; set; }
    public string Fingerprint { get; set; } = string.Empty;
    public string ExeName { get; set; } = string.Empty;
    public string? ExePath { get; set; }
    public string? FileDescription { get; set; }
    public string? Company { get; set; }
    public string? ProductName { get; set; }
    public long FirstSeen { get; set; }
    public long LastSeen { get; set; }

    /// <summary>可执行文件图标的 PNG 字节(可空)。随导出携带,使目标机无此文件时仍能显示图标。</summary>
    public byte[]? IconPng { get; set; }
}

/// <summary>导出的使用段。<see cref="Uuid"/> 全局唯一,导入按它去重(幂等)。</summary>
public sealed class ExportSegment
{
    public string Uuid { get; set; } = string.Empty;
    public long ExecutableId { get; set; }
    public long RunStart { get; set; }
    public long StartTs { get; set; }
    public long EndTs { get; set; }
    public long FgSeconds { get; set; }
    public long BgSeconds { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public bool Synthetic { get; set; }
}

/// <summary>导入合并的统计结果。</summary>
public sealed record ImportResult(
    int NewSegments,
    int SkippedSegments,
    int NewApps,
    int NewExecutables,
    int MatchedExecutables);

/// <summary>导出的分组。<see cref="Id"/> 为文件内引用键;导入端按 <see cref="Name"/> 对齐(不存在则新建)。
/// <see cref="ParentName"/> 为父分组名(顶层为空),导入端据此重建两级层级。</summary>
public sealed class ExportGroup
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Color { get; set; }
    public int SortOrder { get; set; }
    public string? ParentName { get; set; }

    /// <summary>分组自定义图标 PNG(可空)。随导出携带,换机后仍能显示。</summary>
    public byte[]? IconPng { get; set; }
}

/// <summary>导出的分组成员关系(文件内引用键)。</summary>
public sealed class ExportGroupMember
{
    public long GroupId { get; set; }
    public long AppId { get; set; }
}
