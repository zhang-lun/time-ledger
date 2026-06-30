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
        if (!ColumnExists(conn, "usage_session", "run_start"))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "ALTER TABLE usage_session ADD COLUMN run_start INTEGER NOT NULL DEFAULT 0;";
            cmd.ExecuteNonQuery();
        }

        if (GetSetting(conn, "migrated_v2") is null)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    INSERT INTO usage_stat (executable_id, run_start, foreground_seconds, background_seconds, updated_at)
                    SELECT executable_id, run_start, SUM(active_seconds + idle_seconds), 0, strftime('%s','now')
                    FROM usage_session
                    GROUP BY executable_id, run_start
                    ON CONFLICT(executable_id, run_start) DO NOTHING;";
                cmd.ExecuteNonQuery();
            }
            SetSetting(conn, "migrated_v2", "1");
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
            last_seen        INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS usage_session (
            id             INTEGER PRIMARY KEY,
            executable_id  INTEGER NOT NULL REFERENCES executable(id),
            window_title   TEXT,
            start_ts       INTEGER NOT NULL,
            end_ts         INTEGER,
            active_seconds INTEGER NOT NULL DEFAULT 0,
            idle_seconds   INTEGER NOT NULL DEFAULT 0,
            run_start      INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS idx_session_start ON usage_session(start_ts);
        CREATE INDEX IF NOT EXISTS idx_session_exe   ON usage_session(executable_id);

        CREATE TABLE IF NOT EXISTS usage_stat (
            executable_id      INTEGER NOT NULL REFERENCES executable(id),
            run_start          INTEGER NOT NULL,
            foreground_seconds INTEGER NOT NULL DEFAULT 0,
            background_seconds INTEGER NOT NULL DEFAULT 0,
            updated_at         INTEGER NOT NULL,
            PRIMARY KEY (executable_id, run_start)
        );

        CREATE TABLE IF NOT EXISTS launch_entry (
            id           INTEGER PRIMARY KEY,
            app_id       INTEGER REFERENCES app(id),
            display_name TEXT    NOT NULL,
            exe_path     TEXT    NOT NULL,
            arguments    TEXT,
            working_dir  TEXT,
            created_at   INTEGER NOT NULL,
            last_used    INTEGER
        );";
}
