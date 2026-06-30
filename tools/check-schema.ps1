# 校验分段模型 schema:usage_stat 应为 view,usage_segment 应存在。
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
$cmd.CommandText = "SELECT type, name FROM sqlite_master WHERE name IN ('usage_stat','usage_segment','usage_session') ORDER BY name;"
$r = $cmd.ExecuteReader()
"== schema 对象 =="
while ($r.Read()) { "{0,-7} {1}" -f $r.GetString(0), $r.GetString(1) }
$r.Close()

$cmd2 = $c.CreateCommand()
$cmd2.CommandText = "SELECT COUNT(*) FROM usage_segment;"
"== usage_segment 行数: " + $cmd2.ExecuteScalar()
$c.Close()
