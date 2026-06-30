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
$cmd.CommandText = "SELECT exe_name, COALESCE(exe_path,'<NULL>') FROM executable ORDER BY last_seen DESC LIMIT 15;"
$r = $cmd.ExecuteReader()
while ($r.Read()) { "{0,-28} {1}" -f $r.GetString(0), $r.GetString(1) }
$c.Close()
