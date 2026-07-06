using TimeLedger.Core.Models;

namespace TimeLedger.Tracker;

/// <summary>本次运行中某个应用的实时用量(内存数据)。</summary>
public sealed record LiveUsage(
    long AppId,
    string DisplayName,
    TrackMode Mode,
    long ForegroundSeconds,
    long BackgroundSeconds,
    string? ExePath,
    long OpenedTs);

/// <summary>向展示端提供采集端内存中的本次实时用量快照。</summary>
public interface ILiveUsageProvider
{
    /// <summary>当前本次运行各应用的内存用量快照(不含黑名单)。</summary>
    IReadOnlyList<LiveUsage> GetSnapshot();

    /// <summary>通知采集端某应用跟踪策略已变更,立即刷新缓存(启动器加白后即时生效)。</summary>
    void InvalidateTrackModeCache();

    /// <summary>
    /// 立即对某应用应用新的跟踪策略(权威覆盖):
    /// 采样时优先采用该覆盖,避免改前的在途采样把刚忽略的应用又加回来(消除竞态)。
    /// </summary>
    void ApplyTrackMode(long appId, TrackMode mode);

    /// <summary>立即更新采集端内存中某应用的显示名(重命名后即时反映到实时页,避免被旧快照名覆盖)。</summary>
    void ApplyDisplayName(long appId, string name);

    /// <summary>清空某应用本次运行的内存用量(清除统计后调用,使实时/累计立即归零)。</summary>
    void ResetRunTotals(long appId);
}
