# AsusFanGuard 卸载脚本（CLI / Uninstall.exe 卸载引擎）
# 用法（普通 PowerShell 即可，脚本会自动请求管理员权限）：
#   powershell -ExecutionPolicy Bypass -File ".\uninstall.ps1"
# 可选参数：
#   -RemoveFiles   删除程序目录（默认 %ProgramFiles%\AsusFanGuard，以及检测到的旧安装目录）
#   -RemoveData    删除运行数据与用户配置（%ProgramData%\AsusFanGuard、%APPDATA%\AsusFanGuard）
#   -InstallDir    指定程序目录（默认自动检测）
#   -DataDir       指定数据目录（默认 %ProgramData%\AsusFanGuard）
#   -LogPath       日志文件（默认 %TEMP%\AsusFanGuard-uninstall.log）
#   -Silent        不暂停、少输出（Uninstall.exe 调用）
[CmdletBinding()]
param(
    [switch]$RemoveFiles,
    [switch]$RemoveData,
    [string]$InstallDir = '',
    [string]$DataDir = '',
    [string]$LogPath = '',
    [switch]$Silent,
    [switch]$NoElevate
)

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

function Normalize-Dir([string]$p) {
    if (-not $p) { return '' }
    $full = [IO.Path]::GetFullPath($p.Trim().Trim('"'))
    if ($full.Length -gt 3) { $full = $full.TrimEnd('\') }
    return $full
}

function Quote-Arg([string]$a) {
    if ($a -eq $null) { return '""' }
    if ($a -eq '') { return '""' }
    if ($a -notmatch '[\s"]') { return $a }
    $s = $a -replace '(\\*)"', '$1$1\"'
    $s = $s -replace '(\\+)$', '$1$1'
    return '"' + $s + '"'
}

function Test-Admin {
    try {
        $id = [Security.Principal.WindowsIdentity]::GetCurrent()
        $pr = New-Object Security.Principal.WindowsPrincipal($id)
        return $pr.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } catch { return $false }
}

if (-not $LogPath) { $LogPath = Join-Path $env:TEMP 'AsusFanGuard-uninstall.log' }
if (-not $DataDir) { $DataDir = Join-Path $env:ProgramData 'AsusFanGuard' }
$DataDir = Normalize-Dir $DataDir
$AppDataDir = Normalize-Dir (Join-Path $env:APPDATA 'AsusFanGuard')
if (-not $InstallDir) {
    # 默认只针对标准安装目录；旧版安装在用户目录 / 发布目录的情况由下方“任务 / 自启”探测出的旧目录列表处理，
    # 不能因为脚本旁边有 FanGuard.exe 就把它当成安装目录，否则在解压包 / bin 目录运行会误删发布文件。
    $InstallDir = Normalize-Dir (Join-Path $env:ProgramFiles 'AsusFanGuard')
} else {
    $InstallDir = Normalize-Dir $InstallDir
}

# ---- 自提权 ----
if (-not (Test-Admin)) {
    if ($NoElevate) {
        Write-Host '[失败] 需要管理员权限。请右键“以管理员身份运行”。' -ForegroundColor Red
        exit 1
    }
    $argv = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath)
    foreach ($k in @($PSBoundParameters.Keys)) {
        $v = $PSBoundParameters[$k]
        if ($k -eq 'NoElevate') { continue }
        if ($v -is [System.Management.Automation.SwitchParameter]) {
            if ($v.IsPresent) { $argv += ('-' + $k) }
        } elseif ($v -is [string]) {
            if ($v -ne '') { $argv += ('-' + $k); $argv += $v }
        } else {
            $argv += ('-' + $k); $argv += ([string]$v)
        }
    }
    $argv += '-NoElevate'
    Write-Host '正在请求管理员权限，请在弹出的“用户账户控制”窗口中点击“是”…' -ForegroundColor Cyan
    try {
        $quoted = (@($argv | ForEach-Object { Quote-Arg ([string]$_) })) -join ' '
        $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $p = Start-Process -FilePath $psExe -Verb RunAs -ArgumentList $quoted -Wait -PassThru
        exit $p.ExitCode
    } catch {
        Write-Host ('[失败] 未获得管理员权限：' + $_.Exception.Message) -ForegroundColor Red
        exit 1
    }
}

try {
    $logDir = Split-Path -Parent $LogPath
    if ($logDir -and -not (Test-Path -LiteralPath $logDir)) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null }
    Start-Transcript -Path $LogPath -Force | Out-Null
} catch { }

function Emit([string]$text) {
    try { [Console]::Out.WriteLine('[FG] ' + $text); [Console]::Out.Flush() } catch { }
}

function Stage([string]$key, [string]$status, [string]$msg = '') {
    $m = ($msg -replace '[\r\n|]+', ' ')
    Emit ('stage|' + $key + '|' + $status + '|' + $m)
    if ($status -eq 'start') { Write-Host ('[步骤] ' + $m) -ForegroundColor Cyan }
    elseif ($status -eq 'ok') { if ($m) { Write-Host ('        ' + $m) -ForegroundColor Gray } }
    elseif ($status -eq 'warn') { if ($m) { Write-Host ('[提示] ' + $m) -ForegroundColor Yellow } }
    elseif ($status -eq 'fail') { if ($m) { Write-Host ('[失败] ' + $m) -ForegroundColor Red } }
}

function Resolve-TrayIconPath([string]$p) {
    if (-not $p) { return '' }
    $r = $p
    if ($r -match '^\{6D809377-6AF0-444B-8957-A3773F02200E\}\\(.*)$') {
        $r = Join-Path $env:ProgramFiles $Matches[1]
    } elseif ($r -match '^\{905e63b6-c1bf-494e-b29c-65b732d3d21a\}\\(.*)$' -and ${env:ProgramFiles(x86)}) {
        $r = Join-Path ${env:ProgramFiles(x86)} $Matches[1]
    }
    return $r
}

function Invoke-AsSystemAuto([string]$exePath, [string]$workDir) {
    $act = New-ScheduledTaskAction -Execute $exePath -Argument '--auto' -WorkingDirectory $workDir
    $pri = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 1)
    Unregister-ScheduledTask -TaskName 'AsusFanGuardAutoTmp' -Confirm:$false -ErrorAction SilentlyContinue
    Register-ScheduledTask -TaskName 'AsusFanGuardAutoTmp' -Action $act -Principal $pri -Settings $set -Force | Out-Null
    Start-ScheduledTask -TaskName 'AsusFanGuardAutoTmp'
    Start-Sleep -Seconds 3
    Unregister-ScheduledTask -TaskName 'AsusFanGuardAutoTmp' -Confirm:$false -ErrorAction SilentlyContinue
}

$exitCode = 0
try {
    Write-Host ('卸载程序目录：' + $InstallDir)

    # 记录旧安装目录（升级前的 v1.1.0 可能在用户目录）
    $oldDirs = @()
    try {
        $oldTask = Get-ScheduledTask -TaskName 'AsusFanGuard' -ErrorAction SilentlyContinue
        if ($oldTask) {
            foreach ($a in @($oldTask.Actions)) {
                if ($a.Execute) { $d = Split-Path -Parent $a.Execute; if ($d) { $oldDirs += $d } }
            }
        }
    } catch { }
    try {
        $runVal = (Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'TempTray' -ErrorAction SilentlyContinue).TempTray
        if ($runVal) {
            $trayPath = ([string]$runVal).Trim().Trim('"')
            if ($trayPath) { $d = Split-Path -Parent $trayPath; if ($d) { $oldDirs += $d } }
        }
    } catch { }
    $legacyDefault = Normalize-Dir (Join-Path $env:LOCALAPPDATA 'Programs\AsusFanGuard')
    if (Test-Path -LiteralPath (Join-Path $legacyDefault 'FanGuard.exe')) { $oldDirs += $legacyDefault }
    $oldDirs = @($oldDirs | Where-Object { $_ } | ForEach-Object { Normalize-Dir ([string]$_) } | Where-Object { $_ } | Sort-Object -Unique)
    $oldDirs = @($oldDirs | Where-Object { $_ -ine $InstallDir })

    # ---- 1. 停止并移除任务 / 进程 ----
    Stage 'stop' 'start' '停止守护任务与托盘程序'
    try { Stop-ScheduledTask -TaskName 'AsusFanGuard' -ErrorAction SilentlyContinue } catch { }
    foreach ($pn in @('FanGuard', 'TempTray')) {
        try { Get-Process $pn -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue } catch { }
    }
    foreach ($tn in @('AsusFanGuard', 'AsusFanGuardProbeTmp', 'TempTrayUserRunTmp', 'AsusFanGuardAutoTmp', 'FanGuardExplorerTmp')) {
        try { Unregister-ScheduledTask -TaskName $tn -Confirm:$false -ErrorAction SilentlyContinue } catch { }
    }
    Start-Sleep -Milliseconds 600
    Stage 'stop' 'ok' '已停止并移除 AsusFanGuard 计划任务与后台进程'

    # ---- 2. 交回 BIOS 自动控制 ----
    Stage 'auto' 'start' '把风扇交回 BIOS 自动控制'
    $autoDone = $false
    foreach ($candDir in @($InstallDir) + $oldDirs) {
        $exe = Join-Path $candDir 'FanGuard.exe'
        $dll = Join-Path $candDir 'AsusWinIO64.dll'
        if ((Test-Path -LiteralPath $exe) -and (Test-Path -LiteralPath $dll)) {
            try {
                Invoke-AsSystemAuto -exePath $exe -workDir $candDir
                $autoDone = $true
            } catch { }
            if ($autoDone) { break }
        }
    }
    if ($autoDone) { Stage 'auto' 'ok' '已恢复 BIOS 自动控制（--auto）；重启一次可完全复位' }
    else { Stage 'auto' 'warn' '未找到可用的 FanGuard.exe，跳过 --auto；重启后 EC 会自动复位' }

    # ---- 3. 清理开机自启与托盘图标设置 ----
    Stage 'tray-clean' 'start' '清理开机自启与托盘图标设置'
    try { Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'TempTray' -ErrorAction SilentlyContinue } catch { }
    $targetDirs = @($InstallDir) + $oldDirs
    try {
        Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | ForEach-Object {
            $p = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
            if ($p.ExecutablePath) {
                $rp = Resolve-TrayIconPath ([string]$p.ExecutablePath)
                foreach ($td in $targetDirs) {
                    $tdNorm = Normalize-Dir ([string]$td)
                    if (-not $tdNorm) { continue }
                    if (($rp -like ($tdNorm + '\*')) -and ($rp -like '*\TempTray.exe')) {
                        Remove-Item -LiteralPath $_.PSPath -Recurse -Force -ErrorAction SilentlyContinue
                        break
                    }
                }
            }
        }
    } catch { }
    Stage 'tray-clean' 'ok' '已移除 TempTray 开机自启与任务栏通知区域记录'

    # ---- 4. 删除程序目录 ----
    $targets = @($InstallDir) + $oldDirs
    if ($RemoveFiles) {
        Stage 'remove-files' 'start' '删除程序文件'
        $removed = @()
        $kept = @()
        $srcNorm = Normalize-Dir $scriptDir
        foreach ($td in @($targets | Sort-Object -Unique)) {
            $tdNorm = Normalize-Dir ([string]$td)
            if (-not $tdNorm -or $tdNorm.Length -le 3) { continue }
            if (-not (Test-Path -LiteralPath $tdNorm)) { continue }
            if ($tdNorm -ieq $srcNorm) {
                # 脚本自身所在目录：若为已安装目录则允许删除（脚本内容已加载内存），否则保留
                if (-not (Test-Path -LiteralPath (Join-Path $tdNorm 'FanGuard.exe'))) { $kept += ($tdNorm + '（当前脚本所在目录）'); continue }
            } elseif ($srcNorm.StartsWith($tdNorm + '\', [StringComparison]::OrdinalIgnoreCase)) {
                $kept += ($tdNorm + '（包含当前脚本目录，保留）'); continue
            }
            try {
                Set-Location -LiteralPath $env:SystemRoot
                Remove-Item -LiteralPath $tdNorm -Recurse -Force -ErrorAction Stop
                $removed += $tdNorm
            } catch {
                if (Test-Path -LiteralPath $tdNorm) { $kept += ($tdNorm + '（未能完全删除，可能文件被占用）') } else { $removed += $tdNorm }
            }
        }
        if ($removed.Count -gt 0 -and $kept.Count -eq 0) { Stage 'remove-files' 'ok' ('已删除：' + ($removed -join '；')) }
        elseif ($removed.Count -gt 0) { Stage 'remove-files' 'warn' ('已删除 ' + ($removed -join '；') + '；未能删除：' + ($kept -join '；')) }
        elseif ($kept.Count -gt 0) { Stage 'remove-files' 'warn' ('未能删除：' + ($kept -join '；')) }
        else { Stage 'remove-files' 'ok' '程序目录不存在，无需删除' }
    } else {
        Stage 'remove-files' 'ok' '保留程序文件（未指定 -RemoveFiles）'
    }

    # ---- 5. 删除运行数据与用户配置 ----
    if ($RemoveData) {
        Stage 'remove-data' 'start' '删除运行数据与用户配置'
        $dataRemoved = @()
        $dataKept = @()
        foreach ($dd in @($DataDir, $AppDataDir)) {
            $ddNorm = Normalize-Dir ([string]$dd)
            if (-not $ddNorm -or $ddNorm.Length -le 3) { continue }
            if (-not (Test-Path -LiteralPath $ddNorm)) { continue }
            try {
                Set-Location -LiteralPath $env:SystemRoot
                Remove-Item -LiteralPath $ddNorm -Recurse -Force -ErrorAction Stop
                $dataRemoved += $ddNorm
            } catch {
                if (Test-Path -LiteralPath $ddNorm) { $dataKept += ($ddNorm + '（未能完全删除）') } else { $dataRemoved += $ddNorm }
            }
        }
        if ($dataKept.Count -gt 0) { Stage 'remove-data' 'warn' ('已删除 ' + ($dataRemoved -join '；') + '；未能删除：' + ($dataKept -join '；')) }
        elseif ($dataRemoved.Count -gt 0) { Stage 'remove-data' 'ok' ('已删除：' + ($dataRemoved -join '；')) }
        else { Stage 'remove-data' 'ok' '运行数据目录不存在，无需删除' }
    } else {
        Stage 'remove-data' 'ok' '保留运行数据与配置（未指定 -RemoveData）'
    }

    Stage 'result' 'start' '完成卸载'
    Stage 'result' 'ok' '卸载完成：计划任务、开机自启与托盘图标已移除，风扇已交回 BIOS 自动控制'
    Write-Host ''
    Write-Host '卸载完成：计划任务、开机自启、托盘图标与后台进程均已移除，风扇已交回 BIOS 自动控制。' -ForegroundColor Green
    if (-not $RemoveFiles) { Write-Host ('程序文件仍保留在 ' + $InstallDir + '，可手动删除或使用 Uninstall.exe / -RemoveFiles。') }
    if (-not $RemoveData) { Write-Host ('运行数据仍保留在 ' + $DataDir + '，可手动删除或使用 -RemoveData。') }
    $exitCode = 0
} catch {
    $msg = $_.Exception.Message
    if (-not $msg) { $msg = [string]$_ }
    $msg = ($msg -replace '[\r\n|]', ' ')
    Emit ('error|' + $msg)
    Write-Host ''
    Write-Host ('[失败] ' + $msg) -ForegroundColor Red
    Write-Host ('日志文件：' + $LogPath)
    $exitCode = 1
} finally {
    try { Stop-Transcript | Out-Null } catch { }
    if (-not $Silent -and $env:FANGUARD_NO_PAUSE -ne '1') {
        try { Read-Host '按回车键关闭' | Out-Null } catch { }
    }
}
exit $exitCode
