namespace TimeLedger.Core.Models;

/// <summary>一次连续的前台使用会话。Total = Active + Idle。</summary>
public sealed class UsageSession
{
    public long Id { get; set; }

    /// <summary>关联的可执行文件指纹 Id。</summary>
    public long ExecutableId { get; set; }

    /// <summary>窗口标题(可选记录)。</summary>
    public string? WindowTitle { get; set; }

    /// <summary>开始时间(Unix 秒)。</summary>
    public long StartTs { get; set; }

    /// <summary>结束时间(Unix 秒);进行中为 null。</summary>
    public long? EndTs { get; set; }

    /// <summary>运行(活跃)时间,秒。</summary>
    public long ActiveSeconds { get; set; }

    /// <summary>空闲时间,秒。</summary>
    public long IdleSeconds { get; set; }

    /// <summary>本次运行标记(采集启动时间戳);0 表示历史数据。</summary>
    public long RunStart { get; set; }

    /// <summary>总时间 = 运行 + 空闲。</summary>
    public long TotalSeconds => ActiveSeconds + IdleSeconds;
}
