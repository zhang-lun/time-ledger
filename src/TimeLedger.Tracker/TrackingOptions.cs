namespace TimeLedger.Tracker;

/// <summary>采集器运行参数。</summary>
public sealed class TrackingOptions
{
    /// <summary>采样间隔(每隔多久判定一次前台/后台)。</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>累计多少时间后落库一次(兜底防丢)。</summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>指纹解析缓存刷新间隔,使白名单/模式变更生效。</summary>
    public TimeSpan CacheRefreshInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>无键鼠输入超过此时长即判定为"人离开",暂停计时;前台程序正在发声时豁免(视为在看/听)。</summary>
    public TimeSpan AwayThreshold { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>内置系统忽略表(按进程名,大小写不敏感)。命中则不建应用、不计时。</summary>
    public HashSet<string> IgnoredProcessNames { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe",
        "SearchHost.exe",
        "StartMenuExperienceHost.exe",
        "ShellExperienceHost.exe",
        "LockApp.exe",
        "ApplicationFrameHost.exe",
        "TextInputHost.exe",
    };

    /// <summary>自身进程名,避免统计自己。</summary>
    public string SelfProcessName { get; set; } = "TimeLedger.App.exe";
}
