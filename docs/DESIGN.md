# Time Ledger 设计方案

> 一个常驻 Windows 的「程序使用时长账本」:自动统计某个程序(如游戏)在前台被使用了多久,
> 分别记录 **运行时间 / 空闲时间 / 总时间**,并支持把多个可执行文件合并为一个逻辑应用、手动改名。

---

## 1. 需求总结

| 维度 | 决策 |
| --- | --- |
| 平台 / 技术栈 | Windows,C# / .NET 8,WPF + 系统托盘(NotifyIcon) |
| 统计粒度 | 按进程(可执行文件);需支持「多 exe 合并为一个应用」「手动改名」 |
| 时长口径 | 运行时间、空闲时间、总时间分别统计 |
| 空闲判定 | 键鼠无操作 **15 分钟** 视为离开(空闲) |
| 持久化 | SQLite 本地数据库 |
| 展示 | 系统托盘 + 简单窗口(今日 / 本周时长排行) |
| 架构 | **采集(写)** 与 **展示(读)** 两个独立模块,通过 Core + SQLite 解耦 |

---

## 2. 核心概念与时长定义

为避免歧义,先明确三种时长的口径。计时只在「目标程序处于**前台活动窗口**」时进行:

```
某段前台会话(start ─ end)
├── 总时间 (Total)   = end - start            // 该程序在前台的墙钟时长
├── 运行时间 (Active) = 用户有键鼠输入的部分     // 真正在用
└── 空闲时间 (Idle)   = 无操作 ≥15min 的部分     // 人离开了但程序还在前台
约束:Total = Active + Idle
```

- **运行时间(Active)**:前台期间,键鼠在「最近 15 分钟内有过输入」的时段。
- **空闲时间(Idle)**:前台期间,键鼠连续无操作达到 15 分钟后,持续累计的离开时段。
- **总时间(Total)**:前台墙钟时间 = 运行 + 空闲。
- 程序**最小化 / 切到后台**时,不计入任何时长(只统计「在用」,不统计「在跑」)。

> 关于 15 分钟的「回溯」:当无操作时长跨过 15 分钟阈值的一刻,此前被暂记为 Active 的
> 15 分钟需一次性回拨为 Idle(见 §5.3 状态机)。

---

## 3. 总体架构

两个逻辑模块独立设计,共享 `Core`(数据模型 + 仓储 + SQLite),互不直接依赖:

```
┌─────────────────────────────────────────────────────────┐
│                     TimeLedger.App (托盘宿主进程)          │
│                                                          │
│  ┌────────────────────┐      ┌────────────────────────┐  │
│  │   采集模块 Tracker   │      │     展示模块 Viewer      │  │
│  │  (后台服务/写)       │      │   (WPF UI + 托盘 / 读)   │  │
│  │  · 前台窗口监听       │      │   · 今日/本周排行         │  │
│  │  · 进程指纹识别       │      │   · 应用合并 / 改名       │  │
│  │  · 空闲检测计时       │      │   · 导出(后续)          │  │
│  └─────────┬──────────┘      └───────────┬────────────┘  │
│            │ 写                            │ 读           │
│            ▼                               ▼             │
│  ┌─────────────────────────────────────────────────────┐ │
│  │          TimeLedger.Core(模型 / 仓储 / 迁移)          │ │
│  └──────────────────────────┬──────────────────────────┘ │
└─────────────────────────────┼────────────────────────────┘
                              ▼
                     SQLite (time-ledger.db)
```

- **默认形态**:单进程托盘程序,内部托管一个后台 Tracker(`IHostedService`)。开机自启、常驻。
- **解耦原则**:采集与展示之间**不直接调用**,只通过 `Core` 的仓储接口和数据库交互;
  日后若想把 Tracker 拆成独立 Windows 服务(`win-svc`),展示端无需改动。

---

## 4. 采集模块(Tracker)设计

### 4.1 前台窗口监听

两种机制结合,兼顾实时与可靠:

1. **事件驱动(主)**:`SetWinEventHook(EVENT_SYSTEM_FOREGROUND)`,前台窗口切换时立刻回调。
2. **定时心跳(辅)**:每 1~5s 一次 tick,用于累计时长、检测空闲、兜底漏掉的切换。

涉及 Win32 API:
- `GetForegroundWindow()` → 当前前台窗口句柄
- `GetWindowThreadProcessId(hwnd, out pid)` → 该窗口所属进程 PID
- `GetWindowText()` → 窗口标题(用于显示,可选记录)
- `QueryFullProcessImageName()` → 进程可执行文件完整路径

### 4.2 进程指纹识别

拿到 PID 后采集进程信息,生成**指纹**用于稳定识别同一程序(应对路径变化):

- `exe_name`:可执行文件名,如 `game.exe`
- `exe_path`:完整路径(可能因换目录而变)
- `file_description` / `company` / `product_name`:取自文件版本信息(`FileVersionInfo`),
  这是区分「同名不同程序」「换目录同程序」的关键。
- `fingerprint`:归一化键,优先级
  `company + product_name` → 退化到 `exe_name + file_description` → 再退化到 `exe_path`。

> 设计要点:**采集端只负责把「可执行文件指纹」落库**,不做语义归并;
> 「哪些指纹算同一个应用」「叫什么名字」交给展示端由用户决定(§6)。

### 4.3 空闲检测与计时状态机

空闲通过 `GetLastInputInfo()` 获取「系统最后一次键鼠输入的时刻」,
`idle = now - lastInput`。阈值 `IDLE_THRESHOLD = 15min`。

每个 tick 的处理逻辑(当前有前台目标会话时):

```
elapsed = now - lastTick
idle    = now - lastInputTime

if idle < 15min:
    state = ACTIVE
    active_seconds += elapsed
else:
    if 上一刻 state == ACTIVE:       # 刚跨过阈值 → 回溯
        active_seconds -= 15min      # 把误记为 active 的 15min
        idle_seconds   += 15min      # 回拨为 idle
    state = IDLE
    idle_seconds += elapsed
```

会话切换 / 锁屏 / 睡眠唤醒等边界:
- **前台切换**:关闭旧会话(写 end_ts),开新会话。
- **锁屏 / 屏保**(`SessionSwitch` WTS 事件):立即结束当前会话,不计锁屏期间时间。
- **系统睡眠 / 休眠**(`PowerModeChanged`):结束当前会话,避免把睡眠时间算进去。

### 4.4 写入策略

- 内存中维护「当前活动会话」,每累计 N 秒(如 30s)或会话结束时 flush 到 SQLite,
  降低写频又保证崩溃最多丢 N 秒。
- 启动时若发现「未正常结束的会话」(无 end_ts),按最后写入时间补一个结束点。

### 4.5 采集范围：要统计哪些程序

只统计**前台活动窗口**对应的程序（不统计纯后台/挂机进程）。是否记录某个前台程序，
由下面的**三级过滤管线**决定：

```
前台程序(拿到指纹)
   │
   ▼ ① 内置系统忽略表？ ─是─> 丢弃（不建应用、不计时）
   │否
   ▼ ② 是 time-ledger 自身？ ─是─> 丢弃
   │否
   ▼ 登记/查找对应 app（首次出现则自动新建）
   │
   ▼ ③ 根据【全局采集模式 + app.track_mode】决定是否计时
```

**全局采集模式（可切换）**：

| 模式 | 含义 | 计时条件 |
| --- | --- | --- |
| `AUTO`（默认） | 全量自动统计 + 黑名单排除 | `track_mode != NEVER` |
| `WHITELIST` | 只统计白名单 | `track_mode == ALWAYS` |

**黑白名单统一为每个应用一个 `track_mode` 字段**（避免开两张表）：

- `DEFAULT`：跟随全局模式（AUTO 下计时，WHITELIST 下不计）。
- `ALWAYS`：白名单，任何模式下都计时。
- `NEVER`：黑名单，任何模式下都不计时（如某些不想统计的程序）。

> 这样一个字段 + 一个全局模式就同时表达了「全量+黑名单」与「白名单」两种策略，
> 用户在 UI 里右键某应用即可“加入黑名单 / 加入白名单 / 跟随默认”。

**内置系统忽略表（①）**：默认排除 `explorer.exe`、`SearchHost`、`StartMenuExperienceHost`、
`ShellExperienceHost`、`LockApp`、`ApplicationFrameHost`、空桌面等系统壳进程，以及自身；
该表可在设置里查看/调整。被忽略的程序**不会生成 app 记录**。

> WHITELIST 模式下，未命中白名单的前台程序仍会**被发现并登记 app（供后续勾选），但不写 usage_session**。

### 4.6 启动器模式（从 time-ledger 内启动并跟踪）

提供第三种「主动跟踪」入口：用户在 time-ledger 里挑选一个程序（或预存的启动项）直接启动，
该程序被**自动加入白名单并立即开始统计**。适合「我就是要专门记录这个游戏」的场景。

**交互流程**：

```
用户在 UI 点「启动并跟踪」选择 game.exe
   │
   ▼ ① Process.Start(path, args) 启动目标
   ▼ ② 解析其进程指纹 → 登记/查找 app
   ▼ ③ 自动置 app.track_mode = ALWAYS（加入白名单）
   ▼ ④ 记录 launch_entry（下次可一键再启动）
   ▼ ⑤ 采集端照常按前台 + 空闲规则计时
```

**与前台检测的关系（关键设计)**：

- 启动器只是「**注册白名单 + 拉起进程**」的便捷入口，**计时仍走统一的前台/空闲管线**
  （§2、§4.3），不另搞一套计时逻辑——保证三种时长口径一致。
- 因为已知启动进程的 PID，可顺带记录其**进程树**(子进程)的指纹，
  解决「launcher.exe 拉起真正的 game.exe」时识别更准（子进程指纹自动归并到同一 app）。
- 即使该程序此刻不在前台，也不会凭空计时；只有它成为前台活动窗口时才累计。

**启动项持久化**：用 `launch_entry` 保存常用启动目标(路径、参数、工作目录、显示名)，
UI 里形成一个「我的程序」快捷启动列表，一键启动并跟踪。

### 4.7 写入策略补充

- 启动器拉起的进程,采集端可在其退出（监听 `Process.Exited`)时立即结算并关闭会话,
  比纯轮询更精确。

## 5. 数据模型(SQLite)

设计核心:**会话只挂到「可执行文件指纹」,而「逻辑应用」是其上的分组/改名层**。
这样「合并」= 把指纹重新指向另一个应用;「改名」= 改应用名;历史会话无需迁移。

```sql
-- 逻辑应用:用户可改名、可作为多个 exe 的合并目标
CREATE TABLE app (
    id           INTEGER PRIMARY KEY,
    display_name TEXT    NOT NULL,         -- 用户可手动修改
    track_mode   TEXT    NOT NULL DEFAULT 'DEFAULT', -- DEFAULT | ALWAYS(白名单) | NEVER(黑名单)
    is_hidden    INTEGER NOT NULL DEFAULT 0,
    created_at   INTEGER NOT NULL
);

-- 全局设置（键值）：采集模式、空闲阈值、是否记录窗口标题等
CREATE TABLE setting (
    key   TEXT PRIMARY KEY,   -- 如 'collection_mode'∈{AUTO,WHITELIST}, 'idle_threshold_sec'
    value TEXT NOT NULL
);

-- 启动项：启动器模式下保存的常用启动目标（“我的程序”快捷列表）
CREATE TABLE launch_entry (
    id           INTEGER PRIMARY KEY,
    app_id       INTEGER REFERENCES app(id),  -- 启动后绑定到的逻辑应用（可后补）
    display_name TEXT    NOT NULL,
    exe_path     TEXT    NOT NULL,
    arguments    TEXT,
    working_dir  TEXT,
    created_at   INTEGER NOT NULL,
    last_used    INTEGER
);

-- 可执行文件指纹:采集端自动发现;app_id 指向所属逻辑应用
CREATE TABLE executable (
    id               INTEGER PRIMARY KEY,
    app_id           INTEGER NOT NULL REFERENCES app(id),
    fingerprint      TEXT    NOT NULL UNIQUE,   -- 归一化识别键
    exe_name         TEXT    NOT NULL,
    exe_path         TEXT,
    file_description TEXT,
    company          TEXT,
    product_name     TEXT,
    first_seen       INTEGER NOT NULL,
    last_seen        INTEGER NOT NULL
);

-- 使用会话:一次连续的前台使用区间
CREATE TABLE usage_session (
    id             INTEGER PRIMARY KEY,
    executable_id  INTEGER NOT NULL REFERENCES executable(id),
    window_title   TEXT,
    start_ts       INTEGER NOT NULL,           -- Unix 秒
    end_ts         INTEGER,                    -- 进行中为 NULL
    active_seconds INTEGER NOT NULL DEFAULT 0, -- 运行时间
    idle_seconds   INTEGER NOT NULL DEFAULT 0  -- 空闲时间
    -- total = active + idle
);
CREATE INDEX idx_session_start ON usage_session(start_ts);
CREATE INDEX idx_session_exe   ON usage_session(executable_id);

-- 可选:按天聚合,加速排行查询(由展示端或定时任务维护)
CREATE TABLE daily_rollup (
    day            TEXT    NOT NULL,           -- 'yyyy-MM-dd'(本地时区)
    app_id         INTEGER NOT NULL,
    total_seconds  INTEGER NOT NULL,
    active_seconds INTEGER NOT NULL,
    idle_seconds   INTEGER NOT NULL,
    PRIMARY KEY (day, app_id)
);
```

新指纹首次出现时,采集端自动 **新建一个 app + 一条 executable**(默认一对一),
后续由用户在 UI 里合并 / 改名。

---

## 6. 应用识别:合并与改名(核心需求)

> 场景:`game.exe` 文件名可能与别的程序撞名;游戏更新后换了安装目录;
> 同一游戏有 `launcher.exe` 和 `game.exe` 想算同一个应用。

- **改名**:`UPDATE app SET display_name = ? WHERE id = ?`,只改逻辑应用名,不动历史。
- **合并**:把若干 `executable.app_id` 重新指向目标 app,再删除被合并的空 app:
  ```sql
  UPDATE executable SET app_id = :target WHERE app_id IN (:sources);
  DELETE FROM app WHERE id IN (:sources) AND NOT EXISTS (
      SELECT 1 FROM executable WHERE app_id = app.id);
  ```
  因为 `usage_session` 只引用 `executable`,合并后所有历史时长自动归并到目标应用,**零数据迁移**。
- **拆分**:把某个 executable 的 app_id 指回一个新建 app 即可。
- （可选)**自动建议**:UI 中对 `company / product_name` 相同的指纹给出「建议合并」。

---

## 7. 展示模块(Viewer)设计

只读 `Core` 仓储,不与采集端直接通信。

### 7.1 系统托盘(NotifyIcon)
- 常驻托盘图标,悬停 Tooltip 显示「今日 Top1 用时」。
- 右键菜单:打开主窗口 / 暂停统计 / 开机自启开关 / 退出。
- 关闭主窗口 = 最小化到托盘,采集继续。

### 7.2 主窗口(WPF)
- **排行视图**:今日 / 本周 / 自定义区间,按应用聚合,列出
  `应用名 | 总时间 | 运行时间 | 空闲时间`,默认按总时间倒序。
- **应用管理**:改名、合并、隐藏、查看该应用包含哪些 exe 指纹。
- **(后续)趋势图 / 饼图、CSV 导出**。

### 7.3 典型聚合查询(今日排行)
```sql
SELECT a.display_name,
       SUM(s.active_seconds + s.idle_seconds) AS total,
       SUM(s.active_seconds)                  AS active,
       SUM(s.idle_seconds)                    AS idle
FROM   usage_session s
JOIN   executable e ON e.id = s.executable_id
JOIN   app        a ON a.id = e.app_id
WHERE  s.start_ts >= :todayStart AND s.start_ts < :tomorrowStart
GROUP  BY a.id
ORDER  BY total DESC;
```

### 7.4 渲染层独立可扩展

渲染（可视化）是展示模块里一个**独立、可渐进演进**的子层，只依赖 `Core` 的只读查询接口，
与采集端零耦合。数据流：

```
Core.IUsageQuery ──> ViewModel(聚合/换算) ──> 多种渲染器
                                              ├─ 表格（今日/本周排行）
                                              ├─ 柱状图（每日趋势）
                                              ├─ 饼图（各应用占比）
                                              └─ 热力/时间轴（何时在用）
```

- **查询抽象**：`IUsageQuery` 提供「按区间按应用聚合」「按天分桶」「指定应用明细」等方法，
  渲染器只消费结果集，不写 SQL。
- **渲染选型**：优先用 WPF 原生 / `LiveCharts2` 等图表库；若后续想要更丰富的交互图表，
  可嵌入 `WebView2` 用 Web 图表栈（ECharts/D3）渲染，同样只读同一查询接口。
- **多维度查看**：时间范围（今日/本周/本月/自定义）× 度量（总/运行/空闲）×
  粒度（按应用 / 按 exe / 按窗口标题）。
- **独立部署可能**：因为只读 DB，渲染层日后可独立成一个查看器进程，甚至本地小网页，不影响采集。

---

## 8. 部署与运行
### 8.1 SQLite 是否随程序打包？——是，免安装

采用 `Microsoft.Data.Sqlite`，**SQLite 引擎本身（原生 `e_sqlite3`）以 NuGet 包形式静态随程序打包**，
用户机器无需预装任何 SQLite：

- `Microsoft.Data.Sqlite`（托管层）→ `SQLitePCLRaw.bundle_e_sqlite3`（自带原生 dll）。
- 推荐发布为**自包含单文件**，把 .NET 运行时 + SQLite 原生库全部塞进一个 exe：
  ```bash
  dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
  ```
  交付物 = 一个 exe + 运行时生成的 `time-ledger.db`，绿色免安装。
- 不推荐依赖系统自带的 `winsqlite3.dll`（跨版本不可控）。

> 注意：**数据库文件不是打包进 exe**，而是首次运行时由代码在 `%LOCALAPPDATA%\TimeLedger\` 自动
> 创建并跑迁移建表，这样升级程序不会覆盖历史数据。

### 8.2 运行
- **开机自启**:注册表 `HKCU\...\Run` 或「启动」文件夹快捷方式(可在 UI 开关)。
- **单实例**:用 `Mutex` 保证只有一个采集进程,避免重复计时。
- **数据位置**:`%LOCALAPPDATA%\TimeLedger\time-ledger.db`。
- **资源占用**:事件驱动 + 低频心跳,CPU/内存极低;SQLite 单文件、WAL 模式。

---

## 9. 工程结构

```
time-ledger/
├─ TimeLedger.sln
├─ docs/
│  └─ DESIGN.md
└─ src/
   ├─ TimeLedger.Core/        # 模型、仓储接口与实现、SQLite 迁移、聚合查询
   │  ├─ Models/ (App, Executable, UsageSession)
   │  ├─ Data/   (DbContext / Repositories / Migrations)
   │  └─ Time/   (时长聚合服务)
   ├─ TimeLedger.Tracker/     # 采集:WinEventHook、空闲检测、计时状态机、写入
   │  ├─ Native/ (Win32 P/Invoke)
   │  └─ TrackingService (IHostedService)
   └─ TimeLedger.App/         # WPF 托盘宿主 + 展示界面
      ├─ Tray/  (NotifyIcon)
      └─ Views/ (排行、应用管理)
```

建议依赖:`Microsoft.Data.Sqlite`(或 EF Core + SQLite)、`Microsoft.Extensions.Hosting`、
`H.NotifyIcon.Wpf`(托盘)、`CommunityToolkit.Mvvm`(MVVM)。

---

## 10. 迭代计划

| 阶段 | 目标 |
| --- | --- |
| M1 采集闭环 | WinEventHook 监听 + 空闲检测 + 写 SQLite,跑通三种时长 |
| M2 基础展示 | 托盘 + 主窗口今日/本周排行(只读查询) |
| M3 应用管理 | 改名、合并、拆分、隐藏 |
| M4 体验完善 | 开机自启、日聚合加速、锁屏/睡眠边界、暂停统计 |
| M5 进阶(可选) | 趋势图/饼图、CSV 导出、自动合并建议 |

---

## 11. 边界与风险

- **权限**:读取以管理员身份运行的进程路径可能受限;UI 端按需提示「以管理员运行可识别更多程序」。
- **全屏独占游戏**:个别全屏游戏的前台/标题获取可能异常,以进程 PID 为准更稳。
- **多显示器 / 多窗口**:只认「系统前台活动窗口」,符合「我在用哪个」的直觉。
- **时区**:存储用 Unix UTC 秒,聚合按本地时区切「天/周」,避免跨时区错算。
- **隐私**:数据全部本地,不上传。窗口标题可能含敏感信息,提供「不记录标题」选项。

---

## 12. 使用分段模型(方案 B,当前实现)

> 取代早期「单计数器」(`usage_stat` 每 `(exe, run)` 一行只增不分布)的存储方式。
> 目标:把「一个总时长」拆成**一段段使用时段**,支撑「单应用按天」「按日期看时间轴」「导入/导出/合并」。

### 12.1 段(Segment)定义与断段规则

以**分钟**为原子单位:某分钟内有任意使用(前台或后台)= 该分钟「活跃」。

- 维护「上一个活跃分钟」`lastActiveMinute`。
- **连续活跃分钟合并成一段**;只要中间夹了 **≥1 个完全空闲的分钟**(前后台都没用),就断成两段。
  - 判据:`当前分钟 - lastActiveMinute > 60秒` → 断段。
- 跨本地零点也强制断段(保证按天归属干净)。

**例子**(同一程序):

| 使用情况 | 段数 | 说明 |
| --- | --- | --- |
| 01:00~03:00 连续 | 1 段 | 无空闲分钟 |
| 01:00~03:00 + 04:00~04:30(中间空 1h) | 2 段 | 03:00~04:00 大量空闲分钟 → 断 |
| 05:05~05:07 用→退,05:08 立即重开 | 1 段 | 分钟 05/06/07/08 连续活跃,无空闲分钟 |
| 07 退,08 整分钟没开,09 再开 | 2 段 | 分钟 08 完全空闲 → 断 |

### 12.2 单分钟段不入库

一个段关闭时,若它**只覆盖一个分钟桶**(`floor(start/60) == floor(lastActiveMinute/60)`,
等价 `end - start ≤ 60`)→ **丢弃,不写库**。用于过滤「01:01 打开、01:01 又退出」这类瞬时噪声。

- 打开中的段**先不判定**,只在「关闭」那一刻检查;打开中的单分钟段暂存内存、不落库。
- 一旦跨了分钟(首次 flush 写盘),就最多丢一个 flush 周期(~3 秒)。

### 12.3 表结构

```sql
-- 事实源:一段连续使用一行,不可变。usage_stat 由它派生(视图)。
CREATE TABLE usage_segment (
    id            INTEGER PRIMARY KEY,
    uuid          TEXT    NOT NULL UNIQUE,   -- 全局唯一(导入/合并去重)
    executable_id INTEGER NOT NULL REFERENCES executable(id),
    run_start     INTEGER NOT NULL,          -- 哪一次采集运行
    start_ts      INTEGER NOT NULL,          -- 段起始 UTC 秒(对齐到分钟)
    end_ts        INTEGER NOT NULL,          -- 段结束 = 最后活跃分钟 + 60
    fg_seconds    INTEGER NOT NULL DEFAULT 0,-- 段内前台秒(精确)
    bg_seconds    INTEGER NOT NULL DEFAULT 0,-- 段内后台秒(精确)
    device_id     TEXT    NOT NULL DEFAULT '',-- 来源设备(溯源/泳道)
    synthetic     INTEGER NOT NULL DEFAULT 0  -- 1 = 近似生成
);
CREATE INDEX idx_segment_exe_start ON usage_segment(executable_id, start_ts);
CREATE INDEX idx_segment_start     ON usage_segment(start_ts);

-- 兼容层:把段聚合回旧的 (exe, run) 计数,现有「关注/实时累计」查询零改动。
CREATE VIEW usage_stat AS
SELECT executable_id, run_start,
       SUM(fg_seconds) AS foreground_seconds,
       SUM(bg_seconds) AS background_seconds,
       MAX(end_ts)     AS updated_at
FROM   usage_segment
GROUP  BY executable_id, run_start;
```

> `usage_stat` 改为**视图**是关键设计:读侧(关注页累计、实时页、详情、排行)的 SQL 全部不变,
> 只把写侧从「累加计数行」换成「UPSERT 打开中的段」。

### 12.4 采集端段状态机

只对**关注(`track_mode = ALWAYS`)**的应用产段(与「关注=落盘」一致)。每个可执行文件维护一个
「打开中的段」`OpenSegment{ exeId, startTs, lastActiveMinute, fg, bg, runStart, uuid, dbId }`:

```
每拍(~1s,已知本应用本拍的 fg/bg 秒):
  curMin = floor(now/60)*60
  seg = open[exeId]
  if seg == null:            open[exeId] = new Seg(start=curMin, lastMin=curMin)
  elif curMin - seg.lastMin > 60 或 跨本地零点:
                             Close(seg); open[exeId] = new Seg(start=curMin, ...)
  seg.lastMin = curMin; seg.end = curMin+60; seg += 本拍秒

每拍末:对所有 open 段,若 curMin - seg.lastMin > 60(空闲≥1分钟,含进程退出)→ Close 并移除
flush(每 3s / 退出 force):UPSERT「跨了分钟」的 open 段(INSERT 取 id,后续 UPDATE end/秒数)
Close(seg):若仍是单分钟 → 丢弃;否则最终 UPSERT
```

- **显示(实时/关注页)**:仍走内存秒级累加器,**每秒跳**,不受分钟段影响。
- **存储**:分钟段,3 秒落库,秒数精确、分段边界对齐分钟。
- 两者差异 ≤ 一个 flush 周期(~3 秒)+ 单分钟丢弃的几秒,可接受。

### 12.5 视图与查询

- **单应用按天**:`usage_segment` 按本地日期分组求和(跨零点段已断开,直接归属)。
- **按日期时间轴**:取与当天 `[0:00,24:00)` 重叠的段,按 `start_ts` 排序画色带;多设备按 `device_id` 分泳道。
- **关注/实时累计**:经 `usage_stat` 视图照旧求和,显示侧再叠加内存秒级值。

### 12.6 导入 / 导出

把一台机器的数据导出成文件,在另一台上导入。**导入 = 纯追加数据,不做任何智能合并。**
唯一的身份对齐键是 `fingerprint`(即完整 exe 路径):**只有路径完全相同才视为同一个应用**,
其余一律作为新应用落库。不做公司名/产品名等启发式归并,不引入 app 跨机身份。

#### 12.6.1 对齐规则(只认路径)

| 对象 | 对齐键 | 命中 | 未命中 |
| --- | --- | --- | --- |
| executable | `fingerprint`(`p:<exe 路径>`) | 复用本机 executable(连同其 app) | 新建 app + executable(与采集端 auto-create 同款一对一) |
| segment | 全局 `uuid` | 已存在 → 跳过(幂等) | 插入,挂到上面对齐后的 executable |

- 路径相同 → 同一 executable → 数据并入同一应用。
- 路径不同(哪怕是同一个游戏装在不同盘)→ **就是两个独立应用**,各自计时,互不影响。这是用户明确要的口径。
- `app` 表**不需要**加 uuid;导入产生的新应用直接走本机自增 id 新建即可。

#### 12.6.2 导出格式(自描述 JSON)

`refId` 为文件内相对 id,仅用于串联 app↔executable↔segment 的引用,导入端重映射到自己的自增主键。

```jsonc
{
  "schema": 1,
  "exportedAt": 1730000000,
  "sourceDevice": "<device_id>",
  "apps":        [ { "refId": 1, "displayName": "…", "trackMode": "ALWAYS", "isHidden": 0, "createdAt": … } ],
  "executables": [ { "refId": 1, "appRef": 1, "fingerprint": "p:d:\\steam\\foo\\game.exe",
                     "exeName": "game.exe", "exePath": "…", "fileDescription": "…",
                     "company": "…", "productName": "…", "firstSeen": …, "lastSeen": … } ],
  "segments":    [ { "uuid": "…", "exeRef": 1, "runStart": …, "startTs": …, "endTs": …,
                     "fg": …, "bg": …, "deviceId": "<device_id>", "synthetic": 0 } ]
}
```

- 段用全局 `uuid`、executable 用 `fingerprint` 作自然键;app 只是随 executable 带出的分组信息。
- 可选:仅导某时间区间 / 某些 app。

#### 12.6.3 导入算法(单事务、幂等)

```
BEGIN TRANSACTION
for e in file.executables:
    local = find_executable_by_fingerprint(e.fingerprint)
    if local:                                   # 路径完全相同 → 同一应用
        exeMap[e.refId] = local.id
    else:                                        # 新程序 → 新建 app + executable
        app = insert_app(display_name = file.app_of(e).displayName, track_mode = …)
        exeMap[e.refId] = insert_executable(e.fingerprint, …, app_id = app.id)

for s in file.segments:
    INSERT INTO usage_segment(uuid, executable_id = exeMap[s.exeRef], run_start, start_ts, end_ts,
                              fg_seconds, bg_seconds, device_id = s.deviceId, synthetic)
    ON CONFLICT(uuid) DO NOTHING                 -- 段不可变,已存在直接跳过
COMMIT
```

- **幂等**:段全局 `uuid` + `DO NOTHING`,同一文件导两次结果不变,不会重复计时。
- `device_id` 原样保留 → `MergeOverlappingSegments` 按 device 分组,不会把两台机同一墙钟时刻的段错误合并;
  时间轴按 device_id 分泳道。
- 全程单事务:失败回滚,不留半份数据。

#### 12.6.4 UI 交互

- **导出**:菜单「导出数据…」→ 存 `.tljson`;可选「全部 / 时间区间」。
- **导入**:「导入数据…」→ 选文件 → 直接导入(无需人工映射对话框)→ 汇报
  「新增 X 段,跳过重复 Y 段,新建 Z 应用,并入现有 W 应用」。

#### 12.6.5 需要的 schema 改动

- 把 §12.3 的 `usage_segment` 表 + `usage_stat` 视图正式落到 `Database.cs` 的 `SchemaSql` 与迁移
  (当前代码仍是旧 `usage_stat` 计数表,与本节段模型不一致——导出/导入依赖段,需先补齐)。
- `app` 表**无需**改动。

### 12.7 容量

- 行数 = **段数**,与时长无关:2 小时连用 = 1 行。三四十个程序的写入只跟「同时在跑的数量」相关(通常 < 20),与登记总数、历史天数无关。
- 崩溃 / 断电:WAL 保证已落库部分不损坏,最多丢最后一个 flush 周期(~3 秒);正常退出 0 丢失。
```

