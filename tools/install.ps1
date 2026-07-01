<#
.SYNOPSIS
  构建正式版并安装 Time Ledger:发布单文件 exe、安装到本地程序目录、
  设置开机自启、创建桌面快捷方式。

.DESCRIPTION
  在仓库根目录运行。需要已安装 .NET 8 SDK。
  重复运行会覆盖安装(会先结束正在运行的进程)。

.EXAMPLE
  pwsh -NoProfile -File tools\install.ps1
#>
[CmdletBinding()]
param(
    # 安装目录,默认 %LOCALAPPDATA%\Programs\TimeLedger
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\TimeLedger"),
    # 跳过创建桌面快捷方式
    [switch]$NoShortcut,
    # 跳过设置开机自启
    [switch]$NoAutoStart
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo

Write-Host "==> 检查 .NET SDK" -ForegroundColor Cyan
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "未找到 dotnet。请先安装 .NET 8 SDK:winget install Microsoft.DotNet.SDK.8"
}

Write-Host "==> 结束正在运行的实例(如有)" -ForegroundColor Cyan
Get-Process TimeLedger -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

Write-Host "==> 发布 Release 单文件 exe" -ForegroundColor Cyan
$publishDir = Join-Path $repo "publish"
dotnet publish src/TimeLedger.App/TimeLedger.App.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "发布失败" }

$srcExe = Join-Path $publishDir "TimeLedger.App.exe"
if (-not (Test-Path $srcExe)) { throw "未找到发布产物:$srcExe" }

Write-Host "==> 安装到 $InstallDir" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
$dstExe = Join-Path $InstallDir "TimeLedger.exe"
Copy-Item $srcExe $dstExe -Force

if (-not $NoAutoStart) {
    Write-Host "==> 设置开机自启(HKCU\...\Run)" -ForegroundColor Cyan
    $runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
    Set-ItemProperty -Path $runKey -Name "TimeLedger" -Value "`"$dstExe`" --minimized"
}

if (-not $NoShortcut) {
    Write-Host "==> 创建桌面快捷方式" -ForegroundColor Cyan
    $desktop = [Environment]::GetFolderPath('Desktop')
    $lnkPath = Join-Path $desktop "Time Ledger.lnk"
    $ws = New-Object -ComObject WScript.Shell
    $lnk = $ws.CreateShortcut($lnkPath)
    $lnk.TargetPath = $dstExe
    $lnk.WorkingDirectory = $InstallDir
    $lnk.IconLocation = "$dstExe,0"
    $lnk.Description = "Time Ledger — 程序使用时长账本"
    $lnk.Save()
}

Write-Host "==> 启动" -ForegroundColor Cyan
Start-Process $dstExe -ArgumentList '--minimized'

Write-Host ""
Write-Host "完成 ✔  已安装并启动:" -ForegroundColor Green
Write-Host "  程序: $dstExe"
Write-Host "  数据: $env:LOCALAPPDATA\TimeLedger\time-ledger.db"
Write-Host "  换机迁移:用应用内「导出数据 / 导入数据」。"
