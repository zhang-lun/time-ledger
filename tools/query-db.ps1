$bin = "src\TimeLedger.App\bin\Debug\net8.0-windows"
Add-Type -Path "$bin\Microsoft.Data.Sqlite.dll"
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.core.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.provider.e_sqlite3.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.batteries_v2.dll")) | Out-Null
[SQLitePCL.Batteries_V2]::Init()
$db = "$env:LOCALAPPDATA\TimeLedger\time-ledger.db"
$c = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
$c.Open()
$cmd = $c.CreateCommand()
$cmd.CommandText = "SELECT a.display_name, COALESCE(SUM(u.foreground_seconds),0) fg, COALESCE(SUM(u.background_seconds),0) bg FROM app a LEFT JOIN executable e ON e.app_id=a.id LEFT JOIN usage_stat u ON u.executable_id=e.id GROUP BY a.id HAVING (fg+bg)>0 ORDER BY (fg+bg) DESC;"
$r = $cmd.ExecuteReader()
$any = $false
while ($r.Read()) { $any = $true; "{0,-30} 前台={1}s 后台={2}s" -f $r.GetString(0), $r.GetInt64(1), $r.GetInt64(2) }
if (-not $any) { "（无 usage_stat 记录）" }
$c.Close()
