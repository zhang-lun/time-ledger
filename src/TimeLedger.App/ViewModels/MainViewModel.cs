using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TimeLedger.Core;
using TimeLedger.Core.Data;
using TimeLedger.Core.Models;
using TimeLedger.Tracker;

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

public sealed record WhitelistRowVm(long AppId, ImageSource? Icon, string DisplayName, string Foreground, string Cumulative) : IAppRow;

public sealed record BlacklistRowVm(long AppId, ImageSource? Icon, string DisplayName) : IAppRow;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly ILiveUsageProvider _live;
    private readonly TrackingRepository _repo;
    private readonly AppLauncher _launcher;
    private readonly RunContext _runContext;
    private readonly System.Windows.Threading.DispatcherTimer _timer;

    [ObservableProperty]
    private int _selectedTab;

    public MainViewModel(ILiveUsageProvider live, TrackingRepository repo, AppLauncher launcher, RunContext runContext, Database db)
    {
        _live = live;
        _repo = repo;
        _launcher = launcher;
        _runContext = runContext;
        DbPath = db.DbPath;

        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();

        RebuildLive();
        RefreshWhitelist();
        RefreshBlacklist();
    }

    public ObservableCollection<LiveRowVm> LiveRows { get; } = new();
    public ObservableCollection<WhitelistRowVm> WhitelistRows { get; } = new();
    public ObservableCollection<BlacklistRowVm> BlacklistRows { get; } = new();

    public string DbPath { get; }
    public string SamplingInfo => "采样 1 秒 / 落库 3 秒 / 刷新 1 秒";
    public string RuleInfo => "默认不落盘;仅「关注」落盘累计,「忽略」不显示,其余仅本次内存。";

    private int _tick;

    private void OnTick()
    {
        RefreshLive();
        if (++_tick % 5 == 0)
        {
            RefreshWhitelist();
            RefreshBlacklist();
        }
    }

    // 原地增量更新:不清空集合,保留对象身份与选中项,避免右键菜单/选中丢失。
    private void RefreshLive()
    {
        var historical = _repo.GetHistoricalTotalsExcludingRun(_runContext.RunStartTs);
        var byId = new Dictionary<long, LiveRowVm>();
        foreach (var r in LiveRows) byId[r.AppId] = r;
        var seen = new HashSet<long>();

        foreach (var u in _live.GetSnapshot())
        {
            seen.Add(u.AppId);
            var thisRun = u.ForegroundSeconds + u.BackgroundSeconds;
            var cumulative = thisRun + (historical.TryGetValue(u.AppId, out var h) ? h : 0);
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
        LiveRows.Clear();
        foreach (var u in _live.GetSnapshot()
                     .OrderByDescending(x => x.Mode == TrackMode.Always)
                     .ThenByDescending(x => x.ForegroundSeconds + x.BackgroundSeconds))
        {
            var thisRun = u.ForegroundSeconds + u.BackgroundSeconds;
            var cumulative = thisRun + (historical.TryGetValue(u.AppId, out var h) ? h : 0);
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

    private void RefreshWhitelist()
    {
        WhitelistRows.Clear();
        foreach (var a in _repo.GetAppsWithCumulative(TrackMode.Always))
            WhitelistRows.Add(new WhitelistRowVm(a.AppId, IconLoader.Load(a.ExePath), a.DisplayName, Format(a.Foreground), Format(a.Foreground + a.Background)));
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

    private static string Format(long seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}h {ts.Minutes}m"
            : $"{ts.Minutes}m {ts.Seconds}s";
    }
}
