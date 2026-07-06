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

/// <summary>可内联重命名的行(实时页与关注页共用同一套重命名逻辑)。</summary>
public interface IEditableRow : IAppRow
{
    string DisplayName { get; set; }
    bool IsEditing { get; set; }
}

public sealed partial class LiveRowVm : ObservableObject, IEditableRow
{
    public long AppId { get; }
    public LiveRowVm(long appId) => AppId = appId;

    [ObservableProperty] private ImageSource? _icon;
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private bool _isTracked;
    [ObservableProperty] private string _thisRun = "";
    [ObservableProperty] private string _cumulative = "";
    [ObservableProperty] private string? _exePath;
    [ObservableProperty] private bool _isEditing;
}

public sealed partial class WhitelistRowVm : ObservableObject, IEditableRow
{
    public long AppId { get; }
    public WhitelistRowVm(long appId) => AppId = appId;

    [ObservableProperty] private ImageSource? _icon;
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private string _todayForeground = "";
    [ObservableProperty] private long _todayForegroundSeconds;
    [ObservableProperty] private string _foreground = "";
    [ObservableProperty] private long _foregroundSeconds;
    [ObservableProperty] private string _cumulative = "";
    [ObservableProperty] private long _cumulativeSeconds;
    [ObservableProperty] private string _lastUsed = "";
    [ObservableProperty] private long _lastUsedTs;
    [ObservableProperty] private string? _exePath;
    [ObservableProperty] private bool _isEditing;

    /// <summary>该应用的附件(额外文件路径),用于右键子菜单快速打开。</summary>
    public ObservableCollection<AttachmentVm> Attachments { get; } = new();
}

/// <summary>一个附件项:显示名 + 文件路径,自带「打开」命令。</summary>
public sealed partial class AttachmentVm : ObservableObject
{
    public long Id { get; init; }

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _path = "";

    public CommunityToolkit.Mvvm.Input.IRelayCommand OpenCommand { get; }

    public AttachmentVm() => OpenCommand = new RelayCommand(Open);

    private void Open()
    {
        if (string.IsNullOrWhiteSpace(Path) || !System.IO.File.Exists(Path))
        {
            System.Windows.MessageBox.Show(
                $"文件不存在:\n{Path}", "Time Ledger",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(Path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"无法打开:{ex.Message}", "Time Ledger",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }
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

/// <summary>显示/隐藏热键的可选按键(标签 + 虚拟键码;Vk=0 表示禁用)。</summary>
public sealed record HotKeyKeyOption(string Label, uint Vk);

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ILiveUsageProvider _live;
    private readonly TrackingRepository _repo;
    private readonly AppLauncher _launcher;
    private readonly RunContext _runContext;
    private readonly TrackingOptions _options;
    private readonly HotKeyController _hotKeys;
    private readonly System.Windows.Threading.DispatcherTimer _timer;

    // 时间轴轨道当前像素宽(由视图在尺寸变化时写入),段落/刻度按 比例×此宽 定位。
    [ObservableProperty]
    private double _timelineWidth = 900;

    [ObservableProperty]
    private int _selectedTab;

    public MainViewModel(ILiveUsageProvider live, TrackingRepository repo, AppLauncher launcher, RunContext runContext, Database db, TrackingOptions options, HotKeyController hotKeys)
    {
        _live = live;
        _repo = repo;
        _launcher = launcher;
        _runContext = runContext;
        _options = options;
        _hotKeys = hotKeys;
        DbPath = db.DbPath;
        SelectedTab = 1;   // 默认打开「关注」页

        // 配置项:开机自启(读注册表)、关闭按钮行为(读设置,默认最小化到托盘)。
        _autoStart = AutoStartManager.IsEnabled();
        _closeToTray = (_repo.GetSetting("close_to_tray") ?? "1") != "0";
        // “离开”阈值(分钟):与采集服务共享同一 TrackingOptions,修改后即时生效。
        _awayThresholdMinutes = (int)Math.Round(_options.AwayThreshold.TotalMinutes);
        // 详情页「只显示前台」开关:记住上次选择。
        _foregroundOnly = (_repo.GetSetting("detail_foreground_only") ?? "0") == "1";
        // 关注页「只显示今日」开关:记住上次选择。
        _whitelistTodayOnly = (_repo.GetSetting("whitelist_today_only") ?? "0") == "1";
        // 显示/隐藏热键:从控制器当前值初始化 UI(直写 backing field,不触发保存)。
        _hkWin = (_hotKeys.Mods & HotKeyController.ModWin) != 0;
        _hkCtrl = (_hotKeys.Mods & HotKeyController.ModCtrl) != 0;
        _hkAlt = (_hotKeys.Mods & HotKeyController.ModAlt) != 0;
        _hkShift = (_hotKeys.Mods & HotKeyController.ModShift) != 0;
        _hkKey = HotKeyKeys.FirstOrDefault(k => k.Vk == _hotKeys.Vk) ?? HotKeyKeys[0];
        _hotKeyPreview = FormatHotKey(_hotKeys.Mods, _hotKeys.Vk);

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

    // 详情页开关:只显示前台时间(开启时时间轴/合计只算程序在前台的时长)。
    [ObservableProperty] private bool _foregroundOnly;

    // 关注页开关:只显示今天有前台使用的应用。
    [ObservableProperty] private bool _whitelistTodayOnly;

    // 显示/隐藏全局热键配置(修饰键 + 按键 + 预览文本)。
    [ObservableProperty] private bool _hkWin;
    [ObservableProperty] private bool _hkCtrl;
    [ObservableProperty] private bool _hkAlt;
    [ObservableProperty] private bool _hkShift;
    [ObservableProperty] private HotKeyKeyOption? _hkKey;
    [ObservableProperty] private string _hotKeyPreview = "";

    /// <summary>热键可选按键列表(修饰键用勾选框,本键用下拉)。</summary>
    public IReadOnlyList<HotKeyKeyOption> HotKeyKeys { get; } = BuildHotKeyKeys();

    private long _selectedLaneAppId;

    public string DbPath { get; }
    public string SamplingInfo => "采样 1 秒 / 落库 3 秒 / 刷新 1 秒";
    public string RuleInfo => "默认不落盘;仅「关注」落盘累计,「忽略」不显示,其余仅本次内存。";

    // 配置:开机自启;关闭主窗口时最小化到托盘(否则直接退出)。
    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private bool _closeToTray;

    // 配置:无操作多少分钟判定为“离开”并暂停计时。
    [ObservableProperty] private int _awayThresholdMinutes;

    partial void OnAutoStartChanged(bool value)
    {
        try { AutoStartManager.SetEnabled(value); }
        catch { /* 注册表写入失败不应崩溃 */ }
    }

    partial void OnCloseToTrayChanged(bool value)
        => _repo.SetSetting("close_to_tray", value ? "1" : "0");

    partial void OnAwayThresholdMinutesChanged(int value)
    {
        if (value < 1) return;   // 忽略非法值(不足 1 分钟)
        _options.AwayThreshold = TimeSpan.FromMinutes(value);   // 共享实例,采集线程下一拍即用新值
        _repo.SetSetting("away_threshold_minutes", value.ToString());
    }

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
                if (!item.IsEditing) item.DisplayName = u.DisplayName;
                item.IsTracked = u.Mode == TrackMode.Always;
                item.ThisRun = Format(thisRun);
                item.Cumulative = Format(cumulative);
                item.ExePath = u.ExePath;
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
                    ExePath = u.ExePath,
                });
            }
        }

        for (int i = LiveRows.Count - 1; i >= 0; i--)
            if (!seen.Contains(LiveRows[i].AppId) && !LiveRows[i].IsEditing) LiveRows.RemoveAt(i);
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
                ExePath = u.ExePath,
            });
        }
    }

    // 增量刷新(每秒):叠加内存实时用量使数值逐秒增长;保留行身份与编辑状态。
    private void RefreshWhitelist()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var live = _live.GetSnapshot().ToDictionary(x => x.AppId);
        // 今日(本地日)窗口,用于「今日前台」列。
        var todayFrom = new DateTimeOffset(DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Local)).ToUnixTimeSeconds();
        var todayFgMap = _repo.GetForegroundByAppInRange(todayFrom, todayFrom + 86400);
        // 各应用最后一次「前台」活动时间,用于「最近使用」列。
        var lastFgMap = _repo.GetLastForegroundByApp();
        var byId = new Dictionary<long, WhitelistRowVm>();
        foreach (var r in WhitelistRows) byId[r.AppId] = r;
        var seen = new HashSet<long>();

        foreach (var a in _repo.GetWhitelistRows(_runContext.RunStartTs))
        {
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
            // 今日前台:今天已落库前台段合计 + 当前运行未落库的前台增量(最近数秒,归今天)。
            var todayFg = (todayFgMap.TryGetValue(a.AppId, out var tf) ? tf : 0) + Math.Max(0, liveFg - a.ForegroundCurRun);

            // 「只显示今日」:跳过今天没有前台使用的应用(不加入 seen → 若已在列表则被移除)。
            if (WhitelistTodayOnly && todayFg <= 0) continue;
            seen.Add(a.AppId);
            // 累计走统一口径:max(数据库总量, 历史排除本次 + 内存本次, 历史下限),保证只增不减且与实时页一致。
            var dbTotalAll = a.TotalExclRun + a.TotalCurRun;
            var total = ResolveCumulative(a.AppId, dbTotalAll, a.TotalExclRun, liveTotal);
            // 「最近使用」= 最后一次「前台」活动时间:当前正处于前台(有未落库前台增量)显示"刚刚";
            // 否则取库中该应用最后的前台段结束时刻;从无前台记录时退化到最后活动时间。
            // (改用前台活动时间,修复:后台常驻/跨零点长期运行的应用「最近使用」显示错误的问题)
            var lastFg = lastFgMap.TryGetValue(a.AppId, out var lf) ? lf : 0;
            long lastUsedTs;
            if (liveFg > a.ForegroundCurRun) lastUsedTs = now;
            else if (lastFg > 0) lastUsedTs = lastFg;
            else lastUsedTs = a.LastUsed;

            if (byId.TryGetValue(a.AppId, out var item))
            {
                item.Icon = IconLoader.Load(a.ExePath);
                if (!item.IsEditing) item.DisplayName = a.DisplayName;
                item.TodayForegroundSeconds = todayFg;
                item.TodayForeground = Format(todayFg);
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
                var row = new WhitelistRowVm(a.AppId)
                {
                    Icon = IconLoader.Load(a.ExePath),
                    DisplayName = a.DisplayName,
                    TodayForegroundSeconds = todayFg,
                    TodayForeground = Format(todayFg),
                    ForegroundSeconds = fg,
                    Foreground = Format(fg),
                    CumulativeSeconds = total,
                    Cumulative = Format(total),
                    LastUsedTs = lastUsedTs,
                    LastUsed = FormatRelative(lastUsedTs, now),
                    ExePath = a.ExePath,
                };
                LoadAttachments(row);
                WhitelistRows.Add(row);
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

    // 清除某个关注应用的全部统计数据(二次确认)。清除后该应用退出关注(恢复默认),
    // 因此暂时不再出现在关注列表中。
    [RelayCommand]
    private void ClearStats(object? row)
    {
        if (row is not IAppRow a) return;

        var name = row is WhitelistRowVm w ? w.DisplayName : "该应用";
        var confirm = System.Windows.MessageBox.Show(
            $"确定要清除「{name}」的全部统计数据吗?\n\n" +
            "此操作将删除该应用的累计使用记录且不可恢复,清除后它将从关注列表中移除。",
            "Time Ledger — 清除统计数据",
            System.Windows.MessageBoxButton.OKCancel,
            System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.OK) return;

        // 1) 删除落盘统计;2) 退出关注(恢复默认)使其离开关注列表;
        // 3) 清空采集端内存本次用量;4) 去掉累计单调下限,避免数值回弹。
        _repo.ClearAppStats(a.AppId);
        _repo.SetTrackMode(a.AppId, TrackMode.Default);
        _live.ApplyTrackMode(a.AppId, TrackMode.Default);
        _live.ResetRunTotals(a.AppId);
        _cumulativeFloor.Remove(a.AppId);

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

    // 导出全部数据为 .tljson 文件(见 docs/DESIGN.md §12.6)。
    [RelayCommand]
    private void ExportData()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出数据",
            Filter = "Time Ledger 数据 (*.tljson)|*.tljson|JSON (*.json)|*.json",
            FileName = $"time-ledger-{DateTime.Now:yyyyMMdd-HHmmss}.tljson",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var bundle = _repo.Export();
            var json = System.Text.Json.JsonSerializer.Serialize(bundle, new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            System.IO.File.WriteAllText(dialog.FileName, json);
            System.Windows.MessageBox.Show(
                $"已导出 {bundle.Apps.Count} 个应用、{bundle.Segments.Count} 段使用记录。",
                "Time Ledger", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"导出失败:{ex.Message}", "Time Ledger",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    // 从 .tljson 文件导入数据(纯追加,按路径对齐,段按 uuid 去重,幂等)。
    [RelayCommand]
    private void ImportData()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入数据",
            Filter = "Time Ledger 数据 (*.tljson;*.json)|*.tljson;*.json|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var json = System.IO.File.ReadAllText(dialog.FileName);
            var bundle = System.Text.Json.JsonSerializer.Deserialize<ExportBundle>(json);
            if (bundle is null)
            {
                System.Windows.MessageBox.Show(
                    "文件内容无法解析。", "Time Ledger",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            var result = _repo.Import(bundle);
            // 导入可能带来与本地相邻/重叠的段,合并一次(此后不再在每次详情刷新时全表扫)。
            try { _repo.MergeOverlappingSegments(); } catch { /* 合并失败不影响展示 */ }
            _live.InvalidateTrackModeCache();
            Refresh();
            System.Windows.MessageBox.Show(
                $"导入完成:\n新增 {result.NewSegments} 段,跳过重复 {result.SkippedSegments} 段。\n" +
                $"新建 {result.NewApps} 个应用,并入现有 {result.MatchedExecutables} 个程序。",
                "Time Ledger", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"导入失败:{ex.Message}", "Time Ledger",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    // 进入内联编辑状态(由视图提供 TextBox 并在回车/失焦时提交)。
    [RelayCommand]
    private void RenameApp(object? row)
    {
        if (row is IEditableRow e) e.IsEditing = true;
    }

    // 从数据库把某关注行的附件加载到其 Attachments 集合(供右键子菜单展示)。
    private void LoadAttachments(WhitelistRowVm row)
    {
        row.Attachments.Clear();
        foreach (var att in _repo.GetAttachments(row.AppId))
            row.Attachments.Add(new AttachmentVm { Id = att.Id, Name = att.Name, Path = att.Path });
    }

    // 以下附件操作由「附件」子菜单的代码后置直接调用(轻量,不开独立窗口)。

    public void AddAttachmentFor(WhitelistRowVm row)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "选择要添加的文件" };
        if (dlg.ShowDialog() != true) return;
        _repo.AddAttachment(row.AppId, System.IO.Path.GetFileName(dlg.FileName), dlg.FileName);
        LoadAttachments(row);
    }

    public void RenameAttachmentFor(WhitelistRowVm row, AttachmentVm att)
    {
        var name = Microsoft.VisualBasic.Interaction.InputBox("附件名称:", "重命名", att.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        _repo.RenameAttachment(att.Id, name.Trim());
        LoadAttachments(row);
    }

    public void DeleteAttachmentFor(WhitelistRowVm row, AttachmentVm att)
    {
        if (System.Windows.MessageBox.Show(
                $"删除附件「{att.Name}」?(不会删除原文件)", "Time Ledger",
                System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning)
            != System.Windows.MessageBoxResult.OK)
            return;
        _repo.RemoveAttachment(att.Id);
        LoadAttachments(row);
    }

    /// <summary>把某附件在该行内上移(dir=-1)/下移(dir=+1),并持久化顺序。</summary>
    public void MoveAttachment(WhitelistRowVm row, AttachmentVm att, int dir)
    {
        var idx = row.Attachments.IndexOf(att);
        var ni = idx + dir;
        if (idx < 0 || ni < 0 || ni >= row.Attachments.Count) return;
        row.Attachments.Move(idx, ni);
        _repo.SetAttachmentOrder(row.Attachments.Select(a => a.Id).ToList());
    }

    /// <summary>拖动重排后按当前内存顺序持久化(供拖拽结束时调用)。</summary>
    public void PersistAttachmentOrder(WhitelistRowVm row)
        => _repo.SetAttachmentOrder(row.Attachments.Select(a => a.Id).ToList());

    // 提交重命名:写入 app.display_name,不动指纹与统计。下次启动/展示均用新名。
    public void CommitRename(IEditableRow row, string? newName)
    {
        if (!row.IsEditing) return;
        row.IsEditing = false;

        var name = newName?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            RefreshWhitelist(); // 空名无效,恢复原显示
            RefreshLive();
            return;
        }

        row.DisplayName = name;
        _repo.RenameApp(row.AppId, name);
        _live.ApplyDisplayName(row.AppId, name);   // 同步采集端内存名,否则实时页会被旧快照名覆盖
        RefreshWhitelist();
        RefreshLive(); // 同步实时页/关注页的显示名
    }

    // 取消编辑:丢弃未保存的输入,恢复为库中名称。
    public void CancelRename(IEditableRow row)
    {
        if (!row.IsEditing) return;
        row.IsEditing = false;
        RefreshWhitelist();
        RefreshLive();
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
        if (row is not IAppRow r) return;
        var details = _repo.GetAppDetails(r.AppId);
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
        var exePath = row switch
        {
            WhitelistRowVm w => w.ExePath,
            LiveRowVm l => l.ExePath,
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(exePath) || !System.IO.File.Exists(exePath))
        {
            System.Windows.MessageBox.Show(
                "可执行文件不存在,无法定位。", "Time Ledger",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "explorer.exe", $"/select,\"{exePath}\"") { UseShellExecute = true });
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

    partial void OnForegroundOnlyChanged(bool value)
    {
        _repo.SetSetting("detail_foreground_only", value ? "1" : "0");
        RefreshDetail();
    }

    partial void OnWhitelistTodayOnlyChanged(bool value)
    {
        _repo.SetSetting("whitelist_today_only", value ? "1" : "0");
        RefreshWhitelist();
    }

    partial void OnHkWinChanged(bool value) => ApplyHotKey();
    partial void OnHkCtrlChanged(bool value) => ApplyHotKey();
    partial void OnHkAltChanged(bool value) => ApplyHotKey();
    partial void OnHkShiftChanged(bool value) => ApplyHotKey();
    partial void OnHkKeyChanged(HotKeyKeyOption? value) => ApplyHotKey();

    /// <summary>根据当前勾选/选键重新注册全局热键并持久化。</summary>
    private void ApplyHotKey()
    {
        uint mods = 0;
        if (HkWin) mods |= HotKeyController.ModWin;
        if (HkCtrl) mods |= HotKeyController.ModCtrl;
        if (HkAlt) mods |= HotKeyController.ModAlt;
        if (HkShift) mods |= HotKeyController.ModShift;
        var vk = HkKey?.Vk ?? 0;
        _hotKeys.Set(mods, vk);
        HotKeyPreview = FormatHotKey(mods, vk);
    }

    private string FormatHotKey(uint mods, uint vk)
    {
        if (vk == 0) return "已禁用";
        var parts = new List<string>();
        if ((mods & HotKeyController.ModWin) != 0) parts.Add("Win");
        if ((mods & HotKeyController.ModCtrl) != 0) parts.Add("Ctrl");
        if ((mods & HotKeyController.ModAlt) != 0) parts.Add("Alt");
        if ((mods & HotKeyController.ModShift) != 0) parts.Add("Shift");
        parts.Add(HotKeyKeys.FirstOrDefault(k => k.Vk == vk)?.Label ?? $"0x{vk:X2}");
        return string.Join(" + ", parts);
    }

    private static List<HotKeyKeyOption> BuildHotKeyKeys()
    {
        var list = new List<HotKeyKeyOption> { new("(无 / 禁用)", 0), new("` ~", 0xC0), new("空格", 0x20) };
        for (char ch = 'A'; ch <= 'Z'; ch++) list.Add(new(ch.ToString(), ch));
        for (char d = '0'; d <= '9'; d++) list.Add(new(d.ToString(), d));
        for (int f = 1; f <= 12; f++) list.Add(new($"F{f}", (uint)(0x70 + f - 1)));
        return list;
    }

    [RelayCommand]
    private void PrevDay() => SelectedDate = SelectedDate.AddDays(-1);

    [RelayCommand]
    private void NextDay() => SelectedDate = SelectedDate.AddDays(1);

    [RelayCommand]
    private void RefreshDetail()
    {
        // 选定本地日期的 [0:00, 次日0:00) 窗口 → UTC 秒。
        var dayStartLocal = DateTime.SpecifyKind(SelectedDate.Date, DateTimeKind.Local);
        var fromTs = new DateTimeOffset(dayStartLocal).ToUnixTimeSeconds();
        var toTs = fromTs + 86400;

        var segments = _repo.GetSegmentsInRange(fromTs, toTs);

        // 按应用分组(段已按 app、start 排序)。
        var segsByApp = new Dictionary<long, (string Name, string? Path, List<SegmentRow> Rows)>();
        foreach (var s in segments)
        {
            if (!segsByApp.TryGetValue(s.AppId, out var g))
                g = (s.DisplayName, s.ExePath, new List<SegmentRow>());
            if (g.Path is null && s.ExePath is not null) g = g with { Path = s.ExePath };
            g.Rows.Add(s);
            segsByApp[s.AppId] = g;
        }

        // 生成泳道。ForegroundOnly=开:逐段渲染前台部分(纯前台段=整段,精确);
        // 关:合并相邻段为使用时段(与原效果一致),按主色着色。
        var lanes = new Dictionary<long, (string Name, string? Path, long Total, List<TimelineSegmentVm> Segs)>();
        foreach (var (appId, g) in segsByApp)
        {
            long total = 0;
            var vms = new List<TimelineSegmentVm>();

            if (ForegroundOnly)
            {
                foreach (var s in g.Rows)
                {
                    if (s.FgSeconds <= 0) continue;   // 只看前台:跳过纯后台段
                    var cs = Math.Max(s.StartTs, fromTs);
                    var ce = Math.Min(s.EndTs, toTs);
                    if (ce <= cs) continue;
                    var segTotal = s.FgSeconds + s.BgSeconds;
                    var frac = segTotal > 0 ? (double)s.FgSeconds / segTotal : 1.0;   // 纯前台段=1 → 整段精确
                    total += s.FgSeconds;
                    vms.Add(new TimelineSegmentVm
                    {
                        StartFraction = (cs - fromTs) / 86400.0,
                        WidthFraction = (ce - cs) * frac / 86400.0,
                        Fill = FgBrush,
                        Tooltip = $"{ToLocalHm(s.StartTs)}  前台 {Format(s.FgSeconds)}",
                    });
                }
            }
            else
            {
                foreach (var (start, end, fg, bg) in MergePeriods(g.Rows))
                {
                    var cs = Math.Max(start, fromTs);
                    var ce = Math.Min(end, toTs);
                    if (ce <= cs) continue;
                    total += fg + bg;
                    vms.Add(new TimelineSegmentVm
                    {
                        StartFraction = (cs - fromTs) / 86400.0,
                        WidthFraction = (ce - cs) / 86400.0,
                        Fill = fg >= bg ? FgBrush : BgBrush,
                        Tooltip = $"{ToLocalHm(start)}–{ToLocalHm(end)}  前台 {Format(fg)} / 后台 {Format(bg)}",
                    });
                }
            }

            if (vms.Count == 0) continue;   // 只看前台时,纯后台应用不显示
            lanes[appId] = (g.Name, g.Path, total, vms);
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

    /// <summary>点击时间轴空白处:取消当前选中的应用,隐藏当天使用时段面板。</summary>
    public void ClearLaneSelection() => ClearDailyBreakdown();

    private void LoadDailyBreakdown(long appId, string name)
    {
        _selectedLaneAppId = appId;
        SelectedLaneName = name;

        // 该应用在当前选定日期的各个使用时段(按起始时间排序)。
        DaySegments.Clear();
        var dayStartLocal = DateTime.SpecifyKind(SelectedDate.Date, DateTimeKind.Local);
        var fromTs = new DateTimeOffset(dayStartLocal).ToUnixTimeSeconds();
        var toTs = fromTs + 86400;
        var rows = _repo.GetSegmentsInRange(fromTs, toTs).Where(s => s.AppId == appId).ToList();
        if (ForegroundOnly)
        {
            // 只看前台:逐段列出前台时长(跳过纯后台段)。
            foreach (var s in rows)
            {
                if (s.FgSeconds <= 0) continue;
                DaySegments.Add(new SegmentDetailVm(
                    $"{ToLocalHm(s.StartTs)} – {ToLocalHm(s.EndTs)}",
                    Format(s.FgSeconds),
                    $"前台 {Format(s.FgSeconds)}",
                    FgBrush));
            }
        }
        else
        {
            // 全部:合并相邻段为使用时段(与原效果一致)。
            foreach (var (start, end, fg, bg) in MergePeriods(rows))
            {
                DaySegments.Add(new SegmentDetailVm(
                    $"{ToLocalHm(start)} – {ToLocalHm(end)}",
                    Format(fg + bg),
                    $"前台 {Format(fg)} · 后台 {Format(bg)}",
                    fg >= bg ? FgBrush : BgBrush));
            }
        }

        HasDailyBreakdown = true;
    }

    /// <summary>把同一应用按起始排序的段合并为使用时段(相邻/重叠即同段),用于「全部」视图还原合并后的整条形。</summary>
    private static List<(long Start, long End, long Fg, long Bg)> MergePeriods(IReadOnlyList<SegmentRow> rowsSortedByStart)
    {
        var result = new List<(long, long, long, long)>();
        bool has = false;
        long start = 0, end = 0, fg = 0, bg = 0;
        foreach (var s in rowsSortedByStart)
        {
            if (!has) { has = true; start = s.StartTs; end = s.EndTs; fg = s.FgSeconds; bg = s.BgSeconds; }
            else if (s.StartTs <= end) { end = Math.Max(end, s.EndTs); fg += s.FgSeconds; bg += s.BgSeconds; }
            else { result.Add((start, end, fg, bg)); start = s.StartTs; end = s.EndTs; fg = s.FgSeconds; bg = s.BgSeconds; }
        }
        if (has) result.Add((start, end, fg, bg));
        return result;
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
