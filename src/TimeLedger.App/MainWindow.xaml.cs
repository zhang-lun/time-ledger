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

    private System.DateTime _versionPopupClosedAt;

    /// <summary>点击左上角「?」:切换灰色浮窗显示编译版本(YYYYMMDD.HHmm);再次点击或点其它处消失。</summary>
    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        // StaysOpen=False:浮窗打开时点「?」会先因点击外部而关闭(触发 Closed)。
        // 若刚刚关闭(极短时间内),本次点击视为「收起」,不再重新打开。
        if ((System.DateTime.UtcNow - _versionPopupClosedAt).TotalMilliseconds < 250) return;
        VersionText.Text = GetBuildVersion();
        VersionPopup.IsOpen = true;
    }

    private void VersionPopup_Closed(object sender, System.EventArgs e)
        => _versionPopupClosedAt = System.DateTime.UtcNow;

    /// <summary>编译时间戳:优先读程序集元数据 BuildTime,兜底用可执行文件写入时间。</summary>
    private static string GetBuildVersion()
    {
        var meta = System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "BuildTime");
        if (!string.IsNullOrEmpty(meta?.Value)) return meta!.Value!;

        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path))
                return System.IO.File.GetLastWriteTime(path).ToString("yyyyMMdd.HHmm");
        }
        catch { /* 忽略 */ }
        return "未知";
    }

    /// <summary>前台时按 Esc 隐藏窗口到托盘(不留任务栏,与 Win+~ 一致);重命名输入框已自行处理 Esc。</summary>
    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    /// <summary>关注列表:默认按最近使用(LRU)降序,并启用实时排序,使每秒变化的数值即时重排。</summary>
    private void SetupWhitelistSorting(MainViewModel vm)
    {
        if (System.Windows.Data.CollectionViewSource.GetDefaultView(vm.WhitelistRows)
            is not System.ComponentModel.ICollectionViewLiveShaping shaping) return;

        shaping.LiveSortingProperties.Add(nameof(WhitelistRowVm.DisplayName));
        shaping.LiveSortingProperties.Add(nameof(WhitelistRowVm.TodayForegroundSeconds));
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
        if (tb.Tag is not ViewModels.IEditableRow row) return;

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
        if (sender is System.Windows.Controls.TextBox tb && DataContext is MainViewModel vm && tb.Tag is ViewModels.IEditableRow row)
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

    /// <summary>点击/右键时间轴空白处(非泳道)取消选中,隐藏当天使用时段面板。
    /// 用 Preview(隧道)以便先于 ScrollViewer 抢焦点前拿到事件。</summary>
    private void TimelineBody_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        // 若点击落在某个泳道上,交给泳道自身的选中命令,不清除。
        for (var src = e.OriginalSource as DependencyObject; src != null;
             src = System.Windows.Media.VisualTreeHelper.GetParent(src))
        {
            if (src is FrameworkElement { DataContext: ViewModels.TimelineLaneVm }) return;
        }
        vm.ClearLaneSelection();
    }

    /// <summary>
    /// 悬停「附件」时动态构建子菜单:空则只有「添加文件…」;有则每个附件单击直接打开,
    /// 右键弹出「打开/重命名/删除/上移/下移」。轻量,不再开独立窗口。
    /// </summary>
    private void AttachmentsMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem menu || DataContext is not MainViewModel vm) return;
        if (WhitelistGrid.SelectedItem is not WhitelistRowVm row) { menu.Items.Clear(); return; }
        BuildAttachmentsSubmenu(menu, row, vm);
    }

    /// <summary>悬停「所属分组」时构建勾选子菜单:列出全部分组(含子分组,缩进显示),勾选态=该应用是否在该组;末尾「新建分组并加入…」。</summary>
    private void GroupsMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem menu || DataContext is not MainViewModel vm) return;
        // 从子菜单向上找到所属 ContextMenu,取其 PlacementTarget 的选中行,兼容关注页(DataGrid)与分组树(Border)。
        var cm = ItemsControl.ItemsControlFromItemContainer(menu) as ContextMenu
                 ?? FindParentContextMenu(menu);
        var row = (cm?.PlacementTarget as DataGrid)?.SelectedItem as WhitelistRowVm
                  ?? (cm?.PlacementTarget as FrameworkElement)?.DataContext as WhitelistRowVm;
        if (row is null) { menu.Items.Clear(); return; }

        menu.Items.Clear();
        var memberOf = new HashSet<long>(vm.GetGroupIdsForApp(row.AppId));
        var groups = vm.GetAllGroups();
        var tops = groups.Where(g => g.ParentId is null).ToList();
        var subsByParent = groups.Where(g => g.ParentId is not null)
                                 .GroupBy(g => g.ParentId!.Value)
                                 .ToDictionary(x => x.Key, x => x.ToList());

        void AddGroupItem(Core.Models.AppGroup g, bool isSub)
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = (isSub ? "    └ " : "") + g.Name,
                IsCheckable = true,
                IsChecked = memberOf.Contains(g.Id),
                StaysOpenOnClick = true,
            };
            var groupId = g.Id;
            item.Click += (s, _) =>
            {
                var mi = (System.Windows.Controls.MenuItem)s;
                vm.ToggleAppGroup(row.AppId, groupId, mi.IsChecked);
            };
            menu.Items.Add(item);
        }

        foreach (var top in tops)
        {
            AddGroupItem(top, isSub: false);
            if (subsByParent.TryGetValue(top.Id, out var subs))
                foreach (var sg in subs) AddGroupItem(sg, isSub: true);
        }

        if (groups.Count > 0)
            menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem("新建分组并加入…", () => vm.CreateGroupWithApp(row.AppId)));
    }

    private static ContextMenu? FindParentContextMenu(DependencyObject item)
    {
        for (var d = item; d is not null; d = LogicalTreeHelper.GetParent(d) ?? VisualTreeHelper.GetParent(d))
            if (d is ContextMenu cm) return cm;
        return null;
    }

    private void BuildAttachmentsSubmenu(System.Windows.Controls.MenuItem menu, WhitelistRowVm row, MainViewModel vm)
    {
        menu.Items.Clear();

        foreach (var att in row.Attachments)
        {
            var item = new System.Windows.Controls.MenuItem { Header = att.Name };
            item.Click += (_, _) => att.OpenCommand.Execute(null);

            var cm = new ContextMenu();
            cm.Items.Add(MakeMenuItem("打开", () => att.OpenCommand.Execute(null)));
            cm.Items.Add(new Separator());
            cm.Items.Add(MakeMenuItem("重命名", () => vm.RenameAttachmentFor(row, att)));
            cm.Items.Add(MakeMenuItem("删除", () => vm.DeleteAttachmentFor(row, att)));
            cm.Items.Add(new Separator());
            // 上移/下移后就地重建子菜单,使已展开的菜单立即反映新顺序。
            cm.Items.Add(MakeMenuItem("上移", () => { vm.MoveAttachment(row, att, -1); BuildAttachmentsSubmenu(menu, row, vm); }));
            cm.Items.Add(MakeMenuItem("下移", () => { vm.MoveAttachment(row, att, +1); BuildAttachmentsSubmenu(menu, row, vm); }));
            item.ContextMenu = cm;
            item.PreviewMouseRightButtonUp += (s2, e2) =>
            {
                cm.PlacementTarget = s2 as UIElement;
                cm.IsOpen = true;
                e2.Handled = true;
            };

            menu.Items.Add(item);
        }

        if (row.Attachments.Count > 0)
            menu.Items.Add(new Separator());
        menu.Items.Add(MakeMenuItem("添加文件…", () => vm.AddAttachmentFor(row)));
    }

    private static System.Windows.Controls.MenuItem MakeMenuItem(string header, Action action)
    {
        var mi = new System.Windows.Controls.MenuItem { Header = header };
        mi.Click += (_, _) => action();
        return mi;
    }

    /// <summary>双击分组树里的应用行:启动该程序;双击分组节点交给 TreeView 默认展开/收起。</summary>
    private void GroupTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        for (var d = e.OriginalSource as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement { DataContext: WhitelistRowVm row })
            {
                if (vm.LaunchExistingCommand.CanExecute(row))
                    vm.LaunchExistingCommand.Execute(row);
                e.Handled = true;
                return;
            }
        }
    }

    /// <summary>悬停分组「颜色」子菜单时构建色板:每个颜色一个带圆点的项,点击即改该分组的图标配色。</summary>
    private void GroupColorMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem menu || DataContext is not MainViewModel vm) return;
        if (menu.Tag is not ViewModels.GroupTreeNodeVm { IsRealGroup: true } node) { menu.Items.Clear(); return; }

        menu.Items.Clear();
        foreach (var (name, hex) in vm.GroupColorChoices)
        {
            var brush = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(hex)!;
            var item = new System.Windows.Controls.MenuItem
            {
                Header = name,
                Icon = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Fill = brush },
            };
            var groupId = node.Id;
            var colorHex = hex;
            item.Click += (_, _) => vm.SetGroupColorFor(groupId, colorHex);
            menu.Items.Add(item);
        }
    }

    /// <summary>悬停分组「设置图标」子菜单:用组内应用图标 / 选择图标文件 / 恢复默认。</summary>
    private void GroupIconMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem menu || DataContext is not MainViewModel vm) return;
        if (menu.Tag is not ViewModels.GroupTreeNodeVm { IsRealGroup: true } node) { menu.Items.Clear(); return; }
        var groupId = node.Id;

        menu.Items.Clear();

        // 用组内应用图标(直接成员)。
        var members = vm.GetGroupMemberApps(groupId);
        if (members.Count > 0)
        {
            var useApp = new System.Windows.Controls.MenuItem { Header = "用应用图标" };
            foreach (var (appId, displayName) in members)
            {
                var mi = new System.Windows.Controls.MenuItem { Header = displayName };
                var aId = appId;
                mi.Click += (_, _) => vm.SetGroupIconFromApp(groupId, aId);
                useApp.Items.Add(mi);
            }
            menu.Items.Add(useApp);
        }

        menu.Items.Add(MakeMenuItem("选择图标文件…", () => vm.SetGroupIconFromFile(groupId)));
        if (node.HasCustomIcon)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeMenuItem("恢复默认图标", () => vm.ClearGroupIcon(groupId)));
        }
    }

    // ===== 分组节点上下拖动排序 =====
    private System.Windows.Point _groupNodeDragStart;
    private ViewModels.GroupTreeNodeVm? _groupNodeDragItem;

    private void GroupNode_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _groupNodeDragStart = e.GetPosition(null);
        _groupNodeDragItem = (sender as FrameworkElement)?.DataContext as ViewModels.GroupTreeNodeVm;
    }

    private void GroupNode_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // 仅真实分组可拖动;未分组伪节点不参与。
        if (e.LeftButton != MouseButtonState.Pressed || _groupNodeDragItem is not { IsRealGroup: true }) return;
        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _groupNodeDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _groupNodeDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        if (sender is FrameworkElement fe)
            DragDrop.DoDragDrop(fe, _groupNodeDragItem, System.Windows.DragDropEffects.Move);
    }

    private void GroupNode_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (e.Data.GetData(typeof(ViewModels.GroupTreeNodeVm)) is not ViewModels.GroupTreeNodeVm { IsRealGroup: true } dragged) return;
        if ((sender as FrameworkElement)?.DataContext is not ViewModels.GroupTreeNodeVm { IsRealGroup: true } target) return;
        vm.ReorderGroup(dragged.Id, target.Id);
        e.Handled = true;
    }
}