using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TimeLedger.Core;
using TimeLedger.Core.Data;
using TimeLedger.Core.Models;

namespace TimeLedger.Tracker;

/// <summary>
/// 采集后台服务:每个采样间隔判定各应用处于"前台"还是"后台",分别累计时长。
/// - 内存中累计"本次运行"所有应用(黑名单除外)的用量,供主界面实时显示。
/// - 仅"白名单"(track_mode = ALWAYS)的应用增量写入 usage_stat 落盘累计。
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

    // 待落库的白名单累计(executableId -> 前台/后台秒,含小数余量)。
    private readonly Dictionary<long, (double Fg, double Bg)> _pending = new();

    // 指纹解析缓存:fingerprint -> (exeId, appId, mode, name);定期清空以反映模式变更。
    private readonly Dictionary<string, (long ExeId, long AppId, TrackMode Mode, string Name)> _cache = new();

    // 权威模式覆盖:UI 改动后立即生效,采样时优先采用(消除在途采样竞态)。
    private readonly Dictionary<long, TrackMode> _modeOverrides = new();

    // 见过的进程:pid -> 解析结果。进程存活期间持续按后台累计(即使缩到托盘没窗口)。
    private readonly Dictionary<int, (long ExeId, long AppId, TrackMode Mode, string Name, string? Path)> _procResolved = new();

    // 本次会话曾被切到前台的应用。只有「前台过」或「关注」的应用才进入实时列表。
    private readonly HashSet<long> _foregroundedApps = new();

    private DateTime _lastTick;
    private DateTime _lastFlush;
    private DateTime _lastCacheRefresh;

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
            Flush(force: true);
        }
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        var elapsed = (now - _lastTick).TotalSeconds;
        _lastTick = now;
        if (elapsed <= 0) return;

        // 睡眠/挂起保护:两拍间隔异常变大(如合盖休眠后唤醒)说明中间程序未运行,跳过本拍累计。
        var gap = elapsed > _options.PollInterval.TotalSeconds * 2;

        if (now - _lastCacheRefresh >= _options.CacheRefreshInterval)
        {
            lock (_lock) _cache.Clear();
            _lastCacheRefresh = now;
        }

        if (!gap)
        {
            // 前台应用。
            long fgAppId = 0;
            int fgPid = 0;
            var fg = ProcessFingerprinter.Capture();
            if (fg is not null && Resolve(fg) is { } fgr)
            {
                fgPid = (int)fg.ProcessId;
                _procResolved[fgPid] = (fgr.ExeId, fgr.AppId, fgr.Mode, fgr.Name, fg.ExePath);
                _foregroundedApps.Add(fgr.AppId);   // 标记为"前台过",可进入实时列表
                fgAppId = Account(fgr, elapsed, 0, fg.ExePath);
            }

            // 记录所有"带主窗口"的进程(含最小化)。
            foreach (var w in ProcessFingerprinter.EnumerateWindowed())
            {
                if (Resolve(w) is not { } r) continue;
                _procResolved[(int)w.ProcessId] = (r.ExeId, r.AppId, r.Mode, r.Name, w.ExePath);
            }

            // 后台:见过的进程只要还存活就算后台(覆盖缩到托盘、无窗口的情况)。
            // 按应用去重,避免多进程应用(浏览器/微信)重复累计。
            var bgApps = new Dictionary<long, (long ExeId, long AppId, TrackMode Mode, string Name, string? Path)>();
            foreach (var pid in _procResolved.Keys.ToList())
            {
                if (!IsProcessAlive(pid))
                {
                    _procResolved.Remove(pid);
                    continue;
                }
                var res = _procResolved[pid];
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
        }

        if (now - _lastFlush >= _options.FlushInterval)
            Flush(force: false);
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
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

            if (mode == TrackMode.Always)
            {
                var p = _pending.TryGetValue(r.ExeId, out var pv) ? pv : (Fg: 0d, Bg: 0d);
                _pending[r.ExeId] = (p.Fg + fg, p.Bg + bg);
            }
        }
        return r.AppId;
    }

    /// <summary>把白名单累计的整数秒写库,保留小数余量。DB 写在锁外进行。</summary>
    private void Flush(bool force)
    {
        _lastFlush = DateTime.UtcNow;
        var batch = new List<(long Exe, long Fg, long Bg)>();

        lock (_lock)
        {
            foreach (var exeId in _pending.Keys.ToList())
            {
                var (fg, bg) = _pending[exeId];
                long fgWhole = force ? (long)Math.Round(fg) : (long)fg;
                long bgWhole = force ? (long)Math.Round(bg) : (long)bg;
                if (fgWhole > 0 || bgWhole > 0) batch.Add((exeId, fgWhole, bgWhole));
                _pending[exeId] = (fg - fgWhole, bg - bgWhole);
            }
            if (force) _pending.Clear();
        }

        foreach (var b in batch)
        {
            try
            {
                _repo.AddUsage(b.Exe, _runContext.RunStartTs, b.Fg, b.Bg);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "写入用量失败");
            }
        }
    }

    public IReadOnlyList<LiveUsage> GetSnapshot()
    {
        lock (_lock)
        {
            var list = new List<LiveUsage>(_runTotals.Count);
            foreach (var kv in _runTotals)
            {
                var meta = _appMeta.TryGetValue(kv.Key, out var m) ? m : (Name: "?", Mode: TrackMode.Default, Path: (string?)null);
                list.Add(new LiveUsage(
                    kv.Key, meta.Name, meta.Mode,
                    (long)Math.Round(kv.Value.Fg), (long)Math.Round(kv.Value.Bg), meta.Path));
            }
            return list;
        }
    }

    public void InvalidateTrackModeCache()
    {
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
}
