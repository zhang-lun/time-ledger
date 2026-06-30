# time-ledger

一个常驻 Windows 的「程序使用时长账本」:自动统计某个程序(如游戏)在前台被使用了多久,
分别记录 **运行时间 / 空闲时间 / 总时间**,支持把多个可执行文件合并为一个逻辑应用并手动改名。

- 技术栈:C# / .NET 8,WPF + 系统托盘
- 空闲判定:键鼠无操作 15 分钟视为离开
- 持久化:SQLite 本地数据库
- 架构:采集(写)与展示(读)两个独立模块,通过 Core + SQLite 解耦

详细设计见 [docs/DESIGN.md](docs/DESIGN.md)。

## 快速开始

```bash
# 克隆项目
git clone http://baihezhe.koreacentral.cloudapp.azure.com/toybox/time-ledger.git
```

```powershell
# 构建
dotnet build TimeLedger.sln

# 运行(托盘 + 主窗口)
dotnet run --project src/TimeLedger.App
```

数据库首次运行自动创建于 `%LOCALAPPDATA%\TimeLedger\time-ledger.db`。

## 项目结构

- `src/TimeLedger.Core` — 模型、SQLite 数据访问、读侧聚合查询(`IUsageQuery`)
- `src/TimeLedger.Tracker` — 采集:前台/进程指纹、空闲检测、计时状态机、启动器
- `src/TimeLedger.App` — WPF 展示(今日排行)+ DI Host 托管采集服务

## 许可证

Private
