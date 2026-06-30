# 诊断指纹冲突:列出同一 fingerprint 下挂了多个不同 exe_name 的情况。
# 这类记录就是"不同程序被误判为同一应用"的根源(修复前的存量数据)。
$bin = "src\TimeLedger.App\bin\Debug\net8.0-windows"
Add-Type -Path "$bin\Microsoft.Data.Sqlite.dll"
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.core.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.provider.e_sqlite3.dll")) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path "$bin\SQLitePCLRaw.batteries_v2.dll")) | Out-Null
# 让运行时能找到 native e_sqlite3.dll(位于 runtimes\win-x64\native)。
$nativeDir = (Resolve-Path "$bin\runtimes\win-x64\native").Path
$env:PATH = "$nativeDir;$env:PATH"
[SQLitePCL.Batteries_V2]::Init()
$db = "$env:LOCALAPPDATA\TimeLedger\time-ledger.db"
$c = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
$c.Open()

# 每个 app 当前关联的 executable(含指纹与路径),便于人工核对是否被覆盖。
$cmd = $c.CreateCommand()
$cmd.CommandText = @"
SELECT a.id, a.display_name, a.track_mode, e.id, e.exe_name, COALESCE(e.exe_path,'<NULL>'), e.fingerprint
FROM app a
LEFT JOIN executable e ON e.app_id = a.id
ORDER BY a.id;
"@
$r = $cmd.ExecuteReader()
"== app -> executable 关联 =="
"{0,-4} {1,-22} {2,-8} {3,-4} {4,-16} {5}" -f "app","display_name","mode","exe","exe_name","fingerprint / path"
while ($r.Read()) {
    "{0,-4} {1,-22} {2,-8} {3,-4} {4,-16} {5}" -f `
        $r.GetInt64(0), $r.GetString(1), $r.GetString(2), `
        ($(if ($r.IsDBNull(3)) { '-' } else { $r.GetInt64(3) })), `
        ($(if ($r.IsDBNull(4)) { '-' } else { $r.GetString(4) })), `
        ($(if ($r.IsDBNull(6)) { '' } else { $r.GetString(6) }))
}
$r.Close()

"`n== 指纹冲突(同一 fingerprint 关联了多个不同 exe_name) =="
$cmd2 = $c.CreateCommand()
$cmd2.CommandText = @"
SELECT fingerprint, COUNT(DISTINCT exe_name) n, GROUP_CONCAT(DISTINCT exe_name)
FROM executable
GROUP BY fingerprint
HAVING n > 1;
"@
$r2 = $cmd2.ExecuteReader()
$any = $false
while ($r2.Read()) { $any = $true; "冲突指纹 {0}  exe: {1}" -f $r2.GetString(0), $r2.GetString(2) }
if (-not $any) { "（未发现指纹冲突；注意:被覆盖的记录可能只剩一行 executable,需人工核对上表的 exe_name 与 display_name 是否一致）" }
$c.Close()
