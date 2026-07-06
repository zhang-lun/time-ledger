using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TimeLedger.App.ViewModels;
using TimeLedger.Core;
using TimeLedger.Core.Data;
using TimeLedger.Tracker;

namespace TimeLedger.App;

/// <summary>
/// 应用入口:构建 DI Host,托管采集后台服务(写),并提供展示窗口(读)。
/// 采集与展示通过 Core 仓储解耦。
/// </summary>
public partial class App : System.Windows.Application
{
    private IHost? _host;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private bool _exiting;
    private System.Threading.Mutex? _singleInstanceMutex;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 单实例:同一版本只允许一个实例(Debug 与 Release 用不同互斥名,可同时运行)。
        _singleInstanceMutex = new System.Threading.Mutex(initiallyOwned: true, AppPaths.SingleInstanceMutex, out var isNew);
        if (!isNew)
        {
            System.Windows.MessageBox.Show(
                AppPaths.IsDev ? "Time Ledger(开发版)已在运行。" : "Time Ledger 已在运行。",
                "Time Ledger", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        // 关闭主窗口不退出程序;退出由托盘菜单显式触发。
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                // Core:数据库 + 仓储
                services.AddSingleton<Database>(_ =>
                {
                    // Debug 用独立 dev 库(首次从正式库播种),与正式版数据隔离。
                    AppPaths.SeedDevDbIfNeeded();
                    var db = new Database(AppPaths.DbPath);
                    db.Initialize();
                    return db;
                });
                services.AddSingleton<TrackingRepository>();
                services.AddSingleton<IUsageQuery, UsageQuery>();

                // 本次运行上下文(采集与展示共享)
                services.AddSingleton<RunContext>();

                // Tracker:采集服务 + 启动器
                services.AddSingleton<TrackingOptions>(sp =>
                {
                    var opt = new TrackingOptions();
                    // 从设置读取“离开”阈值(分钟);缺失/非法则用默认值。
                    var repo = sp.GetRequiredService<TrackingRepository>();
                    if (int.TryParse(repo.GetSetting("away_threshold_minutes"), out var m) && m > 0)
                        opt.AwayThreshold = TimeSpan.FromMinutes(m);
                    return opt;
                });
                services.AddSingleton<AppLauncher>();
                // 采集服务既作为后台托管服务,又作为实时用量提供者(同一实例)
                services.AddSingleton<TrackingService>();
                services.AddSingleton<ILiveUsageProvider>(sp => sp.GetRequiredService<TrackingService>());
                services.AddHostedService(sp => sp.GetRequiredService<TrackingService>());

                // 展示:视图模型 + 主窗口
                services.AddSingleton<HotKeyController>();
                services.AddSingleton<MainViewModel>();
                services.AddSingleton<MainWindow>();
            })
            .Build();

        await _host.StartAsync();

        // 启用数据库图标缓存(重启/跨机导入后仍能显示图标)。
        IconLoader.Initialize(_host.Services.GetRequiredService<TrackingRepository>());

        // 若本版本已开启开机自启,刷新注册表为当前真实路径(自愈安装位置变化/旧路径残留)。
        try { AutoStartManager.RefreshIfEnabled(); } catch { /* 忽略 */ }

        _tray = new TrayIcon(ShowMainWindow, ExitApp, AppIconFactory.CreateTrayIcon());

        _window = _host.Services.GetRequiredService<MainWindow>();
        _window.Icon = AppIconFactory.CreateImageSource();
        _window.Closing += OnMainWindowClosing;

        // 绑定全局显示/隐藏热键(需窗口 HWND;EnsureHandle 即使未 Show 也能创建句柄)。
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(_window).EnsureHandle();
            _host.Services.GetRequiredService<HotKeyController>().Attach(hwnd, ToggleMainWindow);
        }
        catch { /* 热键注册失败不影响主功能 */ }

        // 开机自启(带 --minimized)时静默驻留托盘,不弹主窗口;手动启动则正常显示。
        var startMinimized = false;
        foreach (var a in e.Args)
            if (string.Equals(a, AutoStartManager.MinimizedArg, StringComparison.OrdinalIgnoreCase))
                startMinimized = true;
        if (!startMinimized)
            _window.Show();
    }

    private void ShowMainWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>全局热键回调:主窗口在前台则隐藏到托盘(不留任务栏),否则拉到前台。</summary>
    private void ToggleMainWindow()
    {
        if (_window is null) return;

        var handle = new System.Windows.Interop.WindowInteropHelper(_window).Handle;
        var isForeground = _window.IsVisible
            && _window.WindowState != WindowState.Minimized
            && GetForegroundWindow() == handle;

        if (isForeground)
            _window.Hide();
        else
            ShowMainWindow();
    }

    /// <summary>关闭主窗口:按配置决定隐藏到托盘还是直接退出。</summary>
    private void OnMainWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting) return;

        var closeToTray = true; // 默认最小化到托盘
        var repo = _host?.Services.GetService<TrackingRepository>();
        if (repo is not null)
            closeToTray = (repo.GetSetting("close_to_tray") ?? "1") != "0";

        if (closeToTray)
        {
            e.Cancel = true;
            _window?.Hide();
        }
        else
        {
            ExitApp();
        }
    }

    private void ExitApp()
    {
        _exiting = true;
        _tray?.Dispose();
        Shutdown();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        try { _host?.Services.GetService<HotKeyController>()?.Dispose(); } catch { /* 忽略 */ }
        _tray?.Dispose();
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { /* 未持有则忽略 */ }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }
}

