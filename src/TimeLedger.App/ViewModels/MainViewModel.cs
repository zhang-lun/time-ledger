using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TimeLedger.Core;
using TimeLedger.Core.Data;
using TimeLedger.Core.Models;
using TimeLedger.Tracker;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace TimeLedger.App.ViewModels;

public interface IAppRow
{
    long AppId { get; }
}

public sealed partial class LiveRowVm : ObservableObject, IAppRow
{
    public long AppId { get; }
    public LiveRowVm(long appId) => AppId = appId;

    [ObservableProperty] private ImageSource? _icon;
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private bool _isTracked;
    [ObservableProperty] private string _thisRun = "";
    [ObservableProperty] private string _cumulative = "";
}

public sealed partial class WhitelistRowVm : ObservableObject, IAppRow
{
    public long AppId { get; }
    public WhitelistRowVm(long appId) => AppId = appId;

    [ObservableProperty] private ImageSource? _icon;
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private string _foreground = "";
    [ObservableProperty] private long _foregroundSeconds;
    [ObservableProperty] private string _cumulative = "";
    [ObservableProperty] private long _cumulativeSeconds;
    [ObservableProperty] private string _lastUsed = "";
    [ObservableProperty] private long _lastUsedTs;
    [ObservableProperty] private string? _exePath;
    [ObservableProperty] private bool _isEditing;
}

public sealed record BlacklistRowVm(long AppId, ImageSource? Icon, string DisplayName) : IAppRow;

/// <summary>时间轴上一段使用的可视化片段。Fraction 为占全天(0..1)的比例;LeftPx/WidthPx 由 VM 按轨道宽算好。</summary>
public sealed partial class TimelineSegmentVm : ObservableObject
{
    public double StartFraction { get; init; }
    public double WidthFraction { get; init; }
    public Brush Fill { get; init; } = Brushes.Transparent;
    public string Tooltip { get; init; } = "";

    [ObservableProperty] private double _leftPx;
    [ObservableProperty] private double _widthPx;
}

/// <summary>时间轴一行(一个应用一条泳道)。</summary>
public sealed partial class TimelineLaneVm : ObservableObject
{
    public long AppId { get; init; }
    public ImageSource? Icon { get; init; }
    public string DisplayName { get; init; } = "";
    public string TotalText { get; init; } = "";
    public System.Collections.ObjectModel.ObservableCollection<TimelineSegmentVm> Segments { get; } = new();
}

/// <summary>小时刻度。Fraction 为整点占全天(0..1)的比例;LeftPx/LabelLeftPx 由 VM 按轨道宽算好。</summary>
public sealed partial class HourMarkVm : ObservableObject
{
    public double Fraction { get; init; }
    public string Label { get; init; } = "";

    [ObservableProperty] private double _leftPx;
    [ObservableProperty] private double _labelLeftPx;
}
/// <summary>单应用按天的一根柱(相对最大值缩放)。</summary>
public sealed record DailyBarVm(string DateText, string TotalText, double BarWidthPx);

/// <summary>选定日期内某应用的一个使用时段(右侧明细列表用)。</summary>
public sealed record SegmentDetailVm(string TimeRange, string DurationText, string FgBgText, Brush Dot);

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ILiveUsageProvider _live;
    private readonly TrackingRepository _repo;
    private readonly AppLauncher _launcher;
    private readonly RunContext _runContext;
    private readonly System.Windows.Threading.DispatcherTimer _timer;

    // 时间轴轨道当前像素宽(由视图在尺寸变化时写入),段落/刻度按 比例×此宽 定位。
    [ObservableProperty]
    private double _timelineWidth = 900;

    [ObservableProperty]
    private int _selectedTab;

    public MainViewModel(ILiveUsageProvider live, TrackingRepository repo, AppLauncher launcher, RunContext runContext, Database db)
    {
        _live = live;
        _repo = repo;
        _launcher = launcher;
        _runContext = runContext;
        DbPath = db.DbPath;

        // 配置项:开机自启(读注册表)、关闭按钮行为(读设置,默认最小化到托盘)。
        _autoStart = AutoStartManager.IsEnabled();
        _closeToTray = (_repo.GetSetting("close_to_tray") ?? "1") != "0";

        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();

        BuildHourMarks();
        RebuildLive();
        RefreshWhitelist();
        RefreshBlacklist();
    }

    public ObservableCollection<LiveRowVm> LiveRows { get; } = new();
    public ObservableCollection<WhitelistRowVm> WhitelistRows { get; } = new();
    public ObservableCollection<BlacklistRowVm> BlacklistRows { get; } = new();

    // 详情/时间轴页
    public ObservableCollection<TimelineLaneVm> TimelineLanes { get; } = new();
    public ObservableCollection<HourMarkVm> HourMarks { get; } = new();
    public ObservableCollection<DailyBarVm> DailyBars { get; } = new();

    // 选中应用后,该应用在当前选定日期的各个使用时段。
    public ObservableCollection<SegmentDetailVm> DaySegments { get; } = new();

    [ObservableProperty] private DateTime _selectedDate = DateTime.Today;
    [ObservableProperty] private string _dayTotalText = "";
    [ObservableProperty] private string _selectedLaneName = "";
    [ObservableProperty] private bool _hasDailyBreakdown;

    private long _selectedLaneAppId;

    public string DbPath { get; }
    public string SamplingInfo => "采样 1 秒 / 落库 3 秒 / 刷新 1 秒";
    public string RuleInfo => "默认不落盘;仅「关注」落盘累计,「忽略」不显示,其余仅本次内存。";

    // 配置:开机自启;关闭主窗口时最小化到托盘(否则直接退出)。
    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private bool _closeToTray;

    partial void OnAutoStartChanged(bool value)
    {
        try { AutoStartManager.SetEnabled(value); }
        catch { /* 注册表写入失败不应崩溃 */ }
    }

    partial void OnCloseToTrayChanged(bool value)
        => _repo.SetSetting("close_to_tray", value ? "1" : "0");

    private int _tick;

    // 累计时间的单调下限:appId -> 已显示过的最大累计秒数。保证累计只增不减(进程退出/重开也不回退)。
    private readonly Dictionary<long, long> _cumulativeFloor = new();

    // 取应用累计的展示值:max(数据库全部落库总量, 历史排除本次 + 内存本次, 历史下限),并更新下限。
    private long ResolveCumulative(long appId, long dbTotalAll, long histExclRun, long memThisRun)
    {
        var computed = Math.Max(dbTotalAll, histExclRun + memThisRun);
        var floor = _cumulativeFloor.TryGetValue(appId, out var f) ? f : 0;
        var value = Math.Max(computed, floor);
        _cumulativeFloor[appId] = value;
        return value;
    }

    private void OnTick()
    {
        RefreshLive();
        RefreshWhitelist();
        if (++_tick % 5 == 0)
        {
            RefreshBlacklist();
        }
    }

    // 原地增量更新:不清空集合,保留对象身份与选中项,避免右键菜单/选中丢失。
    private void RefreshLive()
    {
        var historical = _repo.GetHistoricalTotalsExcludingRun(_runContext.RunStartTs);
        var dbTotals = _repo.GetTotalsByApp();
        var byId = new Dictionary<long, LiveRowVm>();
        foreach (var r in LiveRows) byId[r.AppId] = r;
        var seen = new HashSet<long>();

        foreach (var u in _live.GetSnapshot())
        {
            seen.Add(u.AppId);
            var thisRun = u.ForegroundSeconds + u.BackgroundSeconds;
            var histExcl = historical.TryGetValue(u.AppId, out var h) ? h : 0;
            var dbTotal = dbTotals.TryGetValue(u.AppId, out var dt) ? dt : 0;
            var cumulative = ResolveCumulative(u.AppId, dbTotal, histExcl, thisRun);
            if (byId.TryGetValue(u.AppId, out var item))
            {
                item.Icon = IconLoader.Load(u.ExePath);
                item.DisplayName = u.DisplayName;
                item.IsTracked = u.Mode == TrackMode.Always;
                item.ThisRun = Format(thisRun);
                item.Cumulative = Format(cumulative);
            }
            else
            {
                LiveRows.Add(new LiveRowVm(u.AppId)
                {
                    Icon = IconLoader.Load(u.ExePath),
                    DisplayName = u.DisplayName,
                    IsTracked = u.Mode == TrackMode.Always,
                    ThisRun = Format(thisRun),
                    Cumulative = Format(cumulative),
                });
            }
        }

        for (int i = LiveRows.Count - 1; i >= 0; i--)
            if (!seen.Contains(LiveRows[i].AppId)) LiveRows.RemoveAt(i);
    }

    // 强制刷新:清空并按「关注优先 + 用量降序」重排。
    private void RebuildLive()
    {
        var historical = _repo.GetHistoricalTotalsExcludingRun(_runContext.RunStartTs);
        var dbTotals = _repo.GetTotalsByApp();
        LiveRows.Clear();
        foreach (var u in _live.GetSnapshot()
                     .OrderByDescending(x => x.Mode == TrackMode.Always)
                     .ThenByDescending(x => x.ForegroundSeconds + x.BackgroundSeconds))
        {
            var thisRun = u.ForegroundSeconds + u.BackgroundSeconds;
            var histExcl = historical.TryGetValue(u.AppId, out var h) ? h : 0;
            var dbTotal = dbTotals.TryGetValue(u.AppId, out var dt) ? dt : 0;
            var cumulative = ResolveCumulative(u.AppId, dbTotal, histExcl, thisRun);
            LiveRows.Add(new LiveRowVm(u.AppId)
            {
                Icon = IconLoader.Load(u.ExePath),
                DisplayName = u.DisplayName,
                IsTracked = u.Mode == TrackMode.Always,
                ThisRun = Format(thisRun),
                Cumulative = Format(cumulative),
            });
        }
    }

    // 增量刷新(每秒):叠加内存实时用量使数值逐秒增长;保留行身份与编辑状态。
    private void RefreshWhitelist()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var live = _live.GetSnapshot().ToDictionary(x => x.AppId);
        var byId = new Dictionary<long, WhitelistRowVm>();
        foreach (var r in WhitelistRows) byId[r.AppId] = r;
        var seen = new HashSet<long>();

        foreach (var a in _repo.GetWhitelistRows(_runContext.RunStartTs))
        {
            seen.Add(a.AppId);
            long liveFg = 0, liveTotal = 0;
            if (live.TryGetValue(a.AppId, out var lu))
            {
                liveFg = lu.ForegroundSeconds;
                liveTotal = lu.ForegroundSeconds + lu.BackgroundSeconds;
            }
            // 本次运行量取"内存实时"与"已落库本次"的较大者:运行中内存领先(平滑跳秒),
            // 程序退出内存清零后由已落库值兜底,避免总量回退。
            var curFg = Math.Max(liveFg, a.ForegroundCurRun);
            var fg = a.ForegroundExclRun + curFg;
            // 累计走统一口径:max(数据库总量, 历史排除本次 + 内存本次, 历史下限),保证只增不减且与实时页一致。
            var dbTotalAll = a.TotalExclRun + a.TotalCurRun;
            var total = ResolveCumulative(a.AppId, dbTotalAll, a.TotalExclRun, liveTotal);
            var lastUsedTs = liveTotal > 0 ? now : a.LastUsed;

            if (byId.TryGetValue(a.AppId, out var item))
            {
                item.Icon = IconLoader.Load(a.ExePath);
                if (!item.IsEditing) item.DisplayName = a.DisplayName;
                item.ForegroundSeconds = fg;
                item.Foreground = Format(fg);
                item.CumulativeSeconds = total;
                item.Cumulative = Format(total);
                item.LastUsedTs = lastUsedTs;
                item.LastUsed = FormatRelative(lastUsedTs, now);
                item.ExePath = a.ExePath;
            }
            else
            {
                WhitelistRows.Add(new WhitelistRowVm(a.AppId)
                {
                    Icon = IconLoader.Load(a.ExePath),
                    DisplayName = a.DisplayName,
                    ForegroundSeconds = fg,
                    Foreground = Format(fg),
                    CumulativeSeconds = total,
                    Cumulative = Format(total),
                    LastUsedTs = lastUsedTs,
                    LastUsed = FormatRelative(lastUsedTs, now),
                    ExePath = a.ExePath,
                });
            }
        }

        for (int i = WhitelistRows.Count - 1; i >= 0; i--)
            if (!seen.Contains(WhitelistRows[i].AppId) && !WhitelistRows[i].IsEditing)
                WhitelistRows.RemoveAt(i);
    }

    private void RefreshBlacklist()
    {
        BlacklistRows.Clear();
        foreach (var a in _repo.GetAppsWithCumulative(TrackMode.Never))
            BlacklistRows.Add(new BlacklistRowVm(a.AppId, IconLoader.Load(a.ExePath), a.DisplayName));
    }

    [RelayCommand]
    private void AddWhitelist(object? row)
    {
        if (row is IAppRow a) SetMode(a.AppId, TrackMode.Always);
    }

    [RelayCommand]
    private void AddBlacklist(object? row)
    {
        if (row is IAppRow a) SetMode(a.AppId, TrackMode.Never);
    }

    [RelayCommand]
    private void ResetToDefault(object? row)
    {
        if (row is IAppRow a) SetMode(a.AppId, TrackMode.Default);
    }

    // 仅切换跟踪策略,不清除已累计数据。
    private void SetMode(long appId, TrackMode mode)
    {
        _repo.SetTrackMode(appId, mode);
        _live.ApplyTrackMode(appId, mode);
        RefreshLive();
        RefreshWhitelist();
        RefreshBlacklist();
    }

    [RelayCommand]
    private void Refresh()
    {
        RebuildLive();
        RefreshWhitelist();
        RefreshBlacklist();
    }

    // 进入内联编辑状态(由视图提供 TextBox 并在回车/失焦时提交)。
    [RelayCommand]
    private void RenameApp(object? row)
    {
        if (row is WhitelistRowVm w) w.IsEditing = true;
    }

    // 提交重命名:写入 app.display_name,不动指纹与统计。下次启动/展示均用新名。
    public void CommitRename(WhitelistRowVm row, string? newName)
    {
        if (!row.IsEditing) return;
        row.IsEditing = false;

        var name = newName?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            RefreshWhitelist(); // 空名无效,恢复原显示
            return;
        }

        row.DisplayName = name;
        _repo.RenameApp(row.AppId, name);
        RefreshLive(); // 同步实时页的显示名
    }

    // 取消编辑:丢弃未保存的输入,恢复为库中名称。
    public void CancelRename(WhitelistRowVm row)
    {
        if (!row.IsEditing) return;
        row.IsEditing = false;
        RefreshWhitelist();
    }

    // 双击关注列表:用该应用记录的可执行路径启动程序。
    [RelayCommand]
    private void LaunchExisting(object? row)
    {
        if (row is not WhitelistRowVm w) return;

        // 源程序不存在(如 MOD 换了目录):先提示,再让用户选新路径,改绑后启动。
        if (string.IsNullOrWhiteSpace(w.ExePath) || !System.IO.File.Exists(w.ExePath))
        {
            var choice = System.Windows.MessageBox.Show(
                $"应用程序不存在,请选择新的可执行文件。\n\n「{w.DisplayName}」",
                "Time Ledger", System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning);
            if (choice != System.Windows.MessageBoxResult.OK) return;

            var pick = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"为「{w.DisplayName}」选择新的可执行文件",
                Filter = "可执行文件 (*.exe)|*.exe",
            };
            if (pick.ShowDialog() != true) return;
            if (!Retarget(w, pick.FileName)) return;
        }

        _launcher.LaunchAndTrack(w.ExePath!);
        _live.InvalidateTrackModeCache();
    }

    // 详情:打开详情面板,展示该应用的基础信息。
    [RelayCommand]
    private void ShowDetails(object? row)
    {
        if (row is not WhitelistRowVm w) return;
        var details = _repo.GetAppDetails(w.AppId);
        if (details is null) return;
        new AppDetailsWindow(details)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        }.ShowDialog();
    }

    // 打开文件位置:在资源管理器中定位该应用的可执行文件。
    [RelayCommand]
    private void OpenFolder(object? row)
    {
        if (row is not WhitelistRowVm w) return;
        if (string.IsNullOrWhiteSpace(w.ExePath) || !System.IO.File.Exists(w.ExePath))
        {
            System.Windows.MessageBox.Show(
                "可执行文件不存在,无法定位。", "Time Ledger",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "explorer.exe", $"/select,\"{w.ExePath}\"") { UseShellExecute = true });
    }

    // 修改路径:手动改绑该应用统计的 exe 路径(MOD 换目录后修正)。
    [RelayCommand]
    private void RetargetPath(object? row)
    {
        if (row is not WhitelistRowVm w) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"为「{w.DisplayName}」选择新的可执行文件",
            Filter = "可执行文件 (*.exe)|*.exe",
        };
        if (string.IsNullOrWhiteSpace(w.ExePath) || !System.IO.File.Exists(w.ExePath))
        {
            // 旧路径已失效则不预设初始目录。
        }
        else
        {
            dialog.InitialDirectory = System.IO.Path.GetDirectoryName(w.ExePath);
        }
        if (dialog.ShowDialog() != true) return;
        Retarget(w, dialog.FileName);
    }

    // 执行改绑并反馈结果;成功返回 true 并刷新列表。
    private bool Retarget(WhitelistRowVm row, string newPath)
    {
        var result = _launcher.RetargetApp(row.AppId, newPath);
        switch (result)
        {
            case RetargetResult.Success:
                _live.InvalidateTrackModeCache();
                RebuildLive();
                RefreshWhitelist();
                return true;
            case RetargetResult.FingerprintConflict:
                System.Windows.MessageBox.Show(
                    "该程序已被另一个应用统计,无法改绑到此路径。",
                    "Time Ledger", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return false;
            default:
                System.Windows.MessageBox.Show(
                    "改绑失败:未找到该应用的可执行文件记录。",
                    "Time Ledger", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return false;
        }
    }

    [RelayCommand]
    private void LaunchAndTrack()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "可执行文件 (*.exe)|*.exe" };
        if (dialog.ShowDialog() == true)
        {
            _launcher.LaunchAndTrack(dialog.FileName);
            _live.InvalidateTrackModeCache();
            RebuildLive();
            RefreshWhitelist();
            RefreshBlacklist();
        }
    }

    // ===== 详情 / 时间轴页 =====

    private static readonly Brush FgBrush = MakeBrush(0x25, 0x63, 0xEB);   // 前台为主:蓝
    private static readonly Brush BgBrush = MakeBrush(0x94, 0xA3, 0xB8);   // 后台为主:灰
    private static readonly Brush BarBrush = MakeBrush(0x60, 0xA5, 0xFA);  // 按天柱

    private static Brush MakeBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private void BuildHourMarks()
    {
        HourMarks.Clear();
        for (int h = 0; h <= 24; h++)
            HourMarks.Add(new HourMarkVm { Fraction = h / 24.0, Label = h.ToString() });
        RepositionTimeline();
    }

    // 轨道宽变化时重算所有像素位置(段/刻度),避免依赖深层 XAML 绑定不稳定。
    partial void OnTimelineWidthChanged(double value) => RepositionTimeline();

    private void RepositionTimeline()
    {
        var w = TimelineWidth;
        if (w <= 0) return;
        foreach (var m in HourMarks)
        {
            m.LeftPx = m.Fraction * w;
            m.LabelLeftPx = m.LeftPx - 10;
        }
        foreach (var lane in TimelineLanes)
            foreach (var seg in lane.Segments)
            {
                seg.LeftPx = seg.StartFraction * w;
                seg.WidthPx = Math.Max(seg.WidthFraction * w, 2);
            }
    }

    // 切到详情页(索引 3)时刷新一次。
    partial void OnSelectedTabChanged(int value)
    {
        if (value == 3) RefreshDetail();
    }

    partial void OnSelectedDateChanged(DateTime value) => RefreshDetail();

    [RelayCommand]
    private void PrevDay() => SelectedDate = SelectedDate.AddDays(-1);

    [RelayCommand]
    private void NextDay() => SelectedDate = SelectedDate.AddDays(1);

    [RelayCommand]
    private void RefreshDetail()
    {
        // 合并因采集进程重启而跨 run 产生的重叠/相邻段,保证详情/时间轴展示干净。
        try { _repo.MergeOverlappingSegments(); } catch { /* 合并失败不影响展示 */ }

        // 选定本地日期的 [0:00, 次日0:00) 窗口 → UTC 秒。
        var dayStartLocal = DateTime.SpecifyKind(SelectedDate.Date, DateTimeKind.Local);
        var fromTs = new DateTimeOffset(dayStartLocal).ToUnixTimeSeconds();
        var toTs = fromTs + 86400;

        var segments = _repo.GetSegmentsInRange(fromTs, toTs);

        // 按应用分组成泳道。
        var lanes = new Dictionary<long, (string Name, string? Path, long Total, List<TimelineSegmentVm> Segs)>();
        foreach (var s in segments)
        {
            var clampStart = Math.Max(s.StartTs, fromTs);
            var clampEnd = Math.Min(s.EndTs, toTs);
            if (clampEnd <= clampStart) continue;

            var startFraction = (clampStart - fromTs) / 86400.0;
            var widthFraction = (clampEnd - clampStart) / 86400.0;
            var fill = s.FgSeconds >= s.BgSeconds ? FgBrush : BgBrush;
            var tip = $"{ToLocalHm(s.StartTs)}–{ToLocalHm(s.EndTs)}  前台 {Format(s.FgSeconds)} / 后台 {Format(s.BgSeconds)}";

            if (!lanes.TryGetValue(s.AppId, out var lane))
                lane = (s.DisplayName, s.ExePath, 0, new List<TimelineSegmentVm>());
            lane.Total += s.FgSeconds + s.BgSeconds;
            if (lane.Path is null && s.ExePath is not null) lane = lane with { Path = s.ExePath };
            lane.Segs.Add(new TimelineSegmentVm { StartFraction = startFraction, WidthFraction = widthFraction, Fill = fill, Tooltip = tip });
            lanes[s.AppId] = lane;
        }

        TimelineLanes.Clear();
        long dayTotal = 0;
        foreach (var kv in lanes.OrderByDescending(x => x.Value.Total))
        {
            dayTotal += kv.Value.Total;
            var laneVm = new TimelineLaneVm
            {
                AppId = kv.Key,
                Icon = IconLoader.Load(kv.Value.Path),
                DisplayName = kv.Value.Name,
                TotalText = Format(kv.Value.Total),
            };
            foreach (var seg in kv.Value.Segs) laneVm.Segments.Add(seg);
            TimelineLanes.Add(laneVm);
        }

        RepositionTimeline();

        DayTotalText = TimelineLanes.Count == 0 ? "这一天没有使用记录" : $"共 {Format(dayTotal)},{TimelineLanes.Count} 个应用";

        // 若已选中某应用,刷新其按天明细。
        if (_selectedLaneAppId != 0 && lanes.ContainsKey(_selectedLaneAppId))
            LoadDailyBreakdown(_selectedLaneAppId, SelectedLaneName);
        else
            ClearDailyBreakdown();
    }

    // 选中泳道 → 展示该应用最近 30 天按天使用。
    [RelayCommand]
    private void SelectLane(object? lane)
    {
        if (lane is not TimelineLaneVm l) return;
        LoadDailyBreakdown(l.AppId, l.DisplayName);
    }

    private void LoadDailyBreakdown(long appId, string name)
    {
        _selectedLaneAppId = appId;
        SelectedLaneName = name;

        // 该应用在当前选定日期的各个使用时段(按起始时间排序)。
        DaySegments.Clear();
        var dayStartLocal = DateTime.SpecifyKind(SelectedDate.Date, DateTimeKind.Local);
        var fromTs = new DateTimeOffset(dayStartLocal).ToUnixTimeSeconds();
        var toTs = fromTs + 86400;
        foreach (var s in _repo.GetSegmentsInRange(fromTs, toTs))
        {
            if (s.AppId != appId) continue;
            var dur = s.FgSeconds + s.BgSeconds;
            var dot = s.FgSeconds >= s.BgSeconds ? FgBrush : BgBrush;
            DaySegments.Add(new SegmentDetailVm(
                $"{ToLocalHm(s.StartTs)} – {ToLocalHm(s.EndTs)}",
                Format(dur),
                $"前台 {Format(s.FgSeconds)} · 后台 {Format(s.BgSeconds)}",
                dot));
        }

        HasDailyBreakdown = true;
    }

    private void ClearDailyBreakdown()
    {
        _selectedLaneAppId = 0;
        SelectedLaneName = "";
        DailyBars.Clear();
        DaySegments.Clear();
        HasDailyBreakdown = false;
    }

    public Brush DailyBarBrush => BarBrush;

    private static string ToLocalHm(long unixSec) =>
        DateTimeOffset.FromUnixTimeSeconds(unixSec).ToLocalTime().ToString("HH:mm");

    private static string Format(long seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}h {ts.Minutes}m"
            : $"{ts.Minutes}m {ts.Seconds}s";
    }

    // 最近使用时间的友好相对显示。
    private static string FormatRelative(long ts, long now)
    {
        if (ts <= 0) return "—";
        var diff = now - ts;
        if (diff < 0) diff = 0;
        if (diff < 60) return "刚刚";
        if (diff < 3600) return $"{diff / 60} 分钟前";
        if (diff < 86400) return $"{diff / 3600} 小时前";
        return $"{diff / 86400} 天前";
    }
}
