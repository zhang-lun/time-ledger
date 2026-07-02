<#
.SYNOPSIS
  合并因 MSIX(WindowsApps)应用更新导致的重复条目。
  打包应用安装目录含版本号,更新后路径变化会被认成新程序 → 同一应用分裂成多个 app。
  本脚本按「归一化包族路径」分组,把每组合并到一个存活 executable/app(优先「关注/ALWAYS」),
  重指历史使用段与附件/启动项,更新存活项指纹为归一化形式,删除多余 executable 与空 app。

.DESCRIPTION
  默认预演(只打印计划)。加 -Apply 才真正写库。建议先关闭 TimeLedger 再执行。

.EXAMPLE
  pwsh -NoProfile -File tools\merge-msix.ps1            # 预演
  pwsh -NoProfile -File tools\merge-msix.ps1 -Apply     # 执行
#>
[CmdletBinding()]
param([switch]$Apply)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $repo "src\TimeLedger.App\bin\Debug\net8.0-windows"
Add-Type -Path (Join-Path $bin "Microsoft.Data.Sqlite.dll")
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.core.dll"))) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.provider.e_sqlite3.dll"))) | Out-Null
[Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $bin "SQLitePCLRaw.batteries_v2.dll"))) | Out-Null
[SQLitePCL.Batteries_V2]::Init()

# 与 AppFingerprint.NormalizePackagedPath 保持一致:去掉 WindowsApps 目录名中的版本+架构。
function Normalize-Path([string]$p) {
    if (-not $p) { return $p }
    return [regex]::Replace($p, '(?<=\\WindowsApps\\)([^\\]+?)_\d[^\\]*?(__[^\\]+)(?=\\)', '$1$2',
        [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
}

$db = "$env:LOCALAPPDATA\TimeLedger\time-ledger.db"
$c = New-Object Microsoft.Data.Sqlite.SqliteConnection("Data Source=$db")
$c.Open()

function NonQuery([string]$sql, [hashtable]$p) {
    $cmd = $c.CreateCommand(); $cmd.CommandText = $sql
    if ($p) { foreach ($k in $p.Keys) { [void]$cmd.Parameters.AddWithValue($k, $p[$k]) } }
    return $cmd.ExecuteNonQuery()
}

# 载入所有 WindowsApps 可执行文件及其 app 信息。
$exes = @()
$cmd = $c.CreateCommand()
$cmd.CommandText = @"
SELECT e.id, e.app_id, e.exe_path, e.fingerprint, e.first_seen, e.last_seen, a.track_mode, a.display_name
FROM executable e JOIN app a ON a.id=e.app_id
WHERE e.exe_path LIKE '%\WindowsApps\%'
"@
$r = $cmd.ExecuteReader()
while ($r.Read()) {
    $exes += [pscustomobject]@{
        Id=$r.GetInt64(0); AppId=$r.GetInt64(1); Path=$r.GetString(2); Fp=$r.GetString(3)
        FirstSeen=$r.GetInt64(4); LastSeen=$r.GetInt64(5); Mode=$r.GetString(6); Name=$r.GetString(7)
    }
}
$r.Close()

# 按归一化指纹分组。
$groups = @{}
foreach ($e in $exes) {
    $norm = Normalize-Path $e.Path
    $normFp = "p:" + $norm.ToLowerInvariant()
    $e | Add-Member -NotePropertyName NormFp -NotePropertyValue $normFp -Force
    $e | Add-Member -NotePropertyName NormPath -NotePropertyValue $norm -Force
    if (-not $groups.ContainsKey($normFp)) { $groups[$normFp] = @() }
    $groups[$normFp] += $e
}

$plan = @()
foreach ($fp in $groups.Keys) {
    $g = $groups[$fp]
    # 无需处理:仅 1 个且指纹已是归一化形式。
    if ($g.Count -eq 1 -and $g[0].Fp -eq $fp) { continue }
    # 选存活:优先 ALWAYS,其次 last_seen 最大,其次 id 最小。
    $survivor = $g | Sort-Object @{e={if($_.Mode -eq 'ALWAYS'){0}else{1}}}, @{e={-$_.LastSeen}}, @{e={$_.Id}} | Select-Object -First 1
    $newest = ($g | Sort-Object LastSeen -Descending | Select-Object -First 1).Path
    $minFirst = ($g | Measure-Object FirstSeen -Minimum).Minimum
    $maxLast  = ($g | Measure-Object LastSeen  -Maximum).Maximum
    $plan += [pscustomobject]@{ Group=$g; Survivor=$survivor; NormFp=$fp; NewestPath=$newest; MinFirst=$minFirst; MaxLast=$maxLast }
}

if ($plan.Count -eq 0) { "没有需要合并的 MSIX 重复项。"; $c.Close(); return }

"=== 合并计划(共 $($plan.Count) 组)==="
foreach ($pl in $plan) {
    $s = $pl.Survivor
    "`n组 -> 存活 exe#$($s.Id) app#$($s.AppId) [$($s.Mode)] `"$($s.Name)`""
    "  归一化指纹: $($pl.NormFp)"
    foreach ($e in $pl.Group) {
        $tag = if ($e.Id -eq $s.Id) { "存活" } else { "并入" }
        "    [$tag] exe#$($e.Id) app#$($e.AppId) [$($e.Mode)] `"$($e.Name)`"  $($e.Path)"
    }
}

if (-not $Apply) { "`n(预演,未写库。加 -Apply 执行)"; $c.Close(); return }

# 执行合并。
$tx = $c.BeginTransaction()
try {
    $orphanMap = @{}   # orphanAppId -> survivorAppId
    foreach ($pl in $plan) {
        $s = $pl.Survivor
        foreach ($e in $pl.Group) {
            if ($e.Id -eq $s.Id) { continue }
            NonQuery "UPDATE usage_segment SET executable_id=$($s.Id) WHERE executable_id=$($e.Id);" $null | Out-Null
            NonQuery "DELETE FROM executable WHERE id=$($e.Id);" $null | Out-Null
            if ($e.AppId -ne $s.AppId) { $orphanMap[$e.AppId] = $s.AppId }
        }
        # 更新存活项:指纹归一化、路径取最新真实路径、时间取并集。
        $u = $c.CreateCommand()
        $u.CommandText = "UPDATE executable SET fingerprint=`$fp, exe_path=`$path, first_seen=$($pl.MinFirst), last_seen=$($pl.MaxLast) WHERE id=$($s.Id);"
        [void]$u.Parameters.AddWithValue('$fp', $pl.NormFp)
        [void]$u.Parameters.AddWithValue('$path', $pl.NewestPath)
        [void]$u.ExecuteNonQuery()
    }
    # 处理空 app:把附件/启动项转到存活 app,再删除无 executable 的空 app。
    foreach ($orphan in $orphanMap.Keys) {
        $sv = $orphanMap[$orphan]
        $cnt = [long](NonQuery "SELECT 1;" $null)  # placeholder
        $chk = $c.CreateCommand(); $chk.CommandText = "SELECT COUNT(*) FROM executable WHERE app_id=$orphan;"
        $remaining = [long]$chk.ExecuteScalar()
        if ($remaining -gt 0) { continue }   # 仍有其它 executable,不删
        NonQuery "UPDATE app_attachment SET app_id=$sv WHERE app_id=$orphan;" $null | Out-Null
        NonQuery "UPDATE launch_entry  SET app_id=$sv WHERE app_id=$orphan;" $null | Out-Null
        NonQuery "DELETE FROM app WHERE id=$orphan;" $null | Out-Null
        "已删除空 app#$orphan(附件/启动项转到 app#$sv)"
    }
    $tx.Commit()
    "`n完成 ✔ 已合并 $($plan.Count) 组。"
}
catch {
    $tx.Rollback()
    "失败,已回滚:$($_.Exception.Message)"
    throw
}
finally {
    $c.Close()
}
