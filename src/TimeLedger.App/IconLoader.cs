using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace TimeLedger.App;

/// <summary>从可执行文件提取图标并缓存为 WPF ImageSource。</summary>
public static class IconLoader
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();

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

    /// <summary>按 exe 路径取图标(缓存);取不到则返回通用占位图标。</summary>
    public static ImageSource? Load(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return Placeholder.Value;
        return Cache.GetOrAdd(exePath, Extract) ?? Placeholder.Value;
    }

    private static ImageSource? Extract(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var icon = Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            var src = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();   // 跨线程安全
            return src;
        }
        catch
        {
            return null;
        }
    }
}
