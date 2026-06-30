namespace TimeLedger.Core.Models;

/// <summary>采集模式(全局)。</summary>
public enum CollectionMode
{
    /// <summary>全量自动统计,黑名单排除。</summary>
    Auto,

    /// <summary>仅统计白名单应用。</summary>
    Whitelist,
}

/// <summary>单个应用的跟踪策略,与 <see cref="CollectionMode"/> 组合决定是否计时。</summary>
public enum TrackMode
{
    /// <summary>跟随全局模式。</summary>
    Default,

    /// <summary>白名单:任何模式下都计时。</summary>
    Always,

    /// <summary>黑名单:任何模式下都不计时。</summary>
    Never,
}
