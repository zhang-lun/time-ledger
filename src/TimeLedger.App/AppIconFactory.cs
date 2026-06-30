using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;

namespace TimeLedger.App;

/// <summary>程序自身图标:运行时自动绘制一个时钟徽标(无需外部资源)。</summary>
public static class AppIconFactory
{
    // 背景渐变色:正式版偏绿,开发版偏蓝,便于同机区分两版。
#if DEBUG
    private static readonly Drawing.Color BgFrom = Drawing.Color.FromArgb(0x25, 0x63, 0xEB); // 蓝
    private static readonly Drawing.Color BgTo = Drawing.Color.FromArgb(0x1E, 0x40, 0xAF);
#else
    private static readonly Drawing.Color BgFrom = Drawing.Color.FromArgb(0x16, 0xA3, 0x4A); // 绿
    private static readonly Drawing.Color BgTo = Drawing.Color.FromArgb(0x15, 0x80, 0x3D);
#endif

    /// <summary>生成应用图标位图(圆角渐变底 + 白色时钟)。</summary>
    public static Drawing.Bitmap CreateBitmap(int size = 256)
    {
        var bmp = new Drawing.Bitmap(size, size);
        using var g = Drawing.Graphics.FromImage(bmp);
        g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Drawing.Color.Transparent);

        // 圆角渐变背景
        var rect = new Drawing.RectangleF(0, 0, size, size);
        using (var path = RoundedRect(rect, size * 0.22f))
        using (var brush = new Drawing2D.LinearGradientBrush(
            rect, BgFrom, BgTo, Drawing2D.LinearGradientMode.ForwardDiagonal))
        {
            g.FillPath(brush, path);
        }

        // 时钟表盘
        var cx = size / 2f;
        var cy = size / 2f;
        var r = size * 0.30f;
        using (var pen = new Drawing.Pen(Drawing.Color.White, size * 0.045f))
        {
            g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
            // 时针 / 分针
            g.DrawLine(pen, cx, cy, cx, cy - r * 0.55f);          // 12 点方向
            g.DrawLine(pen, cx, cy, cx + r * 0.62f, cy + r * 0.18f); // 约 4 点方向
        }
        using (var dot = new Drawing.SolidBrush(Drawing.Color.White))
        {
            var d = size * 0.05f;
            g.FillEllipse(dot, cx - d / 2, cy - d / 2, d, d);
        }

        return bmp;
    }

    /// <summary>用于窗口/任务栏的 WPF 图标。</summary>
    public static ImageSource CreateImageSource()
    {
        using var bmp = CreateBitmap(256);
        var src = Imaging.CreateBitmapSourceFromHBitmap(
            bmp.GetHbitmap(),
            IntPtr.Zero,
            Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        return src;
    }

    /// <summary>用于系统托盘的 GDI 图标(调用方负责保持存活)。</summary>
    public static Drawing.Icon CreateTrayIcon()
    {
        using var bmp = CreateBitmap(64);
        var hicon = bmp.GetHicon();
        return (Drawing.Icon)Drawing.Icon.FromHandle(hicon).Clone();
    }

    private static Drawing2D.GraphicsPath RoundedRect(Drawing.RectangleF r, float radius)
    {
        var d = radius * 2;
        var path = new Drawing2D.GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
