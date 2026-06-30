using System.IO;

namespace TimeLedger.App;

/// <summary>
/// 本机路径与标识解析。Debug 与 Release 使用隔离的数据库与自启项,
/// 这样同机同时运行开发版与正式版不会互相污染数据、不会抢占开机自启。
/// </summary>
public static class AppPaths
{
#if DEBUG
    public const bool IsDev = true;
    public const string AutoStartKey = "TimeLedger-Dev";
    private const string DbFileName = "time-ledger-dev.db";
#else
    public const bool IsDev = false;
    public const string AutoStartKey = "TimeLedger";
    private const string DbFileName = "time-ledger.db";
#endif

    /// <summary>单实例互斥体名(Debug 与 Release 不同 → 跨版本可同时运行,同版本只允许一个)。</summary>
    public const string SingleInstanceMutex = "Local\\TimeLedger.SingleInstance." + AutoStartKey;

    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TimeLedger");

    /// <summary>正式版数据库路径(两版都能看到,用于 dev 首次播种)。</summary>
    public static string ProdDbPath => Path.Combine(Dir, "time-ledger.db");

    /// <summary>当前构建使用的数据库路径(Debug=dev 库,Release=正式库)。</summary>
    public static string DbPath => Path.Combine(Dir, DbFileName);

    /// <summary>
    /// Debug 首次运行时,若 dev 库尚不存在而正式库存在,则把正式库复制一份作为 dev 起点。
    /// 仅 Debug 生效;复制连同 WAL/SHM 一并带上以保证数据完整。
    /// </summary>
    public static void SeedDevDbIfNeeded()
    {
#if DEBUG
        Directory.CreateDirectory(Dir);
        if (File.Exists(DbPath)) return;          // dev 库已存在,不覆盖
        if (!File.Exists(ProdDbPath)) return;     // 没有正式库可播种

        File.Copy(ProdDbPath, DbPath, overwrite: false);
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var src = ProdDbPath + suffix;
            if (File.Exists(src)) File.Copy(src, DbPath + suffix, overwrite: false);
        }
#endif
    }
}
