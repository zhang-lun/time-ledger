using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TimeLedger.Core.Data;
using Drawing = System.Drawing;

namespace TimeLedger.App;

/// <summary>
/// 从可执行文件提取图标并缓存为 WPF ImageSource。三级取图:
/// 内存缓存 → 数据库缓存(<see cref="TrackingRepository"/> 的 icon_png)→ 从 exe 文件提取。
/// 首次从文件提取后会把 PNG 落库,这样重启后无需重复提取,且跨机导入的记录即使本机
/// 缺少该 exe 也能显示图标(DB 缓存命中优先于文件是否存在)。
/// </summary>
public static class IconLoader
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();
    private static TrackingRepository? _repo;

    /// <summary>注入仓储以启用数据库图标缓存(在宿主启动后调用一次)。</summary>
    public static void Initialize(TrackingRepository repo) => _repo = repo;

    // 取不到真实图标时的通用占位图标(系统默认应用图标)。
    private static readonly Lazy<ImageSource?> Placeholder = new(() =>
    {
        try
        {
            using var ic = Drawing.SystemIcons.Application;
            var src = Imaging.CreateBitmapSourceFromHIcon(
                ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch
        {
            return null;
        }
    });

    /// <summary>按 exe 路径取图标(三级缓存);取不到则返回通用占位图标。</summary>
    public static ImageSource? Load(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return Placeholder.Value;
        return Cache.GetOrAdd(exePath, Resolve) ?? Placeholder.Value;
    }

    /// <summary>
    /// 按「应用」取图标(供分组/列表各处统一显示)。取图顺序:
    /// 内存缓存 → 数据库按 app 缓存(即便 exe 缺失/路径为空也能命中) → 从 exe 文件提取。
    /// 首次从文件提取成功后落库(按 app),使重启/导出/其它视图复用同一份图标。
    /// </summary>
    public static ImageSource? LoadForApp(long appId, string? exePath)
    {
        var key = $"app:{appId}";
        // 只缓存"成功"的图标:失败时不写缓存,下一次刷新可重试。
        // 这样某个视图(如实时页,进程在跑时 exe 必然存在)首次抽取成功并落库后,
        // 分组/关注等各处随后都能命中同一份图标。
        if (Cache.TryGetValue(key, out var cached) && cached is not null)
            return cached;
        var resolved = ResolveForApp(appId, exePath);
        if (resolved is not null) Cache[key] = resolved;
        return resolved ?? Placeholder.Value;
    }

    private static ImageSource? ResolveForApp(long appId, string? exePath)
    {
        // 1) 数据库按 app 的图标缓存:跨其全部 executable,exe 失效/路径为空也能显示。
        try
        {
            var png = _repo?.GetIconByAppId(appId);
            if (png is { Length: > 0 } && Decode(png) is { } fromDb)
                return fromDb;
        }
        catch { /* 忽略,继续尝试从文件提取 */ }

        // 2) 从 exe 文件提取,成功则落库(按 app)供下次/其它视图/导出复用。
        var extracted = Extract(exePath);
        if (extracted.Source is { } src)
        {
            try { if (extracted.Png is { Length: > 0 }) _repo?.SaveIconByAppId(appId, extracted.Png); }
            catch { /* 落库失败不影响显示 */ }
            return src;
        }
        return null;
    }

    private static ImageSource? Resolve(string path)
    {
        // 1) 数据库缓存(含跨机导入携带的图标):即便本机没有该文件也能显示。
        try
        {
            var png = _repo?.GetIconByExePath(path);
            if (png is { Length: > 0 } && Decode(png) is { } fromDb)
                return fromDb;
        }
        catch { /* 忽略,继续尝试从文件提取 */ }

        // 2) 从 exe 文件提取,成功则落库供下次/其它机复用。
        var extracted = Extract(path);
        if (extracted.Source is { } src)
        {
            try { if (extracted.Png is { Length: > 0 }) _repo?.SaveIconByExePath(path, extracted.Png); }
            catch { /* 落库失败不影响显示 */ }
            return src;
        }
        return null;
    }

    private static (ImageSource? Source, byte[]? Png) Extract(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return (null, null);
            using var icon = Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null) return (null, null);
            var src = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();   // 跨线程安全
            return (src, Encode(src));
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>把 BitmapSource 编码为 PNG 字节。</summary>
    private static byte[]? Encode(BitmapSource src)
    {
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把 PNG 字节解码为可冻结的 ImageSource。</summary>
    private static ImageSource? Decode(byte[] png)
    {
        try
        {
            using var ms = new MemoryStream(png);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把 PNG 字节解码为可显示的 ImageSource(供分组自定义图标显示);失败返回 null。</summary>
    public static ImageSource? FromPng(byte[]? png)
        => png is { Length: > 0 } ? Decode(png) : null;

    /// <summary>
    /// 从图标/图片文件(.ico/.png/.jpg/.exe 等)读取并规范化为 32×32 PNG 字节,供分组自定义图标存库。
    /// .exe/.ico 走系统图标提取;其它按图片解码。失败返回 null。
    /// </summary>
    public static byte[]? EncodeIconFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            BitmapSource? src = null;
            if (ext is ".exe" or ".ico" or ".lnk")
            {
                using var icon = Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon is not null)
                    src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
            else
            {
                var decoded = new BitmapImage();
                decoded.BeginInit();
                decoded.CacheOption = BitmapCacheOption.OnLoad;
                decoded.UriSource = new Uri(path);
                decoded.DecodePixelWidth = 32;
                decoded.EndInit();
                decoded.Freeze();
                src = decoded;
            }
            return src is null ? null : Encode(src);
        }
        catch
        {
            return null;
        }
    }
}
