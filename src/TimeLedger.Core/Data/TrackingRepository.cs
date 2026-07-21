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
        var displayName = DeriveDisplayName(exePath, productName, fileDescription, exeName);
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

    /// <summary>列出某跟踪策略下的应用及其历史累计前台/后台时长(黑名单页用)。</summary>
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

    /// <summary>
    /// 关注(白名单)应用列表。前台/累计拆成"排除本次运行"(ExclRun)与"本次运行"(CurRun)两部分:
    /// 展示端用 ExclRun + max(内存本次, CurRun) 计算总量——运行中靠内存平滑跳秒,程序退出后靠已落库的
    /// CurRun 兜底,避免内存清空后总量回退。并返回最近使用时间戳(usage_stat.updated_at 最大值)。
    /// </summary>
    public IReadOnlyList<(long AppId, string DisplayName, long ForegroundExclRun, long TotalExclRun, long ForegroundCurRun, long TotalCurRun, string? ExePath, long LastUsed)> GetWhitelistRows(long runStart)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.id, a.display_name,
                   COALESCE(SUM(CASE WHEN u.run_start <> $run THEN u.foreground_seconds ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN u.run_start <> $run THEN u.foreground_seconds + u.background_seconds ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN u.run_start =  $run THEN u.foreground_seconds ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN u.run_start =  $run THEN u.foreground_seconds + u.background_seconds ELSE 0 END), 0),
                   MAX(e.exe_path),
                   COALESCE(MAX(u.updated_at), 0)
            FROM   app a
            LEFT JOIN executable e ON e.app_id = a.id
            LEFT JOIN usage_stat u ON u.executable_id = e.id
            WHERE  a.track_mode = 'ALWAYS'
            GROUP  BY a.id;
            """;
        cmd.Parameters.AddWithValue("$run", runStart);
        var list = new List<(long, string, long, long, long, long, string?, long)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3),
                reader.GetInt64(4), reader.GetInt64(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetInt64(7)));
        return list;
    }

    /// <summary>
    /// 分组浏览用的应用行(与关注行同口径)。忽略(NEVER)应用一律排除。
    /// filter:null=所有应用;ungrouped=未加入任何分组的应用;否则为某分组的成员。
    /// </summary>
    public IReadOnlyList<(long AppId, string DisplayName, long ForegroundExclRun, long TotalExclRun, long ForegroundCurRun, long TotalCurRun, string? ExePath, long LastUsed)> GetGroupAppRows(long? groupId, bool ungrouped, long runStart)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        // 仅「关注」(ALWAYS)应用进入分组浏览;未加入关注的一律不显示。
        var where = "a.track_mode = 'ALWAYS'";
        if (ungrouped)
            where += " AND NOT EXISTS (SELECT 1 FROM app_group_member m WHERE m.app_id = a.id)";
        else if (groupId is not null)
            where += " AND EXISTS (SELECT 1 FROM app_group_member m WHERE m.app_id = a.id AND m.group_id = $gid)";

        cmd.CommandText = $"""
            SELECT a.id, a.display_name,
                   COALESCE(SUM(CASE WHEN u.run_start <> $run THEN u.foreground_seconds ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN u.run_start <> $run THEN u.foreground_seconds + u.background_seconds ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN u.run_start =  $run THEN u.foreground_seconds ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN u.run_start =  $run THEN u.foreground_seconds + u.background_seconds ELSE 0 END), 0),
                   MAX(e.exe_path),
                   COALESCE(MAX(u.updated_at), 0)
            FROM   app a
            LEFT JOIN executable e ON e.app_id = a.id
            LEFT JOIN usage_stat u ON u.executable_id = e.id
            WHERE  {where}
            GROUP  BY a.id;
            """;
        cmd.Parameters.AddWithValue("$run", runStart);
        if (groupId is not null) cmd.Parameters.AddWithValue("$gid", groupId.Value);
        var list = new List<(long, string, long, long, long, long, string?, long)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3),
                reader.GetInt64(4), reader.GetInt64(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetInt64(7)));
        return list;
    }

    // ===== 分组(app_group / app_group_member) =====

    /// <summary>取全部分组,按 sort_order 排序;MemberCount 仅计入「关注」应用(直接成员,不含子分组)。</summary>
    public IReadOnlyList<AppGroup> GetGroups()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT g.id, g.name, g.color, g.sort_order, g.parent_id, g.icon_png,
                   (SELECT COUNT(*) FROM app_group_member m
                    JOIN app a ON a.id = m.app_id
                    WHERE m.group_id = g.id AND a.track_mode = 'ALWAYS')
            FROM   app_group g
            ORDER  BY g.sort_order, g.id;
            """;
        var list = new List<AppGroup>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(new AppGroup(
                reader.GetInt64(0), reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4),
                reader.GetInt32(6),
                reader.IsDBNull(5) ? null : (byte[])reader.GetValue(5)));
        return list;
    }

    /// <summary>设置分组自定义图标 PNG(null 清除,回退文件夹图标)。</summary>
    public void SetGroupIcon(long groupId, byte[]? png)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE app_group SET icon_png = $png WHERE id = $id;";
        cmd.Parameters.AddWithValue("$png", (object?)png ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", groupId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>新建分组,返回新 id。sort_order 取当前最大值 +1(排到末尾)。parentId 为空则顶层分组。</summary>
    public long CreateGroup(string name, string? color = null, long? parentId = null)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO app_group(name, color, sort_order, parent_id, created_at)
            VALUES($name, $color, COALESCE((SELECT MAX(sort_order) FROM app_group), 0) + 1, $parent, $now);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$color", (object?)color ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", now);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>设置分组的父分组(null=提升为顶层)。仅支持两级:调用方需保证 parent 自身为顶层。</summary>
    public void SetGroupParent(long groupId, long? parentId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE app_group SET parent_id = $p WHERE id = $id;";
        cmd.Parameters.AddWithValue("$p", (object?)parentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", groupId);
        cmd.ExecuteNonQuery();
    }

    public void RenameGroup(long groupId, string name)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE app_group SET name = $name WHERE id = $id;";
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$id", groupId);
        cmd.ExecuteNonQuery();
    }

    public void SetGroupColor(long groupId, string? color)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE app_group SET color = $color WHERE id = $id;";
        cmd.Parameters.AddWithValue("$color", (object?)color ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", groupId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>删除分组:其子分组提升为顶层,删除本组成员关联(成员按需回落「未分组」),再删分组本身。</summary>
    public void DeleteGroup(long groupId)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        // 子分组提升为顶层,避免悬挂引用。
        using (var promote = conn.CreateCommand())
        {
            promote.Transaction = tx;
            promote.CommandText = "UPDATE app_group SET parent_id = NULL WHERE parent_id = $id;";
            promote.Parameters.AddWithValue("$id", groupId);
            promote.ExecuteNonQuery();
        }
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM app_group_member WHERE group_id = $id;";
            del.Parameters.AddWithValue("$id", groupId);
            del.ExecuteNonQuery();
        }
        using (var del2 = conn.CreateCommand())
        {
            del2.Transaction = tx;
            del2.CommandText = "DELETE FROM app_group WHERE id = $id;";
            del2.Parameters.AddWithValue("$id", groupId);
            del2.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>按给定顺序写回各分组的 sort_order。</summary>
    public void SetGroupOrder(IReadOnlyList<long> orderedIds)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        for (int i = 0; i < orderedIds.Count; i++)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE app_group SET sort_order = $o WHERE id = $id;";
            cmd.Parameters.AddWithValue("$o", i);
            cmd.Parameters.AddWithValue("$id", orderedIds[i]);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void AddAppToGroup(long appId, long groupId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO app_group_member(group_id, app_id) VALUES($g, $a);";
        cmd.Parameters.AddWithValue("$g", groupId);
        cmd.Parameters.AddWithValue("$a", appId);
        cmd.ExecuteNonQuery();
    }

    public void RemoveAppFromGroup(long appId, long groupId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM app_group_member WHERE group_id = $g AND app_id = $a;";
        cmd.Parameters.AddWithValue("$g", groupId);
        cmd.Parameters.AddWithValue("$a", appId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>把某应用从所有分组中移除(忽略应用时调用,使其退出分组浏览)。</summary>
    public void RemoveAppFromAllGroups(long appId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM app_group_member WHERE app_id = $a;";
        cmd.Parameters.AddWithValue("$a", appId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>取某应用所属的分组 id 列表(右键勾选态用)。</summary>
    public IReadOnlyList<long> GetGroupIdsForApp(long appId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT group_id FROM app_group_member WHERE app_id = $a;";
        cmd.Parameters.AddWithValue("$a", appId);
        var list = new List<long>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(reader.GetInt64(0));
        return list;
    }

    /// 用「与窗口的时间重叠比例」折算 fg,而非按 start_ts 归日——这样即使某个段跨越了本地零点
    /// (历史数据或异常情况),落入今天的部分也能被正确计入,不会出现「跨天后今日为 0」。
    /// 正常情况下段不跨零点(overlap=整段),折算即等于全部 fg,精确。
    /// </summary>
    public IReadOnlyDictionary<long, long> GetForegroundByAppInRange(long fromTs, long toTs)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT e.app_id,
                   CAST(ROUND(COALESCE(SUM(
                       s.fg_seconds * 1.0
                       * (MIN(s.end_ts, $to) - MAX(s.start_ts, $from))
                       / (s.end_ts - s.start_ts)
                   ), 0)) AS INTEGER)
            FROM   usage_segment s
            JOIN   executable e ON e.id = s.executable_id
            JOIN   app a        ON a.id = e.app_id
            WHERE  a.track_mode = 'ALWAYS'
              AND  s.start_ts < $to AND s.end_ts > $from AND s.end_ts > s.start_ts
            GROUP  BY e.app_id;
            """;
        cmd.Parameters.AddWithValue("$from", fromTs);
        cmd.Parameters.AddWithValue("$to", toTs);
        var map = new Dictionary<long, long>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetInt64(0)] = r.GetInt64(1);
        return map;
    }

    /// <summary>
    /// 关注应用最后一次「前台」活动时间(前台段 end_ts 的最大值),用于「最近使用」列。
    /// 只看前台:后台常驻(缩到托盘)不算「使用」,避免长期运行的应用被误显示为「刚刚」或错误的打开时刻。
    /// </summary>
    public IReadOnlyDictionary<long, long> GetLastForegroundByApp()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT e.app_id, COALESCE(MAX(s.end_ts), 0)
            FROM   usage_segment s
            JOIN   executable e ON e.id = s.executable_id
            JOIN   app a        ON a.id = e.app_id
            WHERE  a.track_mode = 'ALWAYS' AND s.fg_seconds > 0
            GROUP  BY e.app_id;
            """;
        var map = new Dictionary<long, long>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetInt64(0)] = r.GetInt64(1);
        return map;
    }

    /// <summary>读取某个应用的详情(聚合 app + 代表性 executable + 用量),供详情面板展示。</summary>
    public AppDetails? GetAppDetails(long appId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        // 选最小 id 的 executable 作为代表(与改绑/迁移逻辑一致),用量在子查询里聚合全部 executable。
        cmd.CommandText = """
            SELECT a.id, a.display_name, a.track_mode, a.created_at,
                   e.exe_name, e.exe_path, e.file_description, e.company, e.product_name,
                   e.fingerprint, COALESCE(e.first_seen, 0), COALESCE(e.last_seen, 0),
                   (SELECT COALESCE(SUM(u.foreground_seconds), 0)
                    FROM usage_stat u JOIN executable ex ON ex.id = u.executable_id
                    WHERE ex.app_id = a.id),
                   (SELECT COALESCE(SUM(u.background_seconds), 0)
                    FROM usage_stat u JOIN executable ex ON ex.id = u.executable_id
                    WHERE ex.app_id = a.id)
            FROM   app a
            LEFT JOIN executable e ON e.id = (SELECT MIN(id) FROM executable WHERE app_id = a.id)
            WHERE  a.id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", appId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;

        return new AppDetails(
            reader.GetInt64(0),
            reader.GetString(1),
            ParseTrackMode(reader.GetString(2)),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetInt64(10),
            reader.GetInt64(11),
            reader.GetInt64(3),
            reader.GetInt64(12),
            reader.GetInt64(13));
    }

    /// <summary>
    /// 取与时间窗 [fromTs, toTs) 有重叠的使用段(详情/时间轴页用),按应用、起始时间排序。
    /// 段在采集端已按分钟分段、跨零点断开,所以同一段不会横跨多天。
    /// </summary>
    public IReadOnlyList<SegmentRow> GetSegmentsInRange(long fromTs, long toTs)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.id, a.display_name, e.exe_path, s.start_ts, s.end_ts, s.fg_seconds, s.bg_seconds
            FROM   usage_segment s
            JOIN   executable e ON e.id = s.executable_id
            JOIN   app a        ON a.id = e.app_id
            WHERE  s.start_ts < $to AND s.end_ts > $from
            ORDER  BY a.id, s.start_ts;
            """;
        cmd.Parameters.AddWithValue("$from", fromTs);
        cmd.Parameters.AddWithValue("$to", toTs);
        var list = new List<SegmentRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(new SegmentRow(
                reader.GetInt64(0), reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6)));
        return list;
    }

    /// <summary>某应用最近 N 个有使用的本地日期的合计时长(单应用按天页用),日期降序。</summary>
    public IReadOnlyList<DailyTotal> GetDailyTotals(long appId, int days)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        // 按本地时区把段起始归到日期;段已跨零点断开,start 的日期即归属日。
        cmd.CommandText = """
            SELECT date(s.start_ts, 'unixepoch', 'localtime') AS d,
                   SUM(s.fg_seconds + s.bg_seconds)           AS total
            FROM   usage_segment s
            JOIN   executable e ON e.id = s.executable_id
            WHERE  e.app_id = $app
            GROUP  BY d
            ORDER  BY d DESC
            LIMIT  $days;
            """;
        cmd.Parameters.AddWithValue("$app", appId);
        cmd.Parameters.AddWithValue("$days", days);
        var list = new List<DailyTotal>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(new DailyTotal(reader.GetString(0), reader.GetInt64(1)));
        return list;
    }


    /// <summary>
    /// UPSERT 一段「打开中的使用段」(见 docs/DESIGN.md §12)。
    /// dbId == 0 表示首次插入(返回新行 id);否则按 id 更新 end_ts 与秒数。
    /// uuid 在段创建时生成,保证全局唯一以支撑导入/合并去重。
    /// </summary>
    public long UpsertSegment(
        long dbId, string uuid, long executableId, long runStart,
        long startTs, long endTs, long fgSeconds, long bgSeconds, string deviceId)
    {
        using var conn = _db.OpenConnection();
        if (dbId == 0)
        {
            using var ins = conn.CreateCommand();
            ins.CommandText = """
                INSERT INTO usage_segment
                    (uuid, executable_id, run_start, start_ts, end_ts, fg_seconds, bg_seconds, device_id, synthetic)
                VALUES ($uuid, $exe, $run, $start, $end, $fg, $bg, $dev, 0);
                SELECT last_insert_rowid();
                """;
            ins.Parameters.AddWithValue("$uuid", uuid);
            ins.Parameters.AddWithValue("$exe", executableId);
            ins.Parameters.AddWithValue("$run", runStart);
            ins.Parameters.AddWithValue("$start", startTs);
            ins.Parameters.AddWithValue("$end", endTs);
            ins.Parameters.AddWithValue("$fg", fgSeconds);
            ins.Parameters.AddWithValue("$bg", bgSeconds);
            ins.Parameters.AddWithValue("$dev", deviceId);
            return (long)ins.ExecuteScalar()!;
        }

        using var upd = conn.CreateCommand();
        upd.CommandText = """
            UPDATE usage_segment
            SET    end_ts = $end, fg_seconds = $fg, bg_seconds = $bg
            WHERE  id = $id;
            """;
        upd.Parameters.AddWithValue("$end", endTs);
        upd.Parameters.AddWithValue("$fg", fgSeconds);
        upd.Parameters.AddWithValue("$bg", bgSeconds);
        upd.Parameters.AddWithValue("$id", dbId);
        upd.ExecuteNonQuery();
        return dbId;
    }

    /// <summary>按主键删除一个使用段(回溯修正时用于移除已回滚到单分钟的段)。</summary>
    public void DeleteSegment(long dbId)
    {
        if (dbId == 0) return;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM usage_segment WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", dbId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 合并重叠/相邻的使用段(同一可执行文件、同一设备)。
    /// 触发场景:采集进程重启(reboot/更新/调试)会让同一程序在相邻时间各产生一段,
    /// 它们之间没有"完整空闲分钟",按段规则应属同一段。合并标准:后段 start ≤ 前段 end。
    /// 合并时累加前台/后台秒、取较大 end、保留较小 id、删除被吸收的段。幂等。
    /// </summary>
    public int MergeOverlappingSegments()
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        var rows = new List<(long Id, long ExeId, string Dev, long Start, long End, long Fg, long Bg)>();
        using (var sel = conn.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = """
                SELECT id, executable_id, device_id, start_ts, end_ts, fg_seconds, bg_seconds
                FROM   usage_segment
                ORDER  BY executable_id, device_id, (fg_seconds > 0) DESC, start_ts, id;
                """;
            using var reader = sel.ExecuteReader();
            while (reader.Read())
                rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
                    reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6)));
        }

        var toDelete = new List<long>();
        var toUpdate = new List<(long Id, long End, long Fg, long Bg)>();

        int i = 0;
        while (i < rows.Count)
        {
            var head = rows[i];
            long end = head.End, fg = head.Fg, bg = head.Bg;
            int j = i + 1;
            while (j < rows.Count
                   && rows[j].ExeId == head.ExeId
                   && rows[j].Dev == head.Dev
                   && (rows[j].Fg > 0) == (head.Fg > 0)   // 同类(前台/后台)才合并,避免把纯前台段并进后台段
                   && rows[j].Start <= end)          // 无完整空闲分钟 → 同段
            {
                end = Math.Max(end, rows[j].End);
                fg += rows[j].Fg;
                bg += rows[j].Bg;
                toDelete.Add(rows[j].Id);
                j++;
            }
            if (j > i + 1)
                toUpdate.Add((head.Id, end, fg, bg));
            i = j;
        }

        foreach (var u in toUpdate)
        {
            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE usage_segment SET end_ts=$e, fg_seconds=$fg, bg_seconds=$bg WHERE id=$id;";
            upd.Parameters.AddWithValue("$e", u.End);
            upd.Parameters.AddWithValue("$fg", u.Fg);
            upd.Parameters.AddWithValue("$bg", u.Bg);
            upd.Parameters.AddWithValue("$id", u.Id);
            upd.ExecuteNonQuery();
        }
        foreach (var id in toDelete)
        {
            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM usage_segment WHERE id=$id;";
            del.Parameters.AddWithValue("$id", id);
            del.ExecuteNonQuery();
        }

        tx.Commit();
        return toDelete.Count;
    }

    /// <summary>读取一个持久化的本机设备标识(用于段溯源/合并);不存在则生成并保存。</summary>
    public string GetOrCreateDeviceId()
    {
        var existing = GetSetting("device_id");
        if (!string.IsNullOrWhiteSpace(existing)) return existing!;
        var id = Guid.NewGuid().ToString("N");
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO setting(key,value) VALUES('device_id',$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
        cmd.Parameters.AddWithValue("$v", id);
        cmd.ExecuteNonQuery();
        return id;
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

    /// <summary>
    /// 清除某个应用的全部落盘统计数据:删除其名下所有 executable 的 usage_segment 记录。
    /// 仅清空累计用量,保留 app / executable 元数据(显示名、路径、附件等)。
    /// </summary>
    public void ClearAppStats(long appId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM usage_segment
            WHERE executable_id IN (SELECT id FROM executable WHERE app_id = $app);
            """;
        cmd.Parameters.AddWithValue("$app", appId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>修改逻辑应用的显示名(仅改 app.display_name,不影响指纹匹配与已有统计)。</summary>
    public void RenameApp(long appId, string displayName)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE app SET display_name = $name WHERE id = $id;";
        cmd.Parameters.AddWithValue("$name", displayName);
        cmd.Parameters.AddWithValue("$id", appId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 把源应用合并进目标应用:源的全部 executable 改挂到目标 app,附件/分组关系转移(去重),
    /// 再删除已清空的源 app。历史 usage_segment 仍挂在各自 executable 上,聚合时自动并入目标应用。
    /// 单事务、幂等。合并后统一使用目标应用的关注状态/名称/图标/附件/分组。
    /// 注意:同时打开被合并的多个 exe 仍会各自计时(可接受,场景少见)。
    /// </summary>
    public void MergeApps(long sourceAppId, long targetAppId)
    {
        if (sourceAppId == targetAppId) return;
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        // 1) 源的 executable 改挂目标 app。
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE executable SET app_id = $t WHERE app_id = $s;";
            cmd.Parameters.AddWithValue("$t", targetAppId);
            cmd.Parameters.AddWithValue("$s", sourceAppId);
            cmd.ExecuteNonQuery();
        }

        // 2) 分组成员:源的分组关系并入目标(INSERT OR IGNORE 去重),再删源的。
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR IGNORE INTO app_group_member(group_id, app_id)
                SELECT group_id, $t FROM app_group_member WHERE app_id = $s;
                DELETE FROM app_group_member WHERE app_id = $s;
                """;
            cmd.Parameters.AddWithValue("$t", targetAppId);
            cmd.Parameters.AddWithValue("$s", sourceAppId);
            cmd.ExecuteNonQuery();
        }

        // 3) 附件:转移到目标 app(接到末尾)。
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE app_attachment
                SET    app_id = $t,
                       sort_order = sort_order + COALESCE((SELECT MAX(sort_order) FROM app_attachment WHERE app_id = $t), -1) + 1
                WHERE  app_id = $s;
                """;
            cmd.Parameters.AddWithValue("$t", targetAppId);
            cmd.Parameters.AddWithValue("$s", sourceAppId);
            cmd.ExecuteNonQuery();
        }

        // 4) 删除已清空的源 app。
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM app WHERE id = $s;";
            cmd.Parameters.AddWithValue("$s", sourceAppId);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>
    /// 可作为合并目标的应用列表(仅「关注」应用,排除给定应用自身),按显示名排序。
    /// 供「合并到…」选择框使用。
    /// </summary>
    public IReadOnlyList<(long AppId, string DisplayName, string? ExePath)> GetMergeTargets(long excludeAppId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT a.id, a.display_name, MAX(e.exe_path)
            FROM   app a
            LEFT JOIN executable e ON e.app_id = a.id
            WHERE  a.id <> $ex AND a.track_mode = 'ALWAYS'
            GROUP  BY a.id
            ORDER  BY a.display_name;
            """;
        cmd.Parameters.AddWithValue("$ex", excludeAppId);
        var list = new List<(long, string, string?)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add((reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        return list;
    }

    /// <summary>取某应用名下所有可执行文件(合并后可能多个),按 id 排序。供「打开文件位置」选择与详情展示。</summary>
    public IReadOnlyList<(long ExeId, string ExeName, string? ExePath)> GetExecutablesForApp(long appId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, exe_name, exe_path FROM executable WHERE app_id = $app ORDER BY id;";
        cmd.Parameters.AddWithValue("$app", appId);
        var list = new List<(long, string, string?)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add((reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        return list;
    }

    /// <summary>
    /// 改绑某个应用的可执行文件路径(MOD 换目录后手动修正):
    /// 更新代表性 executable 的路径、文件名、指纹及版本元数据,保留 executable_id 不变以
    /// 沿用全部历史统计。指纹与新路径绑定,后续采集/启动均按新路径识别为同一应用。
    /// </summary>
    public RetargetResult RetargetApp(
        long appId, string newPath, string fingerprint, string exeName,
        string? fileDescription, string? company, string? productName)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        // 选取该 app 的代表性可执行文件(最小 id);一对一模型下即唯一那条。
        long exeId;
        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = "SELECT MIN(id) FROM executable WHERE app_id = $app;";
            find.Parameters.AddWithValue("$app", appId);
            var res = find.ExecuteScalar();
            if (res is null || res is DBNull) return RetargetResult.NoExecutable;
            exeId = (long)res;
        }

        // 新指纹若已被"其它"可执行文件占用(目标程序已被另一应用统计),拒绝以免破坏唯一约束。
        using (var dup = conn.CreateCommand())
        {
            dup.Transaction = tx;
            dup.CommandText = "SELECT 1 FROM executable WHERE fingerprint = $fp AND id <> $id LIMIT 1;";
            dup.Parameters.AddWithValue("$fp", fingerprint);
            dup.Parameters.AddWithValue("$id", exeId);
            if (dup.ExecuteScalar() is not null) return RetargetResult.FingerprintConflict;
        }

        using (var upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE executable SET
                    exe_path         = $path,
                    exe_name         = $name,
                    fingerprint      = $fp,
                    file_description = $desc,
                    company          = $company,
                    product_name     = $product,
                    last_seen        = $now
                WHERE id = $id;
                """;
            upd.Parameters.AddWithValue("$path", newPath);
            upd.Parameters.AddWithValue("$name", exeName);
            upd.Parameters.AddWithValue("$fp", fingerprint);
            upd.Parameters.AddWithValue("$desc", (object?)fileDescription ?? DBNull.Value);
            upd.Parameters.AddWithValue("$company", (object?)company ?? DBNull.Value);
            upd.Parameters.AddWithValue("$product", (object?)productName ?? DBNull.Value);
            upd.Parameters.AddWithValue("$now", now);
            upd.Parameters.AddWithValue("$id", exeId);
            upd.ExecuteNonQuery();
        }

        tx.Commit();
        return RetargetResult.Success;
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

    /// <summary>各应用全部已落库的累计(前台+后台)秒数(含所有运行)。用作展示累计的下限兜底。</summary>
    public IReadOnlyDictionary<long, long> GetTotalsByApp()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT e.app_id,
                   COALESCE(SUM(u.foreground_seconds + u.background_seconds), 0)
            FROM   usage_stat u
            JOIN   executable e ON e.id = u.executable_id
            GROUP  BY e.app_id;
            """;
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

    /// <summary>写入(或覆盖)一个全局设置项。</summary>
    public void SetSetting(string key, string value)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO setting(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>关注(track_mode=ALWAYS)应用的所有 exe 路径(用于统计无窗口的后台关注进程)。</summary>
    public IReadOnlyList<string> GetAlwaysExePaths()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT DISTINCT e.exe_path
            FROM   executable e JOIN app a ON a.id = e.app_id
            WHERE  a.track_mode = 'ALWAYS' AND e.exe_path IS NOT NULL;
            """;
        var list = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            if (!r.IsDBNull(0)) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>某关注应用的附件列表(额外文件路径,按添加顺序)。</summary>
    public IReadOnlyList<Attachment> GetAttachments(long appId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, app_id, name, path FROM app_attachment WHERE app_id = $app ORDER BY sort_order, id;";
        cmd.Parameters.AddWithValue("$app", appId);
        var list = new List<Attachment>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new Attachment(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3)));
        return list;
    }

    /// <summary>为某应用添加一个附件,返回新行 id。</summary>
    public long AddAttachment(long appId, string name, string path)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO app_attachment (app_id, name, path, created_at, sort_order)
            VALUES ($app, $name, $path, $now,
                    (SELECT COALESCE(MAX(sort_order), -1) + 1 FROM app_attachment WHERE app_id = $app));
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$app", appId);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$path", path);
        cmd.Parameters.AddWithValue("$now", now);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>重命名一个附件的显示名。</summary>
    public void RenameAttachment(long id, string name)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE app_attachment SET name = $name WHERE id = $id;";
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>删除一个附件。</summary>
    public void RemoveAttachment(long id)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM app_attachment WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>按给定的 id 顺序重排某应用的附件(写 sort_order = 序号)。</summary>
    public void SetAttachmentOrder(IReadOnlyList<long> orderedIds)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        for (int i = 0; i < orderedIds.Count; i++)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE app_attachment SET sort_order = $o WHERE id = $id;";
            cmd.Parameters.AddWithValue("$o", i);
            cmd.Parameters.AddWithValue("$id", orderedIds[i]);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>读取某 exe 路径已缓存的图标 PNG(取任一有图标的匹配行);无则返回 null。</summary>
    public byte[]? GetIconByExePath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT icon_png FROM executable WHERE exe_path = $p AND icon_png IS NOT NULL LIMIT 1;";
        cmd.Parameters.AddWithValue("$p", exePath);
        var res = cmd.ExecuteScalar();
        return res is byte[] bytes ? bytes : null;
    }

    /// <summary>把提取到的图标 PNG 缓存到匹配该路径且尚无图标的 executable 行(幂等)。</summary>
    public void SaveIconByExePath(string? exePath, byte[] png)
    {
        if (string.IsNullOrWhiteSpace(exePath) || png.Length == 0) return;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE executable SET icon_png = $png WHERE exe_path = $p AND icon_png IS NULL;";
        cmd.Parameters.AddWithValue("$png", png);
        cmd.Parameters.AddWithValue("$p", exePath);
        cmd.ExecuteNonQuery();
    }

    /// <summary>读取某应用任一已缓存图标 PNG(跨其全部 executable);无则返回 null。
    /// 按 app 取图使分组/列表即便 exe 路径失效或为空也能显示图标。</summary>
    public byte[]? GetIconByAppId(long appId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT icon_png FROM executable WHERE app_id = $a AND icon_png IS NOT NULL LIMIT 1;";
        cmd.Parameters.AddWithValue("$a", appId);
        var res = cmd.ExecuteScalar();
        return res is byte[] bytes ? bytes : null;
    }

    /// <summary>把提取到的图标 PNG 缓存到该应用的代表性 executable(最小 id)且尚无图标的行(幂等)。</summary>
    public void SaveIconByAppId(long appId, byte[] png)
    {
        if (png.Length == 0) return;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE executable SET icon_png = $png
            WHERE id = (SELECT MIN(id) FROM executable WHERE app_id = $a)
              AND icon_png IS NULL;
            """;
        cmd.Parameters.AddWithValue("$png", png);
        cmd.Parameters.AddWithValue("$a", appId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 导出全部数据为一个自描述数据包(见 docs/DESIGN.md §12.6)。
    /// app/executable 用其本机 id 作为文件内引用键,segment 携带全局 uuid;导入端据此重映射。
    /// </summary>
    public ExportBundle Export()
    {
        var bundle = new ExportBundle
        {
            Schema = 2,
            ExportedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            SourceDevice = GetSetting("device_id") ?? string.Empty,
        };
        using var conn = _db.OpenConnection();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, display_name, track_mode, is_hidden, created_at FROM app;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                bundle.Apps.Add(new ExportApp
                {
                    Id = r.GetInt64(0),
                    DisplayName = r.GetString(1),
                    TrackMode = r.GetString(2),
                    IsHidden = r.GetInt64(3) != 0,
                    CreatedAt = r.GetInt64(4),
                });
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id, app_id, fingerprint, exe_name, exe_path, file_description, company, product_name, first_seen, last_seen, icon_png
                FROM executable;
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
                bundle.Executables.Add(new ExportExecutable
                {
                    Id = r.GetInt64(0),
                    AppId = r.GetInt64(1),
                    Fingerprint = r.GetString(2),
                    ExeName = r.GetString(3),
                    ExePath = r.IsDBNull(4) ? null : r.GetString(4),
                    FileDescription = r.IsDBNull(5) ? null : r.GetString(5),
                    Company = r.IsDBNull(6) ? null : r.GetString(6),
                    ProductName = r.IsDBNull(7) ? null : r.GetString(7),
                    FirstSeen = r.GetInt64(8),
                    LastSeen = r.GetInt64(9),
                    IconPng = r.IsDBNull(10) ? null : (byte[])r.GetValue(10),
                });
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT uuid, executable_id, run_start, start_ts, end_ts, fg_seconds, bg_seconds, device_id, synthetic
                FROM usage_segment;
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
                bundle.Segments.Add(new ExportSegment
                {
                    Uuid = r.GetString(0),
                    ExecutableId = r.GetInt64(1),
                    RunStart = r.GetInt64(2),
                    StartTs = r.GetInt64(3),
                    EndTs = r.GetInt64(4),
                    FgSeconds = r.GetInt64(5),
                    BgSeconds = r.GetInt64(6),
                    DeviceId = r.IsDBNull(7) ? string.Empty : r.GetString(7),
                    Synthetic = r.GetInt64(8) != 0,
                });
        }

        using (var cmd = conn.CreateCommand())
        {
            // 导出携带父分组名(顶层为空),供导入端按名字重建两级层级。
            cmd.CommandText = """
                SELECT g.id, g.name, g.color, g.sort_order, p.name, g.icon_png
                FROM   app_group g
                LEFT JOIN app_group p ON p.id = g.parent_id;
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
                bundle.Groups.Add(new ExportGroup
                {
                    Id = r.GetInt64(0),
                    Name = r.GetString(1),
                    Color = r.IsDBNull(2) ? null : r.GetString(2),
                    SortOrder = r.GetInt32(3),
                    ParentName = r.IsDBNull(4) ? null : r.GetString(4),
                    IconPng = r.IsDBNull(5) ? null : (byte[])r.GetValue(5),
                });
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT group_id, app_id FROM app_group_member;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                bundle.GroupMembers.Add(new ExportGroupMember
                {
                    GroupId = r.GetInt64(0),
                    AppId = r.GetInt64(1),
                });
        }

        return bundle;
    }

    /// <summary>
    /// 导入合并一个数据包(纯追加,见 docs/DESIGN.md §12.6)。对齐规则:
    /// executable 按 <c>fingerprint</c>(完整路径)——命中则复用本机应用,未命中则新建 app + executable;
    /// segment 按全局 <c>uuid</c> 去重(<c>ON CONFLICT DO NOTHING</c>),整体单事务、幂等。
    /// </summary>
    public ImportResult Import(ExportBundle bundle)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int newApps = 0, newExes = 0, matchedExes = 0, newSegs = 0, skipSegs = 0;

        var appById = new Dictionary<long, ExportApp>();
        foreach (var a in bundle.Apps) appById[a.Id] = a;
        var appIdMap = new Dictionary<long, long>();  // 数据包 app id -> 本机新建 app id
        var exeIdMap = new Dictionary<long, long>();  // 数据包 exe id -> 本机 exe id

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        foreach (var e in bundle.Executables)
        {
            // 归一化传入指纹(去掉 MSIX 路径版本号),使旧包/跨版本的 Store 应用能与本机对齐,不再产生重复条目。
            var fp = PackagedAppPath.Normalize(e.Fingerprint) ?? e.Fingerprint;
            using (var find = conn.CreateCommand())
            {
                find.Transaction = tx;
                find.CommandText = "SELECT id, app_id FROM executable WHERE fingerprint = $fp LIMIT 1;";
                find.Parameters.AddWithValue("$fp", fp);
                using var fr = find.ExecuteReader();
                if (fr.Read())
                {
                    exeIdMap[e.Id] = fr.GetInt64(0);     // 路径完全相同 → 复用本机应用
                    // 记录 数据包 app id → 本机 app id,供分组成员对齐(命中项也要能归组)。
                    appIdMap[e.AppId] = fr.GetInt64(1);
                    matchedExes++;
                    continue;
                }
            }

            var localAppId = EnsureImportedApp(conn, tx, appById, appIdMap, e.AppId, now, ref newApps);
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO executable
                        (app_id, fingerprint, exe_name, exe_path, file_description, company, product_name, first_seen, last_seen, icon_png)
                    VALUES ($app, $fp, $name, $path, $desc, $company, $product, $fs, $ls, $icon);
                    SELECT last_insert_rowid();
                    """;
                ins.Parameters.AddWithValue("$app", localAppId);
                ins.Parameters.AddWithValue("$fp", fp);
                ins.Parameters.AddWithValue("$name", e.ExeName);
                ins.Parameters.AddWithValue("$path", (object?)e.ExePath ?? DBNull.Value);
                ins.Parameters.AddWithValue("$desc", (object?)e.FileDescription ?? DBNull.Value);
                ins.Parameters.AddWithValue("$company", (object?)e.Company ?? DBNull.Value);
                ins.Parameters.AddWithValue("$product", (object?)e.ProductName ?? DBNull.Value);
                ins.Parameters.AddWithValue("$fs", e.FirstSeen);
                ins.Parameters.AddWithValue("$ls", e.LastSeen);
                ins.Parameters.AddWithValue("$icon", (object?)e.IconPng ?? DBNull.Value);
                exeIdMap[e.Id] = (long)ins.ExecuteScalar()!;
            }
            newExes++;
        }

        foreach (var s in bundle.Segments)
        {
            if (!exeIdMap.TryGetValue(s.ExecutableId, out var localExeId))
                continue;  // 段引用不到 executable(数据包不完整)→ 跳过
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR IGNORE INTO usage_segment
                    (uuid, executable_id, run_start, start_ts, end_ts, fg_seconds, bg_seconds, device_id, synthetic)
                VALUES ($uuid, $exe, $run, $start, $end, $fg, $bg, $dev, $syn);
                """;
            ins.Parameters.AddWithValue("$uuid", s.Uuid);
            ins.Parameters.AddWithValue("$exe", localExeId);
            ins.Parameters.AddWithValue("$run", s.RunStart);
            ins.Parameters.AddWithValue("$start", s.StartTs);
            ins.Parameters.AddWithValue("$end", s.EndTs);
            ins.Parameters.AddWithValue("$fg", s.FgSeconds);
            ins.Parameters.AddWithValue("$bg", s.BgSeconds);
            ins.Parameters.AddWithValue("$dev", s.DeviceId ?? string.Empty);
            ins.Parameters.AddWithValue("$syn", s.Synthetic ? 1 : 0);
            if (ins.ExecuteNonQuery() > 0) newSegs++; else skipSegs++;
        }

        // 分组:按名字对齐本机分组(不存在则新建),再把成员挂上(忽略应用不会被挂——其在源端已不在成员表)。
        if (bundle.Groups.Count > 0)
        {
            // 数据包 group id -> 本机 group id。
            var groupIdMap = new Dictionary<long, long>();
            foreach (var g in bundle.Groups)
            {
                if (string.IsNullOrWhiteSpace(g.Name)) continue;
                long localGroupId;
                using (var find = conn.CreateCommand())
                {
                    find.Transaction = tx;
                    find.CommandText = "SELECT id FROM app_group WHERE name = $n LIMIT 1;";
                    find.Parameters.AddWithValue("$n", g.Name);
                    var res = find.ExecuteScalar();
                    if (res is not null and not DBNull)
                        localGroupId = (long)res;
                    else
                    {
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = """
                            INSERT INTO app_group(name, color, sort_order, icon_png, created_at)
                            VALUES($n, $c, COALESCE((SELECT MAX(sort_order) FROM app_group), 0) + 1, $icon, $now);
                            SELECT last_insert_rowid();
                            """;
                        ins.Parameters.AddWithValue("$n", g.Name);
                        ins.Parameters.AddWithValue("$c", (object?)g.Color ?? DBNull.Value);
                        ins.Parameters.AddWithValue("$icon", (object?)g.IconPng ?? DBNull.Value);
                        ins.Parameters.AddWithValue("$now", now);
                        localGroupId = (long)ins.ExecuteScalar()!;
                    }
                }
                groupIdMap[g.Id] = localGroupId;
            }

            // 重建两级层级:按父分组名把子分组挂到本机对应父分组下(仅处理导入时新建/存在的顶层名)。
            var localIdByName = new Dictionary<string, long>();
            foreach (var g in bundle.Groups)
                if (!string.IsNullOrWhiteSpace(g.Name) && groupIdMap.TryGetValue(g.Id, out var lid))
                    localIdByName[g.Name] = lid;
            foreach (var g in bundle.Groups)
            {
                if (string.IsNullOrWhiteSpace(g.ParentName)) continue;
                if (!groupIdMap.TryGetValue(g.Id, out var childLocal)) continue;
                if (!localIdByName.TryGetValue(g.ParentName, out var parentLocal)) continue;
                if (childLocal == parentLocal) continue;
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                // 仅当本机该子分组尚无父时才设置,避免覆盖用户已有层级。
                upd.CommandText = "UPDATE app_group SET parent_id = $p WHERE id = $c AND parent_id IS NULL;";
                upd.Parameters.AddWithValue("$p", parentLocal);
                upd.Parameters.AddWithValue("$c", childLocal);
                upd.ExecuteNonQuery();
            }

            foreach (var m in bundle.GroupMembers)
            {
                if (!groupIdMap.TryGetValue(m.GroupId, out var localGroupId)) continue;
                if (!appIdMap.TryGetValue(m.AppId, out var localAppId)) continue;  // 应用未导入(无 exe)则跳过
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT OR IGNORE INTO app_group_member(group_id, app_id) VALUES($g, $a);";
                ins.Parameters.AddWithValue("$g", localGroupId);
                ins.Parameters.AddWithValue("$a", localAppId);
                ins.ExecuteNonQuery();
            }
        }

        tx.Commit();
        return new ImportResult(newSegs, skipSegs, newApps, newExes, matchedExes);
    }

    /// <summary>为导入的新指纹按需建立本机 app(同一数据包 app 只建一次),返回本机 app id。</summary>
    private static long EnsureImportedApp(
        SqliteConnection conn, SqliteTransaction tx,
        Dictionary<long, ExportApp> appById, Dictionary<long, long> appIdMap,
        long bundleAppId, long now, ref int newApps)
    {
        if (appIdMap.TryGetValue(bundleAppId, out var existing)) return existing;

        appById.TryGetValue(bundleAppId, out var a);
        using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = """
            INSERT INTO app (display_name, track_mode, is_hidden, created_at)
            VALUES ($name, $mode, $hidden, $created);
            SELECT last_insert_rowid();
            """;
        ins.Parameters.AddWithValue("$name", string.IsNullOrWhiteSpace(a?.DisplayName) ? "Imported" : a!.DisplayName);
        ins.Parameters.AddWithValue("$mode", string.IsNullOrWhiteSpace(a?.TrackMode) ? "DEFAULT" : a!.TrackMode);
        ins.Parameters.AddWithValue("$hidden", a?.IsHidden == true ? 1 : 0);
        ins.Parameters.AddWithValue("$created", a is { CreatedAt: > 0 } ? a.CreatedAt : now);
        var id = (long)ins.ExecuteScalar()!;
        appIdMap[bundleAppId] = id;
        newApps++;
        return id;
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

    private static string DeriveDisplayName(string? exePath, string? productName, string? fileDescription, string exeName)
    {
        // 默认名优先使用可执行文件所在文件夹名(MOD/绿色游戏通常一个目录一个版本,更直观)。
        var folder = FolderNameOf(exePath);
        if (!string.IsNullOrWhiteSpace(folder)) return folder!;
        if (!string.IsNullOrWhiteSpace(productName)) return productName!;
        if (!string.IsNullOrWhiteSpace(fileDescription)) return fileDescription!;
        return exeName;
    }

    /// <summary>取路径所在目录的名称(如 d:\a\game\x.exe -> game);取不到返回 null。</summary>
    public static string? FolderNameOf(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        try
        {
            var dir = System.IO.Path.GetDirectoryName(exePath);
            if (string.IsNullOrWhiteSpace(dir)) return null;
            var name = System.IO.Path.GetFileName(dir.TrimEnd(
                System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch
        {
            return null;
        }
    }
}
