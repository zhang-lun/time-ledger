using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TimeLedger.App;

/// <summary>「合并到…」目标选择对话框:列出可作为合并目标的应用,选中并确认后返回目标 AppId。</summary>
public partial class MergePickerWindow : Window
{
    /// <summary>列表项:目标应用的 id / 显示名 / 图标。</summary>
    public sealed record TargetItem(long AppId, string DisplayName, ImageSource? Icon);

    private readonly List<TargetItem> _all;

    /// <summary>用户确认后选中的目标应用 id;取消则为 null。</summary>
    public long? SelectedAppId { get; private set; }

    public MergePickerWindow(string sourceName, IReadOnlyList<TargetItem> targets)
    {
        InitializeComponent();
        TitleText.Text = $"把「{sourceName}」合并到:";
        _all = targets.ToList();
        TargetList.ItemsSource = _all;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SearchBox.Text?.Trim();
        TargetList.ItemsSource = string.IsNullOrEmpty(q)
            ? _all
            : _all.Where(t => t.DisplayName.Contains(q, System.StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void TargetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => OkButton.IsEnabled = TargetList.SelectedItem is TargetItem;

    private void TargetList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (TargetList.SelectedItem is TargetItem) Confirm();
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => Confirm();

    private void Confirm()
    {
        if (TargetList.SelectedItem is not TargetItem item) return;
        SelectedAppId = item.AppId;
        DialogResult = true;
    }
}
