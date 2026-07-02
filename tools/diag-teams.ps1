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

function Q($sql) {
    $cmd = $c.CreateCommand(); $cmd.CommandText = $sql
    $r = $cmd.ExecuteReader()
    $cols = @(); for ($i=0; $i -lt $r.FieldCount; $i++){ $cols += $r.GetName($i) }
    while ($r.Read()) {
        $row = [ordered]@{}
        for ($i=0; $i -lt $r.FieldCount; $i++){ $row[$cols[$i]] = $r.GetValue($i) }
        [pscustomobject]$row
    }
    $r.Close()
}

"=== Teams app + executable ==="
Q @"
SELECT a.id AS app_id, a.display_name, a.track_mode, e.id AS exe_id, e.exe_path,
       datetime(e.first_seen,'unixepoch','localtime') AS first_seen,
       datetime(e.last_seen,'unixepoch','localtime')  AS last_seen
FROM app a JOIN executable e ON e.app_id=a.id
WHERE a.display_name LIKE '%eams%' OR e.exe_path LIKE '%teams%'
"@ | Format-Table -AutoSize -Wrap

"=== Teams 各 executable 最近 5 段 ==="
Q @"
SELECT e.id AS exe_id, s.run_start,
       datetime(s.start_ts,'unixepoch','localtime') AS start_local,
       datetime(s.end_ts,'unixepoch','localtime')   AS end_local,
       s.fg_seconds, s.bg_seconds
FROM usage_segment s JOIN executable e ON e.id=s.executable_id JOIN app a ON a.id=e.app_id
WHERE a.display_name LIKE '%eams%' OR e.exe_path LIKE '%teams%'
ORDER BY s.end_ts DESC LIMIT 5
"@ | Format-Table -AutoSize -Wrap

$c.Close()
