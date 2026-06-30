using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TimeLedger.App.ViewModels;

namespace TimeLedger.App;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => SetupWhitelistSorting(viewModel);
    }

    /// <summary>关注列表:默认按最近使用(LRU)降序,并启用实时排序,使每秒变化的数值即时重排。</summary>
    private void SetupWhitelistSorting(MainViewModel vm)
    {
        if (System.Windows.Data.CollectionViewSource.GetDefaultView(vm.WhitelistRows)
            is not System.ComponentModel.ICollectionViewLiveShaping shaping) return;

        shaping.LiveSortingProperties.Add(nameof(WhitelistRowVm.DisplayName));
        shaping.LiveSortingProperties.Add(nameof(WhitelistRowVm.ForegroundSeconds));
        shaping.LiveSortingProperties.Add(nameof(WhitelistRowVm.CumulativeSeconds));
        shaping.LiveSortingProperties.Add(nameof(WhitelistRowVm.LastUsedTs));
        shaping.IsLiveSorting = true;

        // 默认 LRU:最近使用排在最前(无显式箭头,表示"未点击排序"的默认态)。
        ApplyDefaultLruSort();
    }

    /// <summary>取消显式排序时的默认态:按最近使用降序,且不在任何列显示排序箭头。</summary>
    private void ApplyDefaultLruSort()
    {
        foreach (var col in WhitelistGrid.Columns)
            col.SortDirection = null;
        WhitelistGrid.Items.SortDescriptions.Clear();
        WhitelistGrid.Items.SortDescriptions.Add(
            new System.ComponentModel.SortDescription(
                nameof(WhitelistRowVm.LastUsedTs), System.ComponentModel.ListSortDirection.Descending));
    }

    /// <summary>
    /// 三态排序:点击表头按 升序 → 降序 → 取消 循环。
    /// 取消时回到默认的最近使用排序;切换列时清除其他列的排序箭头。
    /// </summary>
    private void WhitelistGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var column = e.Column;
        if (string.IsNullOrEmpty(column.SortMemberPath)) return;

        // 切换到新列时,清除其它列的箭头。
        foreach (var col in WhitelistGrid.Columns)
            if (col != column) col.SortDirection = null;

        System.ComponentModel.ListSortDirection? next = column.SortDirection switch
        {
            null => System.ComponentModel.ListSortDirection.Ascending,
            System.ComponentModel.ListSortDirection.Ascending => System.ComponentModel.ListSortDirection.Descending,
            _ => null, // 降序后再点 → 取消
        };

        if (next is System.ComponentModel.ListSortDirection dir)
        {
            column.SortDirection = dir;
            WhitelistGrid.Items.SortDescriptions.Clear();
            WhitelistGrid.Items.SortDescriptions.Add(
                new System.ComponentModel.SortDescription(column.SortMemberPath, dir));
        }
        else
        {
            // 取消:回到默认最近使用排序,清除箭头。
            ApplyDefaultLruSort();
        }
    }

    /// <summary>右键时选中所在行,使上下文菜单命令能拿到该行。</summary>
    private void DataGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        var dep = e.OriginalSource as DependencyObject;
        while (dep is not null and not DataGridRow)
            dep = VisualTreeHelper.GetParent(dep);
        if (dep is DataGridRow row)
            grid.SelectedItem = row.Item;
    }

    /// <summary>双击关注列表的某一行:用该应用记录的可执行路径启动程序。</summary>
    private void WhitelistGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid || DataContext is not MainViewModel vm) return;

        // 仅当双击落在数据行上时才触发(忽略表头/空白区域)。
        var dep = e.OriginalSource as DependencyObject;
        while (dep is not null and not DataGridRow)
            dep = VisualTreeHelper.GetParent(dep);
        if (dep is not DataGridRow row) return;

        // 正在内联重命名时不触发启动,避免在输入框中双击误启动。
        if (row.Item is WhitelistRowVm { IsEditing: true }) return;

        if (vm.LaunchExistingCommand.CanExecute(row.Item))
            vm.LaunchExistingCommand.Execute(row.Item);
    }

    /// <summary>重命名输入框:回车提交,Esc 取消。</summary>
    private void RenameBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox tb || DataContext is not MainViewModel vm) return;
        if (tb.Tag is not WhitelistRowVm row) return;

        if (e.Key == Key.Enter)
        {
            vm.CommitRename(row, tb.Text);
            e.Handled = true;
            Keyboard.ClearFocus();
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelRename(row);
            e.Handled = true;
            Keyboard.ClearFocus();
        }
    }

    /// <summary>失去焦点视为完成重命名。</summary>
    private void RenameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox tb && DataContext is MainViewModel vm && tb.Tag is WhitelistRowVm row)
            vm.CommitRename(row, tb.Text);
    }

    /// <summary>进入编辑态时自动聚焦并全选,便于直接改写。</summary>
    private void RenameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox tb || !tb.IsVisible) return;
        tb.Dispatcher.BeginInvoke(new Action(() =>
        {
            tb.Focus();
            tb.SelectAll();
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>时间轴轨道宽度探针:* 列拉伸后量到真实宽度,写回 VM 驱动段落/网格按比例定位。</summary>
    private void TrackWidthProbe_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm && e.NewSize.Width > 0)
            vm.TimelineWidth = e.NewSize.Width;
    }
}