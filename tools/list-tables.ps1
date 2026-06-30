$bin = "src\TimeLedger.App\bin\Debug\net8.0-windows"
Add-Type -Path "$bin\Microsoft.Data.Sqlite.dll"
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.core.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.provider.e_sqlite3.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.batteries_v2.dll")) | Out-Null
[SQLitePCL.Batteries_V2]::Init()
$db = "$env:LOCALAPPDATA\TimeLedger\time-ledger.db"
"DB path: $db"; "Exists: $(Test-Path $db)"
$c = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
$c.Open()
$cmd = $c.CreateCommand()
$cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;"
$r = $cmd.ExecuteReader()
"Tables:"
while ($r.Read()) { "  - " + $r.GetString(0) }
$c.Close()
