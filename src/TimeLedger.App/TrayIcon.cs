using System.Drawing;
using System.Windows;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace TimeLedger.App;

/// <summary>
/// 系统托盘图标:常驻托盘,提供「打开主窗口 / 退出」菜单。
/// 关闭主窗口仅最小化到托盘,采集后台持续运行;退出由托盘菜单触发。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Action _openWindow;
    private readonly Action _exit;

    public TrayIcon(Action openWindow, Action exit, Drawing.Icon? icon = null)
    {
        _openWindow = openWindow;
        _exit = exit;

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("打开主窗口", null, (_, _) => _openWindow());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => _exit());

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = icon ?? Drawing.SystemIcons.Application,
            Visible = true,
            Text = "Time Ledger",
            ContextMenuStrip = menu,
        };
        _notifyIcon.DoubleClick += (_, _) => _openWindow();
    }

    /// <summary>更新托盘悬停提示。</summary>
    public void SetTooltip(string text)
    {
        // NotifyIcon.Text 上限 63 字符。
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
