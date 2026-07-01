using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;

namespace TimeLedger.App;

// App self icon: prefer embedded app.ico (matches exe icon), fall back to a drawn clock.
public static class AppIconFactory
{
#if DEBUG
    private static readonly Drawing.Color BgFrom = Drawing.Color.FromArgb(0x25, 0x63, 0xEB);
    private static readonly Drawing.Color BgTo = Drawing.Color.FromArgb(0x1E, 0x40, 0xAF);
#else
    private static readonly Drawing.Color BgFrom = Drawing.Color.FromArgb(0x16, 0xA3, 0x4A);
    private static readonly Drawing.Color BgTo = Drawing.Color.FromArgb(0x15, 0x80, 0x3D);
#endif

    private static Stream? OpenEmbeddedIcon()
        => Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico");

    public static Drawing.Bitmap CreateBitmap(int size = 256)
    {
        var bmp = new Drawing.Bitmap(size, size);
        using var g = Drawing.Graphics.FromImage(bmp);
        g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Drawing.Color.Transparent);

        var rect = new Drawing.RectangleF(0, 0, size, size);
        using (var path = RoundedRect(rect, size * 0.22f))
        using (var brush = new Drawing2D.LinearGradientBrush(
            rect, BgFrom, BgTo, Drawing2D.LinearGradientMode.ForwardDiagonal))
        {
            g.FillPath(brush, path);
        }

        var cx = size / 2f;
        var cy = size / 2f;
        var r = size * 0.30f;
        using (var pen = new Drawing.Pen(Drawing.Color.White, size * 0.045f))
        {
            g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
            g.DrawLine(pen, cx, cy, cx, cy - r * 0.55f);
            g.DrawLine(pen, cx, cy, cx + r * 0.62f, cy + r * 0.18f);
        }
        using (var dot = new Drawing.SolidBrush(Drawing.Color.White))
        {
            var d = size * 0.05f;
            g.FillEllipse(dot, cx - d / 2, cy - d / 2, d, d);
        }

        return bmp;
    }

    public static ImageSource CreateImageSource()
    {
        try
        {
            using var s = OpenEmbeddedIcon();
            if (s is not null)
            {
                var decoder = new IconBitmapDecoder(
                    s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                BitmapFrame best = decoder.Frames[0];
                foreach (var f in decoder.Frames)
                {
                    if (f.PixelWidth > best.PixelWidth) best = f;
                }
                best.Freeze();
                return best;
            }
        }
        catch { }

        using var bmp = CreateBitmap(256);
        var src = Imaging.CreateBitmapSourceFromHBitmap(
            bmp.GetHbitmap(),
            IntPtr.Zero,
            Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        return src;
    }

    public static Drawing.Icon CreateTrayIcon()
    {
        try
        {
            using var s = OpenEmbeddedIcon();
            if (s is not null)
            {
                return new Drawing.Icon(s, new Drawing.Size(32, 32));
            }
        }
        catch { }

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