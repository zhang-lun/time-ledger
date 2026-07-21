using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using TimeLedger.Core.Models;
using TextBox = System.Windows.Controls.TextBox;
using TextBlock = System.Windows.Controls.TextBlock;
using Grid = System.Windows.Controls.Grid;
using RowDefinition = System.Windows.Controls.RowDefinition;
using MessageBox = System.Windows.MessageBox;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace TimeLedger.App;

/// <summary>关注应用的详情面板:展示基础信息,并可在资源管理器中定位可执行文件。</summary>
public partial class AppDetailsWindow : Window
{
    private readonly string? _exePath;

    public AppDetailsWindow(AppDetails d)
        : this(d, System.Array.Empty<(long, string, string?)>())
    {
    }

    public AppDetailsWindow(AppDetails d, IReadOnlyList<(long ExeId, string ExeName, string? ExePath)> executables)
    {
        InitializeComponent();

        _exePath = d.ExePath;
        AppIcon.Source = IconLoader.Load(d.ExePath);
        AppName.Text = d.DisplayName;
        AppMode.Text = d.TrackMode switch
        {
            TrackMode.Always => "关注(落盘统计)",
            TrackMode.Never => "忽略",
            _ => "默认",
        };

        var fileExists = !string.IsNullOrWhiteSpace(d.ExePath) && File.Exists(d.ExePath);
        OpenFolderButton.IsEnabled = fileExists;

        // 合并后一个应用可能含多个可执行文件:优先展示全部,便于确认合并结果。
        if (executables.Count > 1)
        {
            AddRow("可执行文件", $"共 {executables.Count} 个(已合并)");
            foreach (var (_, exeName, exePath) in executables)
            {
                var exists = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
                AddRow("· " + exeName, exePath is null ? null : (exists ? exePath : exePath + "  (文件不存在)"));
            }
        }
        else
        {
            AddRow("可执行文件", d.ExeName);
            AddRow("完整路径", d.ExePath is null ? null : (fileExists ? d.ExePath : d.ExePath + "  (文件不存在)"));
        }
        AddRow("产品名", d.ProductName);
        AddRow("公司", d.Company);
        AddRow("文件描述", d.FileDescription);
        AddRow("前台时间", FormatDuration(d.ForegroundSeconds));
        AddRow("后台时间", FormatDuration(d.BackgroundSeconds));
        AddRow("累计时间", FormatDuration(d.ForegroundSeconds + d.BackgroundSeconds));
        AddRow("首次发现", FormatTime(d.FirstSeen));
        AddRow("最近使用", FormatTime(d.LastSeen));
        AddRow("加入时间", FormatTime(d.CreatedAt));
        AddRow("识别指纹", d.Fingerprint);
    }

    private int _row;

    private void AddRow(string label, string? value)
    {
        InfoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var key = new TextBlock
        {
            Text = label,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            FontSize = 13,
            Margin = new Thickness(0, 7, 12, 7),
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetRow(key, _row);
        Grid.SetColumn(key, 0);

        var val = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(value) ? "—" : value,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)),
            FontSize = 13,
            Margin = new Thickness(0, 7, 0, 7),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetRow(val, _row);
        Grid.SetColumn(val, 1);

        InfoGrid.Children.Add(key);
        InfoGrid.Children.Add(val);
        _row++;
    }

    /// <summary>在资源管理器中打开并选中可执行文件。</summary>
    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_exePath) || !File.Exists(_exePath))
        {
            MessageBox.Show("可执行文件不存在,无法定位。", "Time Ledger",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // /select 让资源管理器打开父目录并高亮该文件。
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_exePath}\"")
        {
            UseShellExecute = true,
        });
    }

    private static string FormatDuration(long seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours} 小时 {ts.Minutes} 分"
            : $"{ts.Minutes} 分 {ts.Seconds} 秒";
    }

    private static string FormatTime(long unixSeconds)
    {
        if (unixSeconds <= 0) return "—";
        return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    }
}
