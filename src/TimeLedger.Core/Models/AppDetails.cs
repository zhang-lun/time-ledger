namespace TimeLedger.Core.Models;

/// <summary>关注应用的详情快照(展示用,聚合 app + 代表性 executable + 用量)。</summary>
public sealed record AppDetails(
    long AppId,
    string DisplayName,
    TrackMode TrackMode,
    string? ExeName,
    string? ExePath,
    string? FileDescription,
    string? Company,
    string? ProductName,
    string? Fingerprint,
    long FirstSeen,
    long LastSeen,
    long CreatedAt,
    long ForegroundSeconds,
    long BackgroundSeconds);
