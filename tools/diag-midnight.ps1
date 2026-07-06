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

"=== 跨本地零点的段(start 日 != end 日):不该存在,若有则午夜断段失败 ==="
Q @"
SELECT a.display_name app,
       datetime(s.start_ts,'unixepoch','localtime') start_local,
       datetime(s.end_ts,'unixepoch','localtime') end_local, s.fg_seconds fg, s.bg_seconds bg
FROM usage_segment s JOIN executable e ON e.id=s.executable_id JOIN app a ON a.id=e.app_id
WHERE date(s.start_ts,'unixepoch','localtime') <> date(s.end_ts,'unixepoch','localtime')
ORDER BY s.start_ts DESC LIMIT 30
"@ | Format-Table -AutoSize

"`n=== 全库 end_ts 落在 23:30-00:30 的段(看有无临近午夜的使用) ==="
Q @"
SELECT COUNT(*) cnt FROM usage_segment s
WHERE strftime('%H:%M',s.end_ts,'unixepoch','localtime') BETWEEN '23:30' AND '23:59'
   OR strftime('%H:%M',s.end_ts,'unixepoch','localtime') BETWEEN '00:00' AND '00:30'
"@ | Format-Table -AutoSize

"`n=== 段的本地时刻分布(最早/最晚 start 时刻) ==="
Q @"
SELECT MIN(strftime('%H:%M',start_ts,'unixepoch','localtime')) earliest_start,
       MAX(strftime('%H:%M',start_ts,'unixepoch','localtime')) latest_start,
       MIN(date(start_ts,'unixepoch','localtime')) first_day,
       MAX(date(start_ts,'unixepoch','localtime')) last_day,
       COUNT(*) total
FROM usage_segment
"@ | Format-Table -AutoSize
$c.Close()
