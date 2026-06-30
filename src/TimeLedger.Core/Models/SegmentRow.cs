namespace TimeLedger.Core.Models;

/// <summary>时间轴上的一段使用(详情/时间轴页用)。时间为 Unix 秒(UTC)。</summary>
public sealed record SegmentRow(
    long AppId,
    string DisplayName,
    string? ExePath,
    long StartTs,
    long EndTs,
    long FgSeconds,
    long BgSeconds);

/// <summary>单应用某一本地日期的使用合计(单应用按天页用)。</summary>
public sealed record DailyTotal(
    string LocalDate,
    long TotalSeconds);
