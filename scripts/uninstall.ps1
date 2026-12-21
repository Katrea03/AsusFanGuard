# AsusFanGuard 卸载脚本（以管理员身份运行）
# 用法：powershell -ExecutionPolicy Bypass -File ".\uninstall.ps1"
# 可选参数：-RemoveFiles 同时删除程序目录（脚本所在目录）及其中所有文件
[CmdletBinding()]
param(
    [switch]$RemoveFiles
)

$ErrorActionPreference = 'Continue'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path

function Write-Step($m) { Write-Host ("[步骤] " + $m) -ForegroundColor Cyan }
function Fail($m) { Write-Host ("[失败] " + $m) -ForegroundColor Red; exit 1 }

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
$pr = New-Object Security.Principal.WindowsPrincipal($id)
if (-not $pr.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Fail '请以管理员身份运行本脚本（右键 PowerShell -> 以管理员身份运行）。'
}

Write-Host ("卸载目录：" + $dir)

# ---- 1. 停止并移除守护任务 / 托盘程序 ----
Write-Step '停止并移除守护任务与托盘程序'
Stop-ScheduledTask -TaskName 'AsusFanGuard' -ErrorAction SilentlyContinue
Get-Process FanGuard -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Get-Process TempTray -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'AsusFanGuard' -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'AsusFanGuardProbeTmp' -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'TempTrayUserRunTmp' -Confirm:$false -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 600

# ---- 2. 把风扇交回 BIOS 自动控制（需 SYSTEM 权限）----
$exe = Join-Path $dir 'FanGuard.exe'
if (Test-Path $exe) {
    Write-Step '把风扇交回 BIOS 自动控制'
    $act = New-ScheduledTaskAction -Execute $exe -Argument '--auto' -WorkingDirectory $dir
    $pri = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 1)
    Unregister-ScheduledTask -TaskName 'AsusFanGuardAutoTmp' -Confirm:$false -ErrorAction SilentlyContinue
    Register-ScheduledTask -TaskName 'AsusFanGuardAutoTmp' -Action $act -Principal $pri -Settings $set -Force | Out-Null
    Start-ScheduledTask -TaskName 'AsusFanGuardAutoTmp'
    Start-Sleep -Seconds 2
    Unregister-ScheduledTask -TaskName 'AsusFanGuardAutoTmp' -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host '[风扇] 已恢复自动控制（如仍异常，重启一次即可完全复位）' -ForegroundColor Green
}

# ---- 3. 清理自启项与托盘图标设置 ----
Write-Step '清理开机自启与托盘图标设置'
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'TempTray' -ErrorAction SilentlyContinue
$trayExe = Join-Path $dir 'TempTray.exe'
$base = 'HKCU:\Control Panel\NotifyIconSettings'
Get-ChildItem $base -ErrorAction SilentlyContinue | ForEach-Object {
    $p = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
    if ($p.ExecutablePath -and ($p.ExecutablePath -ieq $trayExe)) {
        Remove-Item -LiteralPath $_.PSPath -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($RemoveFiles) {
    Write-Step '删除程序目录'
    Set-Location 'C:\'
    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path $dir) { Write-Host ("[提示] 目录未能完全删除（可能有文件被占用），请重启后手动删除：" + $dir) -ForegroundColor Yellow }
    else { Write-Host ("[完成] 已删除 " + $dir) -ForegroundColor Green }
} else {
    Write-Host ''
    Write-Host '卸载完成：计划任务、开机自启、托盘图标与后台进程均已移除，风扇已交回 BIOS 自动控制。' -ForegroundColor Green
    Write-Host ("程序文件仍保留在 " + $dir + "，确认无需保留后可手动删除，或执行 uninstall.ps1 -RemoveFiles。")
}
exit 0
