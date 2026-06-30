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

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 关闭主窗口不退出程序;退出由托盘菜单显式触发。
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                // Core:数据库 + 仓储
                services.AddSingleton<Database>(_ =>
                {
                    var db = new Database();
                    db.Initialize();
                    return db;
                });
                services.AddSingleton<TrackingRepository>();
                services.AddSingleton<IUsageQuery, UsageQuery>();

                // 本次运行上下文(采集与展示共享)
                services.AddSingleton<RunContext>();

                // Tracker:采集服务 + 启动器
                services.AddSingleton<TrackingOptions>();
                services.AddSingleton<AppLauncher>();
                // 采集服务既作为后台托管服务,又作为实时用量提供者(同一实例)
                services.AddSingleton<TrackingService>();
                services.AddSingleton<ILiveUsageProvider>(sp => sp.GetRequiredService<TrackingService>());
                services.AddHostedService(sp => sp.GetRequiredService<TrackingService>());

                // 展示:视图模型 + 主窗口
                services.AddSingleton<MainViewModel>();
                services.AddSingleton<MainWindow>();
            })
            .Build();

        await _host.StartAsync();

        _tray = new TrayIcon(ShowMainWindow, ExitApp, AppIconFactory.CreateTrayIcon());

        _window = _host.Services.GetRequiredService<MainWindow>();
        _window.Icon = AppIconFactory.CreateImageSource();
        _window.Closing += OnMainWindowClosing;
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

    /// <summary>关闭主窗口:隐藏到托盘而非退出。</summary>
    private void OnMainWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true;
        _window?.Hide();
    }

    private void ExitApp()
    {
        _exiting = true;
        _tray?.Dispose();
        Shutdown();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        base.OnExit(e);
    }
}

