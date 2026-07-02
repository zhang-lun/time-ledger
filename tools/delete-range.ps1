param(
    [Parameter(Mandatory)] [datetime]$Start,
    [Parameter(Mandatory)] [datetime]$End,
    [switch]$Apply
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $repo "src\TimeLedger.App\bin\Debug\net8.0-windows"
Add-Type -Path (Join-Path $bin "Microsoft.Data.Sqlite.dll")
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.core.dll"))) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.provider.e_sqlite3.dll"))) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.batteries_v2.dll"))) | Out-Null
[SQLitePCL.Batteries_V2]::Init()

$startSec = [DateTimeOffset]::new($Start).ToUnixTimeSeconds()
$endSec   = [DateTimeOffset]::new($End).ToUnixTimeSeconds()
"删除范围(本地): $Start -> $End  (UTC秒 $startSec..$endSec)"

$db = "$env:LOCALAPPDATA\TimeLedger\time-ledger.db"
$c = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
$c.Open()

# 重叠条件:start_ts < endSec AND end_ts > startSec
$where = "start_ts < $endSec AND end_ts > $startSec"

$sel = $c.CreateCommand()
$sel.CommandText = "SELECT COUNT(*), COALESCE(SUM(fg_seconds),0), COALESCE(SUM(bg_seconds),0) FROM usage_segment WHERE $where;"
$r = $sel.ExecuteReader()
$r.Read() | Out-Null
"命中段数: $($r.GetInt64(0))  前台合计=$($r.GetInt64(1))s  后台合计=$($r.GetInt64(2))s"
$r.Close()

if ($Apply) {
    $del = $c.CreateCommand()
    $del.CommandText = "DELETE FROM usage_segment WHERE $where;"
    $n = $del.ExecuteNonQuery()
    "已删除 $n 行。"
} else {
    "（预演,未删除。加 -Apply 执行删除）"
}
$c.Close()
