$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $repo "src\TimeLedger.App\bin\Debug\net8.0-windows"
Add-Type -Path (Join-Path $bin "Microsoft.Data.Sqlite.dll")
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.core.dll"))) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.provider.e_sqlite3.dll"))) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.batteries_v2.dll"))) | Out-Null
[SQLitePCL.Batteries_V2]::Init()
$db = "$env:LOCALAPPDATA\TimeLedger\time-ledger.db"
"DB 文件大小: {0:N2} MB" -f ((Get-Item $db).Length / 1MB)
$c = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
$c.Open()
function Q($sql) { $cmd=$c.CreateCommand(); $cmd.CommandText=$sql; $r=$cmd.ExecuteReader();
  $cols=@(); for($i=0;$i -lt $r.FieldCount;$i++){$cols+=$r.GetName($i)}
  while($r.Read()){ $o=[ordered]@{}; for($i=0;$i -lt $r.FieldCount;$i++){$o[$cols[$i]]=$r.GetValue($i)}; [pscustomobject]$o }
  $r.Close() }

"`n总段数:"; Q "SELECT COUNT(*) AS total FROM usage_segment;" | Format-Table -AutoSize
"`n最近 7 天每天新增段数(按本地日期,end_ts):"
Q @"
SELECT date(end_ts,'unixepoch','localtime') AS d, COUNT(*) AS segs,
       SUM(CASE WHEN fg_seconds>0 AND bg_seconds=0 THEN 1 ELSE 0 END) AS pure_fg,
       SUM(CASE WHEN bg_seconds>0 AND fg_seconds=0 THEN 1 ELSE 0 END) AS pure_bg,
       SUM(CASE WHEN fg_seconds>0 AND bg_seconds>0 THEN 1 ELSE 0 END) AS mixed
FROM usage_segment GROUP BY d ORDER BY d DESC LIMIT 7
"@ | Format-Table -AutoSize
$c.Close()
