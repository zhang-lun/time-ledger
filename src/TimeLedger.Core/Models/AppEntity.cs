namespace TimeLedger.Core.Models;

/// <summary>逻辑应用:用户可改名、可作为多个可执行文件的合并目标。</summary>
public sealed class AppEntity
{
    public long Id { get; set; }

    /// <summary>用户可手动修改的显示名。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>跟踪策略(黑/白名单/默认)。</summary>
    public TrackMode TrackMode { get; set; } = TrackMode.Default;

    /// <summary>是否在列表中隐藏。</summary>
    public bool IsHidden { get; set; }

    /// <summary>创建时间(Unix 秒)。</summary>
    public long CreatedAt { get; set; }
}
