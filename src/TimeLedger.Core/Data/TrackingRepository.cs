using Microsoft.Data.Sqlite;
using TimeLedger.Core.Models;

namespace TimeLedger.Core.Data;

/// <summary>采集端写侧仓储:登记可执行文件指纹、写入使用会话、读取设置。</summary>
public sealed class TrackingRepository
{
    private readonly Database _db;

    public TrackingRepository(Database db) => _db = db;

    /// <summary>
    /// 根据指纹查找可执行文件;不存在则自动新建一个 app + executable(默认一对一)。
    /// 返回 executable、所属 app、跟踪策略与应用显示名。
    /// </summary>
    public (long ExecutableId, long AppId, TrackMode TrackMode, string DisplayName) ResolveExecutable(
        string fingerprint,
        string exeName,
        string? exePath,
        string? fileDescription,
        string? company,
        string? productName)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = """
                SELECT e.id, e.app_id, a.track_mode, a.display_name
                FROM executable e JOIN app a ON a.id = e.app_id
                WHERE e.fingerprint = $fp;
                """;
            find.Parameters.AddWithValue("$fp", fingerprint);
            using var reader = find.ExecuteReader();
            if (reader.Read())
            {
                var exeId = reader.GetInt64(0);
                var appId = reader.GetInt64(1);
                var mode = ParseTrackMode(reader.GetString(2));
                var name = reader.GetString(3);
                reader.Close();
                TouchExecutable(conn, tx, exeId, exePath, now);
                tx.Commit();
                return (exeId, appId, mode, name);
            }
        }

        // 新建 app
        var displayName = DeriveDisplayName(productName, fileDescription, exeName);
        long newAppId;
        using (var insApp = conn.CreateCommand())
        {
            insApp.Transaction = tx;
            insApp.CommandText = """
                INSERT INTO app (display_name, track_mode, is_hidden, created_at)
                VALUES ($name, 'DEFAULT', 0, $now);
                SELECT last_insert_rowid();
                """;
            insApp.Parameters.AddWithValue("$name", displayName);
            insApp.Parameters.AddWithValue("$now", now);
            newAppId = (long)insApp.ExecuteScalar()!;
        }

        long newExeId;
        using (var insExe = conn.CreateCommand())
        {
            insExe.Transaction = tx;
            insExe.CommandText = """
                INSERT INTO executable
                    (app_id, fingerprint, exe_name, exe_path, file_description, company, product_name, first_seen, last_seen)
                VALUES ($app, $fp, $name, $path, $desc, $company, $product, $now, $now);
                SELECT last_insert_rowid();
                """;
            insExe.Parameters.AddWithValue("$app", newAppId);
            insExe.Parameters.AddWithValue("$fp", fingerprint);
            insExe.Parameters.AddWithValue("$name", exeName);
            insExe.Parameters.AddWithValue("$path", (object?)exePath ?? DBNull.Value);
            insExe.Parameters.AddWithValue("$desc", (object?)fileDescription ?? DBNull.Value);
            insExe.Parameters.AddWithValue("$company", (object?)company ?? DBNull.Value);
            insExe.Parameters.AddWithValue("$product", (object?)productName ?? DBNull.Value);
            insExe.Parameters.AddWithValue("$now", now);
            newExeId = (long)insExe.ExecuteScalar()!;
        }

        tx.Commit();
        return (newExeId, newAppId, TrackMode.Default, displayName);
    }

    /// <summary>列出某跟踪策略下的应用及其历史累计前台/后台时长(白名单/黑名单页用)。</summary>
    public IReadOnlyList<(long AppId, string DisplayName, long Foreground, long Background, string? ExePath)> GetAppsWithCumulative(TrackMode mode)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.id, a.display_name,
                   COALESCE(SUM(u.foreground_seconds), 0),
                   COALESCE(SUM(u.background_seconds), 0),
                   MAX(e.exe_path)
            FROM   app a
            LEFT JOIN executable e ON e.app_id = a.id
            LEFT JOIN usage_stat u ON u.executable_id = e.id
            WHERE  a.track_mode = $mode
            GROUP  BY a.id
            ORDER  BY (COALESCE(SUM(u.foreground_seconds),0) + COALESCE(SUM(u.background_seconds),0)) DESC, a.display_name;
            """;
        cmd.Parameters.AddWithValue("$mode", mode.ToString().ToUpperInvariant());
        var list = new List<(long, string, long, long, string?)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetString(4)));
        return list;
    }

    /// <summary>写入一条已结束的使用会话。</summary>
    public long InsertSession(UsageSession session)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO usage_session
                (executable_id, window_title, start_ts, end_ts, active_seconds, idle_seconds, run_start)
            VALUES ($exe, $title, $start, $end, $active, $idle, $run);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$exe", session.ExecutableId);
        cmd.Parameters.AddWithValue("$title", (object?)session.WindowTitle ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$start", session.StartTs);
        cmd.Parameters.AddWithValue("$end", (object?)session.EndTs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$active", session.ActiveSeconds);
        cmd.Parameters.AddWithValue("$idle", session.IdleSeconds);
        cmd.Parameters.AddWithValue("$run", session.RunStart);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>累加某个可执行文件在本次运行的前台/后台时长(增量 UPSERT)。</summary>
    public void AddUsage(long executableId, long runStart, long foregroundDelta, long backgroundDelta)
    {
        if (foregroundDelta == 0 && backgroundDelta == 0) return;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO usage_stat (executable_id, run_start, foreground_seconds, background_seconds, updated_at)
            VALUES ($exe, $run, $fg, $bg, $now)
            ON CONFLICT(executable_id, run_start) DO UPDATE SET
                foreground_seconds = foreground_seconds + excluded.foreground_seconds,
                background_seconds = background_seconds + excluded.background_seconds,
                updated_at         = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$exe", executableId);
        cmd.Parameters.AddWithValue("$run", runStart);
        cmd.Parameters.AddWithValue("$fg", foregroundDelta);
        cmd.Parameters.AddWithValue("$bg", backgroundDelta);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    /// <summary>将某个应用置为白名单(启动器模式使用)。</summary>
    public void SetTrackMode(long appId, TrackMode mode)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE app SET track_mode = $mode WHERE id = $id;";
        cmd.Parameters.AddWithValue("$mode", mode.ToString().ToUpperInvariant());
        cmd.Parameters.AddWithValue("$id", appId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>读取某个应用的跟踪策略。</summary>
    public TrackMode GetTrackMode(long appId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT track_mode FROM app WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", appId);
        var raw = cmd.ExecuteScalar() as string;
        return ParseTrackMode(raw ?? "DEFAULT");
    }

    /// <summary>
    /// 各应用"排除本次运行"的历史累计(前台+后台)秒数。
    /// 本次现状页用它 + 内存本次用量得到真正的累计使用,避免与本次已落库部分重复计。
    /// </summary>
    public IReadOnlyDictionary<long, long> GetHistoricalTotalsExcludingRun(long runStart)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT e.app_id,
                   COALESCE(SUM(u.foreground_seconds + u.background_seconds), 0)
            FROM   usage_stat u
            JOIN   executable e ON e.id = u.executable_id
            WHERE  u.run_start <> $run
            GROUP  BY e.app_id;
            """;
        cmd.Parameters.AddWithValue("$run", runStart);
        var map = new Dictionary<long, long>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            map[reader.GetInt64(0)] = reader.GetInt64(1);
        return map;
    }

    public CollectionMode GetCollectionMode()
    {
        var raw = GetSetting("collection_mode") ?? "AUTO";
        return raw.Equals("WHITELIST", StringComparison.OrdinalIgnoreCase)
            ? CollectionMode.Whitelist
            : CollectionMode.Auto;
    }

    public string? GetSetting(string key)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM setting WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    private static void TouchExecutable(SqliteConnection conn, SqliteTransaction tx, long exeId, string? exePath, long now)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE executable SET last_seen = $now, exe_path = COALESCE($path, exe_path) WHERE id = $id;";
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$path", (object?)exePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", exeId);
        cmd.ExecuteNonQuery();
    }

    private static TrackMode ParseTrackMode(string raw) => raw.ToUpperInvariant() switch
    {
        "ALWAYS" => TrackMode.Always,
        "NEVER" => TrackMode.Never,
        _ => TrackMode.Default,
    };

    private static string DeriveDisplayName(string? productName, string? fileDescription, string exeName)
    {
        if (!string.IsNullOrWhiteSpace(productName)) return productName!;
        if (!string.IsNullOrWhiteSpace(fileDescription)) return fileDescription!;
        return exeName;
    }
}
