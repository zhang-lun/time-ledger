using Microsoft.Data.Sqlite;

namespace TimeLedger.Core.Data;

/// <summary>
/// 排行查询的一行:同时给出"历史累计"(全部)与"本次运行"两组前台/后台时长。
/// </summary>
public sealed record UsageRankRow(
    long AppId,
    string DisplayName,
    long ForegroundSeconds,
    long BackgroundSeconds,
    long RunForegroundSeconds,
    long RunBackgroundSeconds)
{
    public long TotalSeconds => ForegroundSeconds + BackgroundSeconds;
    public long RunTotalSeconds => RunForegroundSeconds + RunBackgroundSeconds;
}

/// <summary>展示端只读查询接口,渲染层只消费结果集,不写 SQL。</summary>
public interface IUsageQuery
{
    /// <summary>
    /// 按应用聚合排行。每行同时包含历史累计(全部)与本次运行(run_start = runStartTs)的前台/后台时长。
    /// </summary>
    IReadOnlyList<UsageRankRow> GetRanking(long runStartTs);
}

/// <summary>基于 SQLite 的只读聚合查询实现(读 usage_stat)。</summary>
public sealed class UsageQuery : IUsageQuery
{
    private readonly Database _db;

    public UsageQuery(Database db) => _db = db;

    public IReadOnlyList<UsageRankRow> GetRanking(long runStartTs)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.id, a.display_name,
                   COALESCE(SUM(u.foreground_seconds), 0)                                       AS fg,
                   COALESCE(SUM(u.background_seconds), 0)                                       AS bg,
                   COALESCE(SUM(CASE WHEN u.run_start = $run THEN u.foreground_seconds END), 0) AS run_fg,
                   COALESCE(SUM(CASE WHEN u.run_start = $run THEN u.background_seconds END), 0) AS run_bg
            FROM   app a
            LEFT JOIN executable e ON e.app_id = a.id
            LEFT JOIN usage_stat u ON u.executable_id = e.id
            GROUP  BY a.id
            HAVING (fg + bg) > 0
            ORDER  BY (run_fg + run_bg) DESC, (fg + bg) DESC;
            """;
        cmd.Parameters.AddWithValue("$run", runStartTs);

        var rows = new List<UsageRankRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new UsageRankRow(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetInt64(2),
                reader.GetInt64(3),
                reader.GetInt64(4),
                reader.GetInt64(5)));
        }

        return rows;
    }
}
