$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $repo "src\TimeLedger.App\bin\Debug\net8.0-windows"
Add-Type -Path (Join-Path $bin "Microsoft.Data.Sqlite.dll")
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.core.dll"))) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.provider.e_sqlite3.dll"))) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.batteries_v2.dll"))) | Out-Null
[SQLitePCL.Batteries_V2]::Init()
$db = "$env:LOCALAPPDATA\TimeLedger\time-ledger.db"
$c = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
$c.Open()
function Q($sql) { $cmd=$c.CreateCommand(); $cmd.CommandText=$sql; $r=$cmd.ExecuteReader()
  $cols=@(); for($i=0;$i -lt $r.FieldCount;$i++){$cols+=$r.GetName($i)}
  while($r.Read()){ $o=[ordered]@{}; for($i=0;$i -lt $r.FieldCount;$i++){$o[$cols[$i]]=$r.GetValue($i)}; [pscustomobject]$o }
  $r.Close() }

"=== 每应用 每本地日 前台/后台(近4天,仅关注) ==="
Q @"
SELECT a.display_name AS app, date(s.start_ts,'unixepoch','localtime') AS d,
       SUM(s.fg_seconds) fg, SUM(s.bg_seconds) bg, COUNT(*) segs
FROM usage_segment s JOIN executable e ON e.id=s.executable_id JOIN app a ON a.id=e.app_id
WHERE a.track_mode='ALWAYS' AND s.start_ts >= strftime('%s','now','-4 days')
GROUP BY a.id, d ORDER BY d DESC, fg+bg DESC
"@ | Format-Table -AutoSize

"`n=== 跨/贴近零点的段(近4天,start 或 end 在 23:xx 或 00:xx) ==="
Q @"
SELECT a.display_name AS app,
       datetime(s.start_ts,'unixepoch','localtime') AS start_local,
       datetime(s.end_ts,'unixepoch','localtime')   AS end_local,
       s.fg_seconds fg, s.bg_seconds bg, s.run_start
FROM usage_segment s JOIN executable e ON e.id=s.executable_id JOIN app a ON a.id=e.app_id
WHERE a.track_mode='ALWAYS' AND s.start_ts >= strftime('%s','now','-4 days')
  AND ( strftime('%H',s.start_ts,'unixepoch','localtime') IN ('23','00')
     OR strftime('%H',s.end_ts,'unixepoch','localtime')   IN ('23','00') )
ORDER BY s.start_ts DESC
"@ | Format-Table -AutoSize

"`n=== 今日(本地)窗口 ==="
Q "SELECT strftime('%s',date('now','localtime'),'utc') AS today_from_utc, datetime('now','localtime') AS now_local;" | Format-Table -AutoSize
$c.Close()
