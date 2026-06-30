$bin = "src\TimeLedger.App\bin\Debug\net8.0-windows"
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\Microsoft.Data.Sqlite.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.core.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.provider.e_sqlite3.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.batteries_v2.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\TimeLedger.Core.dll")) | Out-Null
[SQLitePCL.Batteries_V2]::Init()
try {
    $path = "$env:LOCALAPPDATA\TimeLedger\time-ledger.db"
    $db = [TimeLedger.Core.Data.Database]::new($path)
    $db.Initialize()
    "Initialize OK -> $($db.DbPath)"
} catch {
    "ERROR: $($_.Exception.GetType().FullName): $($_.Exception.Message)"
    if ($_.Exception.InnerException) { "INNER: $($_.Exception.InnerException.Message)" }
}
