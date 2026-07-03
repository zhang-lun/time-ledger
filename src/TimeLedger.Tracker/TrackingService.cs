using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TimeLedger.Core;
using TimeLedger.Core.Data;
using TimeLedger.Core.Models;

namespace TimeLedger.Tracker;

/// <summary>
/// 采集后台服务:每个采样间隔判定各应用处于"前台"还是"后台",分别累计时长。
/// - 内存中累计"本次运行"所有应用(黑名单除外)的用量,供主界面实时显示。
/// - 仅"白名单"(track_mode = ALWAYS)的应用按分钟分段写入 usage_segment 落盘(见 docs/DESIGN.md §12)。
/// - 黑名单(NEVER)既不显示也不落盘。其余(DEFAULT)只在内存、不落盘。
/// </summary>
public sealed class TrackingService : BackgroundService, ILiveUsageProvider
{
    private readonly TrackingRepository _repo;
    private readonly TrackingOptions _options;
    private readonly RunContext _runContext;
    private readonly ILogger<TrackingService> _logger;

    private readonly object _lock = new();

    // 本次运行各应用的内存累计(appId -> 前台/后台秒),用于显示;黑名单不在内。
    private readonly Dictionary<long, (double Fg, double Bg)> _runTotals = new();

    // appId -> (显示名, 跟踪策略, 可执行文件路径)。
    private readonly Dictionary<long, (string Name, TrackMode Mode, string? Path)> _appMeta = new();

    // 「打开中的使用段」:(executableId, 是否前台) -> 段(见 docs/DESIGN.md §12)。只对关注(ALWAYS)应用产段。
    // 前台拍与后台拍分别累进各自的纯段,使详情页能精确渲染「前台时间」。
    private readonly Dictionary<(long ExeId, bool Fg), OpenSegment> _openSegments = new();

    // 已断开、等待落库/终结的段(在锁内入队,Flush 在锁外写库)。
    private readonly List<OpenSegment> _segmentsToFinalize = new();

    // 本机设备标识(段溯源/合并用);本拍墙钟 UTC 秒。
    private string _deviceId = "";
    private long _tickNowSec;

    // 指纹解析缓存:fingerprint -> (exeId, appId, mode, name);定期清空以反映模式变更。
    private readonly Dictionary<string, (long ExeId, long AppId, TrackMode Mode, string Name)> _cache = new();

    // 权威模式覆盖:UI 改动后立即生效,采样时优先采用(消除在途采样竞态)。
    private readonly Dictionary<long, TrackMode> _modeOverrides = new();

    // 见过的进程:pid -> 解析结果。进程存活期间持续按后台累计(即使缩到托盘没窗口)。
    // StartTicks 用于识别 PID 复用:同一 PID 被新进程复用时启动时间不同,丢弃旧映射避免认错。
    private readonly Dictionary<int, (long ExeId, long AppId, TrackMode Mode, string Name, string? Path, long StartTicks)> _procResolved = new();

    // 本次会话曾被切到前台的应用。只有「前台过」或「关注」的应用才进入实时列表。
    private readonly HashSet<long> _foregroundedApps = new();

    // appId -> 该应用当前存活进程中最早的启动时间(UTC 秒),即「本次打开时间」;供关注页「最近使用」展示。
    private readonly Dictionary<long, long> _appOpened = new();

    private DateTime _lastTick;
    private DateTime _lastFlush;
    private DateTime _lastCacheRefresh;

    // 关注(ALWAYS)应用的 exe 路径集(小写),用于统计无窗口的后台关注进程;dirty 时强制刷新。
    private readonly HashSet<string> _alwaysPaths = new();
    private volatile bool _alwaysPathsDirty = true;

    // 工作站锁屏状态:锁屏期间不计时(前台/后台都跳过),避免锁屏后仍累计当前程序时长。
    private volatile bool _sessionLocked;

    // 回溯修正:自上次"确认活动"(有输入或前台在发声)以来累计的时长,判定离开时回滚。
    // _tickActive=false 的拍会把累计额外记入下面两个 pending;活动拍则清空 pending(确认为真实用量)。
    private bool _tickActive;
    private readonly Dictionary<long, (double Fg, double Bg)> _pendingRun = new();      // appId -> 待回滚的显示累计
    private readonly List<OpenSegment> _idleSegs = new();                              // 本次空闲期累进过的段(含跨零点已关闭的前一日段),离开时逐段回滚
    private readonly List<long> _segmentsToDelete = new();                              // 回滚后塌缩为单分钟、需删库的段 id

    public TrackingService(
        TrackingRepository repo,
        TrackingOptions options,
        RunContext runContext,
        ILogger<TrackingService> logger)
    {
        _repo = repo;
        _options = options;
        _runContext = runContext;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _lastTick = _lastFlush = _lastCacheRefresh = DateTime.UtcNow;
        _deviceId = _repo.GetOrCreateDeviceId();

        // 订阅会话切换事件:锁屏/解锁时更新 _sessionLocked,锁屏期间跳过计时。
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;

        // 启动清理:合并因采集进程重启而跨 run 产生的重叠/相邻段(见 MergeOverlappingSegments)。
        try { _repo.MergeOverlappingSegments(); }
        catch (Exception ex) { _logger.LogError(ex, "启动合并段失败"); }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    Tick();
                }
                catch (Exception ex)
                {
                    // 单次采样失败不应中断采集循环(否则会拖垮整个 Host)。
                    _logger.LogError(ex, "采样失败");
                }
                await Task.Delay(_options.PollInterval, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止。
        }
        finally
        {
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
            Flush(force: true);
        }
    }

    /// <summary>锁屏/解锁事件:锁屏期间置位 _sessionLocked,Tick 据此跳过计时。</summary>
    private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case Microsoft.Win32.SessionSwitchReason.SessionLock:
                _sessionLocked = true;
                break;
            case Microsoft.Win32.SessionSwitchReason.SessionUnlock:
                _sessionLocked = false;
                break;
        }
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        var elapsed = (now - _lastTick).TotalSeconds;
        _lastTick = now;
        if (elapsed <= 0) return;
        _tickNowSec = ((DateTimeOffset)now).ToUnixTimeSeconds();

        // 睡眠/挂起保护:两拍间隔异常变大(如合盖休眠后唤醒)说明中间程序未运行,跳过本拍累计。
        var gap = elapsed > _options.PollInterval.TotalSeconds * 2;

        // 锁屏保护:锁屏期间用户未真正使用任何程序,跳过本拍累计(前台/后台均不计)。
        var skip = gap || _sessionLocked;

        // 活动/离开判定:
        //  - inputRecent:上一拍内有过键鼠输入(GetIdleTime 会在输入时清零)。
        //  - audioPlaying:前台程序正在发声(看视频/听歌),按"在场"处理。
        //  - active:本拍视为真实使用,累计确认落定(清空 pending)。
        //  - away:无输入且无声音且空闲达阈值 → 人离开;回滚自上次活动以来的累计([最后活动, 现在])。
        var inputWindow = TimeSpan.FromSeconds(Math.Max(2, _options.PollInterval.TotalSeconds * 2));
        var idle = IdleDetector.GetIdleTime();
        var inputRecent = idle < inputWindow;
        var audioPlaying = !inputRecent && AudioMonitor.IsForegroundAudioPlaying();
        var active = inputRecent || audioPlaying;
        _tickActive = active;

        var away = !skip && idle >= _options.AwayThreshold && !audioPlaying;
        if (away)
        {
            skip = true;
            RollbackPending();   // 回溯删除 [最后活动, 现在] 的计时
        }

        if (now - _lastCacheRefresh >= _options.CacheRefreshInterval)
        {
            lock (_lock) _cache.Clear();
            _lastCacheRefresh = now;
            _alwaysPathsDirty = true;   // 顺带刷新关注路径集
        }

        if (_alwaysPathsDirty)
        {
            RefreshAlwaysPaths();
            _alwaysPathsDirty = false;
        }

        if (!skip)
        {
            // 活动拍:此前空闲期记入 pending 的累计视为真实用量,提交并清空,不再回滚。
            if (_tickActive) ClearPending();

            // 前台应用。
            long fgAppId = 0;
            int fgPid = 0;
            var fg = ProcessFingerprinter.Capture();
            if (fg is not null && Resolve(fg) is { } fgr)
            {
                fgPid = (int)fg.ProcessId;
                _procResolved[fgPid] = (fgr.ExeId, fgr.AppId, fgr.Mode, fgr.Name, fg.ExePath, fg.StartTicks);
                _foregroundedApps.Add(fgr.AppId);   // 标记为"前台过",可进入实时列表
                fgAppId = Account(fgr, elapsed, 0, fg.ExePath);
            }

            // 记录所有"带主窗口"的进程(含最小化),外加无窗口但命中关注路径的进程。
            HashSet<string> alwaysSnapshot;
            lock (_lock) alwaysSnapshot = new HashSet<string>(_alwaysPaths);
            foreach (var w in ProcessFingerprinter.EnumerateTracked(alwaysSnapshot))
            {
                if (Resolve(w) is not { } r) continue;
                _procResolved[(int)w.ProcessId] = (r.ExeId, r.AppId, r.Mode, r.Name, w.ExePath, w.StartTicks);
            }

            // 后台:见过的进程只要还存活就算后台(覆盖缩到托盘、无窗口的情况)。
            // 按应用去重,避免多进程应用(浏览器/微信)重复累计。
            var bgApps = new Dictionary<long, (long ExeId, long AppId, TrackMode Mode, string Name, string? Path, long StartTicks)>();
            foreach (var pid in _procResolved.Keys.ToList())
            {
                var res = _procResolved[pid];
                // 校验进程身份:不存活,或 PID 被复用(启动时间不一致)则丢弃。
                if (!IsSameProcessAlive(pid, res.StartTicks))
                {
                    _procResolved.Remove(pid);
                    continue;
                }
                if (res.AppId == fgAppId) continue;   // 前台应用已计
                bgApps[res.AppId] = res;              // 每个应用记一次
            }

            foreach (var res in bgApps.Values)
            {
                // 只显示/累计「前台过」或「关注」的应用,其余即使在后台也不进列表。
                var mode = _modeOverrides.TryGetValue(res.AppId, out var o) ? o : res.Mode;
                if (mode != TrackMode.Always && !_foregroundedApps.Contains(res.AppId))
                    continue;
                Account((res.ExeId, res.AppId, res.Mode, res.Name), 0, elapsed, res.Path);
            }

            // 进程已全部退出的应用从实时列表移除(实时页只展示当前在运行的程序)。
            // 落盘走「打开中的段」(按 exeId),不受此影响,数据不丢。
            var aliveAppIds = new HashSet<long>();
            foreach (var res in _procResolved.Values) aliveAppIds.Add(res.AppId);

            // 每个应用的「本次打开时间」= 其当前存活进程中最早的启动时间(多进程应用取主进程)。
            var openedByApp = new Dictionary<long, long>();
            foreach (var res in _procResolved.Values)
            {
                if (res.StartTicks <= 0) continue;
                var sec = new DateTimeOffset(new DateTime(res.StartTicks, DateTimeKind.Utc)).ToUnixTimeSeconds();
                if (!openedByApp.TryGetValue(res.AppId, out var cur) || sec < cur)
                    openedByApp[res.AppId] = sec;
            }

            var removedAny = false;
            lock (_lock)
            {
                foreach (var appId in _runTotals.Keys.ToList())
                {
                    if (aliveAppIds.Contains(appId)) continue;
                    _runTotals.Remove(appId);
                    _appMeta.Remove(appId);
                    _foregroundedApps.Remove(appId);   // 下次再启动时重新按"前台过"判定
                    removedAny = true;
                }

                // 刷新各应用「本次打开时间」(以当前存活进程为准;退出的应用一并清掉)。
                _appOpened.Clear();
                foreach (var kv in openedByApp) _appOpened[kv.Key] = kv.Value;

                // 段断开:打开中的段若已空闲≥1分钟(含进程退出),关闭它(单分钟段丢弃,见 §12.2)。
                SweepIdleSegments();
            }

            // 有应用退出时立即落库,让「关注」页的已落库本次值及时跟上内存清空前的累计,避免短暂回退。
            if (removedAny) Flush(force: false);
        }

        if (now - _lastFlush >= _options.FlushInterval)
            Flush(force: false);
    }

    private static bool IsSameProcessAlive(int pid, long expectedStartTicks)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            if (p.HasExited) return false;
            // 期望启动时间为 0 表示原本就读不到(权限受限),不做复用校验。
            if (expectedStartTicks == 0) return true;
            try
            {
                return p.StartTime.ToUniversalTime().Ticks == expectedStartTicks;
            }
            catch
            {
                // 无法读取当前启动时间时,保守认为仍是同一进程。
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>解析指纹到 (exeId, appId, mode, name);系统忽略表/自身返回 null。</summary>
    private (long ExeId, long AppId, TrackMode Mode, string Name)? Resolve(ForegroundInfo info)
    {
        if (_options.IgnoredProcessNames.Contains(info.ExeName) ||
            info.ExeName.Equals(_options.SelfProcessName, StringComparison.OrdinalIgnoreCase))
            return null;

        lock (_lock)
        {
            if (_cache.TryGetValue(info.Fingerprint, out var cached))
                return cached;
        }

        var resolved = _repo.ResolveExecutable(
            info.Fingerprint, info.ExeName, info.ExePath,
            info.FileDescription, info.Company, info.ProductName);

        lock (_lock) _cache[info.Fingerprint] = resolved;
        return resolved;
    }

    /// <summary>把本拍用量记入内存(显示)与白名单待落库队列。返回 appId(忽略返回 0)。</summary>
    private long Account((long ExeId, long AppId, TrackMode Mode, string Name) r, double fg, double bg, string? exePath)
    {
        lock (_lock)
        {
            // 权威覆盖优先,避免改前的在途采样把已忽略的应用加回来。
            var mode = _modeOverrides.TryGetValue(r.AppId, out var o) ? o : r.Mode;

            if (mode == TrackMode.Never)
            {
                _runTotals.Remove(r.AppId);
                _appMeta.Remove(r.AppId);
                return 0;
            }

            _appMeta[r.AppId] = (r.Name, mode, exePath);
            var cur = _runTotals.TryGetValue(r.AppId, out var v) ? v : (Fg: 0d, Bg: 0d);
            _runTotals[r.AppId] = (cur.Fg + fg, cur.Bg + bg);

            // 非活动拍(空闲但未到阈值):把本拍累计记入 pending,判定离开时回滚删除。
            if (!_tickActive)
            {
                var p = _pendingRun.TryGetValue(r.AppId, out var pv) ? pv : (Fg: 0d, Bg: 0d);
                _pendingRun[r.AppId] = (p.Fg + fg, p.Bg + bg);
            }

            if (mode == TrackMode.Always)
            {
                // 关注应用:把本拍秒数累进「打开中的段」(按分钟分段,见 §12)。
                AccrueSegment(r.ExeId, fg, bg);
            }
        }
        return r.AppId;
    }

    /// <summary>
    /// 把本拍秒数累进某可执行文件「打开中的段」。需在持锁下调用。
    /// 段边界规则见 docs/DESIGN.md §12:跨本地零点或返回时已断段则开新段。
    /// </summary>
    private void AccrueSegment(long exeId, double fg, double bg)
    {
        // 前台拍(fg>0)与后台拍(bg>0)分别累进各自的纯段(前台段只含前台秒,后台段只含后台秒)。
        var isFg = fg > 0;
        var key = (exeId, isFg);
        var curMin = (_tickNowSec / 60) * 60;
        if (!_openSegments.TryGetValue(key, out var seg))
        {
            seg = NewSegment(exeId, curMin);
            _openSegments[key] = seg;
        }
        else if (curMin - seg.LastActiveMinute > 60 || LocalDateOf(curMin) != seg.StartLocalDate)
        {
            // 空闲≥1分钟(该状态未再出现)或跨本地零点 → 断旧段、开新段。
            EnqueueClose(seg);
            seg = NewSegment(exeId, curMin);
            _openSegments[key] = seg;
        }

        // 非活动拍:把本拍累进记到「该段」上(跨零点断段后新段也各自记),供离开时逐段回滚。
        if (!_tickActive)
        {
            if (!seg.InIdle)
            {
                seg.InIdle = true;
                seg.PreIdleMinute = seg.LastActiveMinute;
                seg.IdleFg = 0;
                seg.IdleBg = 0;
                _idleSegs.Add(seg);
            }
            seg.IdleFg += fg;
            seg.IdleBg += bg;
        }

        seg.LastActiveMinute = curMin;
        seg.Fg += fg;
        seg.Bg += bg;
    }

    /// <summary>关闭所有「已空闲≥1分钟」的打开段(含进程退出场景)。需在持锁下调用。</summary>
    private void SweepIdleSegments()
    {
        var curMin = (_tickNowSec / 60) * 60;
        foreach (var key in _openSegments.Keys.ToList())
        {
            var seg = _openSegments[key];
            if (curMin - seg.LastActiveMinute > 60)
            {
                EnqueueClose(seg);
                _openSegments.Remove(key);
            }
        }
    }

    // 关闭一个段:跨了分钟才入队落库;单分钟段直接丢弃(§12.2)。
    private void EnqueueClose(OpenSegment seg)
    {
        if (SpansMultipleMinutes(seg)) _segmentsToFinalize.Add(seg);
    }

    private OpenSegment NewSegment(long exeId, long startMin) => new()
    {
        ExeId = exeId,
        Uuid = Guid.NewGuid().ToString("N"),
        RunStart = _runContext.RunStartTs,
        StartTs = startMin,
        LastActiveMinute = startMin,
        StartLocalDate = LocalDateOf(startMin),
        DbId = 0,
    };

    private static bool SpansMultipleMinutes(OpenSegment seg) => seg.LastActiveMinute > seg.StartTs;

    private static DateOnly LocalDateOf(long unixSec) =>
        DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(unixSec).ToLocalTime().DateTime);

    /// <summary>把打开/已断开的段落库。退出时(force)终结全部打开段。DB 写在锁外进行。</summary>
    private void Flush(bool force)
    {
        _lastFlush = DateTime.UtcNow;
        var batch = new List<OpenSegment>();
        List<long> deletes;

        lock (_lock)
        {
            // 已断开待落库的段。
            batch.AddRange(_segmentsToFinalize);
            _segmentsToFinalize.Clear();

            // 打开中且已跨分钟的段:周期更新其 end_ts/秒数;退出时一并终结。
            foreach (var seg in _openSegments.Values)
                if (SpansMultipleMinutes(seg)) batch.Add(seg);
            if (force) _openSegments.Clear();

            // 回溯修正后塌缩为单分钟、需从库中删除的段。
            deletes = new List<long>(_segmentsToDelete);
            _segmentsToDelete.Clear();
        }

        foreach (var id in deletes)
        {
            try { _repo.DeleteSegment(id); }
            catch (Exception ex) { _logger.LogError(ex, "删除回滚段失败"); }
        }

        foreach (var seg in batch)
        {
            try
            {
                // tick 线程内单线程访问,回写 DbId 安全。
                seg.DbId = _repo.UpsertSegment(
                    seg.DbId, seg.Uuid, seg.ExeId, seg.RunStart,
                    seg.StartTs, seg.LastActiveMinute + 60,
                    (long)Math.Round(seg.Fg), (long)Math.Round(seg.Bg), _deviceId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "写入使用段失败");
            }
        }
    }

    /// <summary>活动确认:此前空闲期记入 pending 的累计视为真实用量,清空不再回滚。需在锁外调用。</summary>
    private void ClearPending()
    {
        lock (_lock)
        {
            _pendingRun.Clear();
            foreach (var seg in _idleSegs) { seg.InIdle = false; seg.IdleFg = 0; seg.IdleBg = 0; }
            _idleSegs.Clear();
        }
    }

    /// <summary>
    /// 回溯修正:判定"人离开"时,把自上次活动以来累计的时长([最后活动, 现在])从显示与段中扣除。
    /// 段回滚后若不再跨分钟则丢弃(已入库的删库);仍跨分钟则由下次 Flush 回写修正后的 end_ts/秒数。
    /// </summary>
    private void RollbackPending()
    {
        var changed = false;
        lock (_lock)
        {
            if (_pendingRun.Count == 0 && _idleSegs.Count == 0) return;
            changed = true;

            // 1) 显示累计:扣除 pending,清零的应用从实时列表移除。
            foreach (var (appId, p) in _pendingRun)
            {
                if (!_runTotals.TryGetValue(appId, out var cur)) continue;
                var fg = Math.Max(0, cur.Fg - p.Fg);
                var bg = Math.Max(0, cur.Bg - p.Bg);
                if (fg < 0.5 && bg < 0.5)
                {
                    _runTotals.Remove(appId);
                    _appMeta.Remove(appId);
                }
                else
                {
                    _runTotals[appId] = (fg, bg);
                }
            }
            _pendingRun.Clear();

            // 2) 使用段:逐段扣除空闲累进、回退最后活跃分钟。跨零点时前一日的段已关闭并入库,
            //    这里同样修正它(不在 _openSegments 里 → 排队回写/删除),确保昨天的误记录也被扣掉。
            foreach (var seg in _idleSegs)
            {
                seg.Fg = Math.Max(0, seg.Fg - seg.IdleFg);
                seg.Bg = Math.Max(0, seg.Bg - seg.IdleBg);
                seg.LastActiveMinute = seg.PreIdleMinute;
                seg.InIdle = false;
                seg.IdleFg = 0;
                seg.IdleBg = 0;

                // 该段是否仍是某个打开中的段?
                var openKey = default((long ExeId, bool Fg));
                var isOpen = false;
                foreach (var kv in _openSegments)
                    if (ReferenceEquals(kv.Value, seg)) { openKey = kv.Key; isOpen = true; break; }

                if (!SpansMultipleMinutes(seg))
                {
                    // 回退后塌缩为单分钟段:丢弃(§12.2);已入库的排队删除,未落库的从队列撤下。
                    if (seg.DbId != 0) _segmentsToDelete.Add(seg.DbId);
                    if (isOpen) _openSegments.Remove(openKey);
                    _segmentsToFinalize.Remove(seg);
                }
                else if (!isOpen && !_segmentsToFinalize.Contains(seg))
                {
                    // 已关闭(如跨零点的前一日段)且仍跨分钟:排队回写修正后的值。
                    _segmentsToFinalize.Add(seg);
                }
                // 仍打开且跨分钟:下次 Flush 自动回写。
            }
            _idleSegs.Clear();
        }

        // 落盘修正(回写仍打开的多分钟段的新 end_ts/秒数,并处理排队删除)。
        if (changed) Flush(force: false);
    }

    /// <summary>打开中的使用段(内存态);跨了分钟才落库,见 docs/DESIGN.md §12。</summary>
    private sealed class OpenSegment
    {
        public long ExeId;
        public string Uuid = "";
        public long RunStart;
        public long StartTs;            // 段起始(对齐到分钟,UTC 秒)
        public long LastActiveMinute;   // 最后活跃分钟(对齐到分钟,UTC 秒)
        public DateOnly StartLocalDate; // 起始的本地日期(用于跨零点断段)
        public double Fg, Bg;           // 段内前台/后台秒(含小数余量)
        public long DbId;               // 0 = 尚未入库

        // 回溺修正用:本次空闲期累进到本段的前台/后台秒,以及进入空闲前的最后活跃分钟。
        public bool InIdle;
        public double IdleFg, IdleBg;
        public long PreIdleMinute;
    }

    public IReadOnlyList<LiveUsage> GetSnapshot()
    {
        lock (_lock)
        {
            var list = new List<LiveUsage>(_runTotals.Count);
            foreach (var kv in _runTotals)
            {
                var meta = _appMeta.TryGetValue(kv.Key, out var m) ? m : (Name: "?", Mode: TrackMode.Default, Path: (string?)null);
                var opened = _appOpened.TryGetValue(kv.Key, out var ot) ? ot : 0;
                list.Add(new LiveUsage(
                    kv.Key, meta.Name, meta.Mode,
                    (long)Math.Round(kv.Value.Fg), (long)Math.Round(kv.Value.Bg), meta.Path, opened));
            }
            return list;
        }
    }

    /// <summary>从数据库刷新「关注应用的 exe 路径集」(小写),供无窗口后台进程匹配。</summary>
    private void RefreshAlwaysPaths()
    {
        try
        {
            var paths = _repo.GetAlwaysExePaths();
            lock (_lock)
            {
                _alwaysPaths.Clear();
                foreach (var p in paths)
                    if (!string.IsNullOrWhiteSpace(p)) _alwaysPaths.Add(p.ToLowerInvariant());
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "刷新关注路径失败");
        }
    }

    public void InvalidateTrackModeCache()
    {
        _alwaysPathsDirty = true;
        lock (_lock)
        {
            _cache.Clear();
            foreach (var appId in _appMeta.Keys.ToList())
            {
                var mode = _repo.GetTrackMode(appId);
                if (mode == TrackMode.Never)
                {
                    _runTotals.Remove(appId);
                    _appMeta.Remove(appId);
                }
                else
                {
                    _appMeta[appId] = (_appMeta[appId].Name, mode, _appMeta[appId].Path);
                }
            }
        }
    }

    public void ApplyTrackMode(long appId, TrackMode mode)
    {
        _alwaysPathsDirty = true;
        lock (_lock)
        {
            _modeOverrides[appId] = mode;
            _cache.Clear();   // 强制后续采样按新策略重新解析

            if (mode == TrackMode.Never)
            {
                _runTotals.Remove(appId);
                _appMeta.Remove(appId);
            }
            else if (_appMeta.TryGetValue(appId, out var m))
            {
                _appMeta[appId] = (m.Name, mode, m.Path);
            }
        }
    }

    public void ApplyDisplayName(long appId, string name)
    {
        lock (_lock)
        {
            if (_appMeta.TryGetValue(appId, out var m))
                _appMeta[appId] = (name, m.Mode, m.Path);
            // 指纹解析缓存里的名字也会过期,清空让后续采样按新名重新解析。
            _cache.Clear();
        }
    }

    public void ResetRunTotals(long appId)
    {
        lock (_lock)
        {
            // 收集该应用名下所有 exeId(来自进程解析与指纹缓存),用于清除在途打开段,
            // 避免清除统计后仍有旧段被落库,导致数据"复活"。
            var exeIds = new HashSet<long>();
            foreach (var kv in _procResolved)
                if (kv.Value.AppId == appId) exeIds.Add(kv.Value.ExeId);
            foreach (var kv in _cache)
                if (kv.Value.AppId == appId) exeIds.Add(kv.Value.ExeId);

            foreach (var exeId in exeIds)
                foreach (var key in _openSegments.Keys.Where(k => k.ExeId == exeId).ToList())
                    _openSegments.Remove(key);

            // 清掉本次运行内存累计与相关状态;进程若仍在运行,下拍会以零重新计数。
            _runTotals.Remove(appId);
            _appMeta.Remove(appId);
            _foregroundedApps.Remove(appId);
            foreach (var pid in _procResolved.Where(kv => kv.Value.AppId == appId).Select(kv => kv.Key).ToList())
                _procResolved.Remove(pid);
            _cache.Clear();
        }
    }
}
