# 查看 usage_segment 的实际时间(UTC 与本地),核对时间轴渲染。
$bin = "src\TimeLedger.App\bin\Debug\net8.0-windows"
Add-Type -Path "$bin\Microsoft.Data.Sqlite.dll"
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.core.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.provider.e_sqlite3.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.batteries_v2.dll")) | Out-Null
$nativeDir = (Resolve-Path "$bin\runtimes\win-x64\native").Path
$env:PATH = "$nativeDir;$env:PATH"
[SQLitePCL.Batteries_V2]::Init()
$db = "$env:LOCALAPPDATA\TimeLedger\time-ledger.db"
$c = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
$c.Open()
$cmd = $c.CreateCommand()
$cmd.CommandText = @"
SELECT s.id, s.executable_id, s.run_start, e.exe_name,
       datetime(s.start_ts,'unixepoch','localtime') AS start_local,
       datetime(s.end_ts,'unixepoch','localtime')   AS end_local,
       s.fg_seconds, s.bg_seconds
FROM usage_segment s JOIN executable e ON e.id=s.executable_id
ORDER BY s.start_ts;
"@
$r = $cmd.ExecuteReader()
"id  exe_id run_start   exe              start_local          end_local            fg  bg"
while ($r.Read()) {
    "{0,-3} {1,-6} {2,-11} {3,-15} {4}  {5}  {6,-4} {7}" -f $r.GetInt64(0), $r.GetInt64(1), $r.GetInt64(2), $r.GetString(3), $r.GetString(4), $r.GetString(5), $r.GetInt64(6), $r.GetInt64(7)
}
"---"
"机器本地时区偏移(分钟): " + ([System.TimeZoneInfo]::Local.BaseUtcOffset.TotalMinutes)
$c.Close()
