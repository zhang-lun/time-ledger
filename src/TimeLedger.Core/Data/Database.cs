using Microsoft.Data.Sqlite;

namespace TimeLedger.Core.Data;

/// <summary>
/// SQLite 连接工厂与建表/迁移。数据库默认位于
/// %LOCALAPPDATA%\TimeLedger\time-ledger.db,首次运行自动创建。
/// </summary>
public sealed class Database
{
    private readonly string _connectionString;

    public Database(string? dbPath = null)
    {
        DbPath = dbPath ?? GetDefaultDbPath();
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
    }

    public string DbPath { get; }

    public static string GetDefaultDbPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TimeLedger");
        return Path.Combine(dir, "time-ledger.db");
    }

    public SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=3000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    /// <summary>创建所有表(若不存在)。后续可在此加入版本化迁移。</summary>
    public void Initialize()
    {
        using var conn = OpenConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = SchemaSql;
            cmd.ExecuteNonQuery();
        }

        Migrate(conn);
    }

    /// <summary>幂等的增量迁移:为旧库补齐新增列/表。</summary>
    private static void Migrate(SqliteConnection conn)
    {
        // v3:指纹方案升级——cp 指纹(company|product)补入 exe_name,
        // 与新版 AppFingerprint 对齐,避免不同程序共享版本元数据时相互覆盖。
        // 不迁移则旧条目在新方案下会被当成新应用重复登记、丢失累计。
        if (GetSetting(conn, "migrated_v3") is null)
        {
            using (var cmd = conn.CreateCommand())
            {
                // 仅处理尚未带文件名后缀的旧 cp 指纹;exe_name 统一小写以匹配 ToLowerInvariant。
                cmd.CommandText = @"
                    UPDATE executable
                    SET    fingerprint = fingerprint || '|' || lower(exe_name)
                    WHERE  fingerprint LIKE 'cp:%';";
                cmd.ExecuteNonQuery();
            }
            SetSetting(conn, "migrated_v3", "1");
        }

        // v4:指纹改以完整 exe 路径为主键(p:),彻底区分同一引擎 MOD 出来、
        // 公司/产品/文件名都相同、仅安装目录不同的程序。把已有 exe_path 转成路径指纹。
        // 安全去重:同一路径只取最小 id 的一行迁移,且避免与现有指纹冲突(UNIQUE 约束)。
        if (GetSetting(conn, "migrated_v4") is null)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    UPDATE executable
                    SET    fingerprint = 'p:' || lower(exe_path)
                    WHERE  exe_path IS NOT NULL
                      AND  fingerprint <> 'p:' || lower(exe_path)
                      AND  id = (SELECT MIN(e2.id) FROM executable e2
                                 WHERE lower(e2.exe_path) = lower(executable.exe_path))
                      AND  NOT EXISTS (SELECT 1 FROM executable e3
                                       WHERE e3.fingerprint = 'p:' || lower(executable.exe_path)
                                         AND e3.id <> executable.id);";
                cmd.ExecuteNonQuery();
            }
            SetSetting(conn, "migrated_v4", "1");
        }

        // v5:默认显示名改为可执行文件所在文件夹名。一次性刷新现有记录的 app.display_name。
        if (GetSetting(conn, "migrated_v5") is null)
        {
            RefreshDisplayNamesToFolder(conn);
            SetSetting(conn, "migrated_v5", "1");
        }

        // v6:切换到使用分段模型(docs/DESIGN.md §12)。旧的 usage_stat/usage_session 计数数据全部清除,
        // usage_stat 由 usage_segment 派生为视图。usage_segment 表本身已由 SchemaSql 创建。
        if (GetSetting(conn, "migrated_v6") is null)
        {
            using (var drop = conn.CreateCommand())
            {
                drop.CommandText = "DROP TABLE IF EXISTS usage_session; DROP TABLE IF EXISTS daily_rollup;";
                drop.ExecuteNonQuery();
            }

            // usage_stat 旧为表、现为视图:按当前类型选择正确的删除语句,再重建视图。
            var statType = GetObjectType(conn, "usage_stat");
            if (statType == "table")
            {
                using var dt = conn.CreateCommand();
                dt.CommandText = "DROP TABLE usage_stat;";
                dt.ExecuteNonQuery();
            }
            else if (statType == "view")
            {
                using var dv = conn.CreateCommand();
                dv.CommandText = "DROP VIEW usage_stat;";
                dv.ExecuteNonQuery();
            }

            using (var cv = conn.CreateCommand())
            {
                cv.CommandText = @"
                    CREATE VIEW usage_stat AS
                    SELECT executable_id, run_start,
                           SUM(fg_seconds) AS foreground_seconds,
                           SUM(bg_seconds) AS background_seconds,
                           MAX(end_ts)     AS updated_at
                    FROM   usage_segment
                    GROUP  BY executable_id, run_start;";
                cv.ExecuteNonQuery();
            }
            SetSetting(conn, "migrated_v6", "1");
        }

        // v7:为 executable 增加图标列(缓存 exe 图标 PNG,支持重启/跨机导入后仍能显示)。
        if (!ColumnExists(conn, "executable", "icon_png"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "ALTER TABLE executable ADD COLUMN icon_png BLOB;";
            cmd.ExecuteNonQuery();
        }

        // v8:附件排序列。
        if (!ColumnExists(conn, "app_attachment", "sort_order"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "ALTER TABLE app_attachment ADD COLUMN sort_order INTEGER NOT NULL DEFAULT 0;";
            cmd.ExecuteNonQuery();
        }

        // v10:分组二级化——为旧库的 app_group 补 parent_id 列(顶层为空,子分组指向父)。
        if (!ColumnExists(conn, "app_group", "parent_id"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "ALTER TABLE app_group ADD COLUMN parent_id INTEGER;";
            cmd.ExecuteNonQuery();
        }

        // v11:分组自定义图标(PNG),为旧库补 icon_png 列。空则回退到文件夹图标。
        if (!ColumnExists(conn, "app_group", "icon_png"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "ALTER TABLE app_group ADD COLUMN icon_png BLOB;";
            cmd.ExecuteNonQuery();
        }

        // v9:预置默认分组(游戏 / 办公),仅在本版本首次运行时执行一次(seeded_default_groups 守卫)。
        // 按名字去重:已存在同名分组则跳过,既给新用户预置,也不破坏老用户已建的自定义分组。
        if (GetSetting(conn, "seeded_default_groups") is null)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var defaults = new[] { ("游戏", "#DB2777"), ("办公", "#2563EB") };
            var order = 0;
            foreach (var (name, color) in defaults)
            {
                using var ins = conn.CreateCommand();
                ins.CommandText = """
                    INSERT INTO app_group(name, color, sort_order, created_at)
                    SELECT $n, $c, $o, $t
                    WHERE NOT EXISTS (SELECT 1 FROM app_group WHERE name = $n);
                    """;
                ins.Parameters.AddWithValue("$n", name);
                ins.Parameters.AddWithValue("$c", color);
                ins.Parameters.AddWithValue("$o", order++);
                ins.Parameters.AddWithValue("$t", now);
                ins.ExecuteNonQuery();
            }
            SetSetting(conn, "seeded_default_groups", "1");
        }
    }

    /// <summary>返回 sqlite_master 中某对象的类型(table/view/index...);不存在返回 null。</summary>
    private static string? GetObjectType(SqliteConnection conn, string name)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT type FROM sqlite_master WHERE name = $n LIMIT 1;";
        cmd.Parameters.AddWithValue("$n", name);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>把各应用的显示名刷新为代表性可执行文件所在文件夹名(取不到则保持原名)。</summary>
    private static void RefreshDisplayNamesToFolder(SqliteConnection conn)
    {
        var updates = new List<(long AppId, string Name)>();
        using (var read = conn.CreateCommand())
        {
            // 每个 app 取最小 id 的 executable 作为代表(与改绑/详情逻辑一致)。
            read.CommandText = @"
                SELECT a.id, e.exe_path
                FROM   app a
                JOIN   executable e ON e.id = (SELECT MIN(id) FROM executable WHERE app_id = a.id)
                WHERE  e.exe_path IS NOT NULL;";
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                var appId = reader.GetInt64(0);
                var folder = TrackingRepository.FolderNameOf(reader.GetString(1));
                if (!string.IsNullOrWhiteSpace(folder)) updates.Add((appId, folder!));
            }
        }

        foreach (var (appId, name) in updates)
        {
            using var upd = conn.CreateCommand();
            upd.CommandText = "UPDATE app SET display_name = $name WHERE id = $id;";
            upd.Parameters.AddWithValue("$name", name);
            upd.Parameters.AddWithValue("$id", appId);
            upd.ExecuteNonQuery();
        }
    }

    private static string? GetSetting(SqliteConnection conn, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM setting WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    private static void SetSetting(SqliteConnection conn, string key, string value)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO setting(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    private static bool ColumnExists(SqliteConnection conn, string table, string column)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private const string SchemaSql = @"
        CREATE TABLE IF NOT EXISTS app (
            id           INTEGER PRIMARY KEY,
            display_name TEXT    NOT NULL,
            track_mode   TEXT    NOT NULL DEFAULT 'DEFAULT',
            is_hidden    INTEGER NOT NULL DEFAULT 0,
            created_at   INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS setting (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS executable (
            id               INTEGER PRIMARY KEY,
            app_id           INTEGER NOT NULL REFERENCES app(id),
            fingerprint      TEXT    NOT NULL UNIQUE,
            exe_name         TEXT    NOT NULL,
            exe_path         TEXT,
            file_description TEXT,
            company          TEXT,
            product_name     TEXT,
            first_seen       INTEGER NOT NULL,
            last_seen        INTEGER NOT NULL,
            icon_png         BLOB
        );

        -- 事实源:一段连续使用一行(见 docs/DESIGN.md §12)。不可变。
        CREATE TABLE IF NOT EXISTS usage_segment (
            id            INTEGER PRIMARY KEY,
            uuid          TEXT    NOT NULL UNIQUE,
            executable_id INTEGER NOT NULL REFERENCES executable(id),
            run_start     INTEGER NOT NULL,
            start_ts      INTEGER NOT NULL,
            end_ts        INTEGER NOT NULL,
            fg_seconds    INTEGER NOT NULL DEFAULT 0,
            bg_seconds    INTEGER NOT NULL DEFAULT 0,
            device_id     TEXT    NOT NULL DEFAULT '',
            synthetic     INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS idx_segment_exe_start ON usage_segment(executable_id, start_ts);
        CREATE INDEX IF NOT EXISTS idx_segment_start     ON usage_segment(start_ts);

        -- 兼容视图:把段聚合回旧的 (exe, run) 计数,使现有读查询零改动。
        CREATE VIEW IF NOT EXISTS usage_stat AS
        SELECT executable_id, run_start,
               SUM(fg_seconds) AS foreground_seconds,
               SUM(bg_seconds) AS background_seconds,
               MAX(end_ts)     AS updated_at
        FROM   usage_segment
        GROUP  BY executable_id, run_start;

        CREATE TABLE IF NOT EXISTS launch_entry (
            id           INTEGER PRIMARY KEY,
            app_id       INTEGER REFERENCES app(id),
            display_name TEXT    NOT NULL,
            exe_path     TEXT    NOT NULL,
            arguments    TEXT,
            working_dir  TEXT,
            created_at   INTEGER NOT NULL,
            last_used    INTEGER
        );

        CREATE TABLE IF NOT EXISTS app_attachment (
            id         INTEGER PRIMARY KEY,
            app_id     INTEGER NOT NULL REFERENCES app(id),
            name       TEXT    NOT NULL,
            path       TEXT    NOT NULL,
            created_at INTEGER NOT NULL,
            sort_order INTEGER NOT NULL DEFAULT 0
        );

        -- 自定义分组(应用可分属多个分组,多对多)。parent_id 支持两级:顶层分组 parent_id 为空,子分组指向其父。
        CREATE TABLE IF NOT EXISTS app_group (
            id         INTEGER PRIMARY KEY,
            name       TEXT    NOT NULL,
            color      TEXT,
            sort_order INTEGER NOT NULL DEFAULT 0,
            parent_id  INTEGER,
            icon_png   BLOB,
            created_at INTEGER NOT NULL
        );

        -- 分组成员关联表。删除分组时先删本表对应行,成员自动回落「未分组」。
        CREATE TABLE IF NOT EXISTS app_group_member (
            group_id INTEGER NOT NULL REFERENCES app_group(id),
            app_id   INTEGER NOT NULL REFERENCES app(id),
            PRIMARY KEY (group_id, app_id)
        );
        CREATE INDEX IF NOT EXISTS idx_agm_app   ON app_group_member(app_id);
        CREATE INDEX IF NOT EXISTS idx_agm_group ON app_group_member(group_id);";
}
