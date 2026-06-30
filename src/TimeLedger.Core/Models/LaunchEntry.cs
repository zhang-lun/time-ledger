namespace TimeLedger.Core.Models;

/// <summary>启动器模式下保存的常用启动目标("我的程序"快捷列表)。</summary>
public sealed class LaunchEntry
{
    public long Id { get; set; }

    /// <summary>启动后绑定到的逻辑应用 Id(可后补)。</summary>
    public long? AppId { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public string ExePath { get; set; } = string.Empty;

    public string? Arguments { get; set; }

    public string? WorkingDir { get; set; }

    public long CreatedAt { get; set; }

    public long? LastUsed { get; set; }
}
