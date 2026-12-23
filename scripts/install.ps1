# AsusFanGuard 一键部署脚本（华硕天选 / TUF 等支持 AsusWinIO64 风扇接口的机型）
# 用法：把整个 AsusFanGuard 文件夹拷贝到目标机任意目录，右键“以管理员身份运行 PowerShell”，然后执行：
#   powershell -ExecutionPolicy Bypass -File ".\install.ps1"
# 可选参数：
#   -ProbeOnly       只做兼容性探测，不安装
#   -Force           探测未通过也强制安装
#   -NoStartup       不设置 TempTray 开机自启、不启动托盘程序
#   -RestartExplorer 安装后重启一次资源管理器使 Win11 托盘图标常驻立即生效
[CmdletBinding()]
param(
    [switch]$ProbeOnly,
    [switch]$Force,
    [switch]$NoStartup,
    [switch]$RestartExplorer
)

$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path

function Write-Step($m) { Write-Host ("[步骤] " + $m) -ForegroundColor Cyan }
function Fail($m) { Write-Host ("[失败] " + $m) -ForegroundColor Red; exit 1 }

# ---- 管理员 & 环境检查 ----
$id = [Security.Principal.WindowsIdentity]::GetCurrent()
$pr = New-Object Security.Principal.WindowsPrincipal($id)
if (-not $pr.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Fail '请以管理员身份运行本脚本（右键 PowerShell -> 以管理员身份运行，再执行 powershell -ExecutionPolicy Bypass -File ".\install.ps1"）。'
}

$required = @('FanGuard.exe', 'TempTray.exe', 'fanguard.ini', 'temptray.ini')
foreach ($f in $required) {
    if (-not (Test-Path (Join-Path $dir $f))) { Fail ("安装目录缺少文件：" + $f + "（请把整个 bin 文件夹完整拷贝过来，或先运行 build.ps1）") }
}

# ---- 准备 AsusWinIO64.dll（不随仓库分发，从本机华硕驱动目录提取）----
$winio = Join-Path $dir 'AsusWinIO64.dll'
if (-not (Test-Path $winio)) {
    $cands = @(Get-ChildItem -Path (Join-Path $env:SystemRoot 'System32\DriverStore\FileRepository\asussci2.inf_amd64_*\ASUSSystemAnalysis\AsusWinIO64.dll') -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
    if ($cands.Count -gt 0) {
        Copy-Item -LiteralPath $cands[0].FullName -Destination $winio -Force
        Write-Host ("[文件] 已从华硕驱动目录提取 AsusWinIO64.dll：" + $cands[0].FullName) -ForegroundColor Gray
    } else {
        Write-Host '[文件] 未找到 AsusWinIO64.dll。' -ForegroundColor Yellow
        Write-Host '       它来自华硕驱动（ASUS System Control Interface v3 / MyASUS / Armoury Crate）。请先安装 MyASUS 或 Armoury Crate，' -ForegroundColor Yellow
        Write-Host '       或从 https://github.com/Karmel0x/AsusFanControl/releases 获取 AsusWinIO64.dll 放到本目录后重试。' -ForegroundColor Yellow
        Fail '缺少 AsusWinIO64.dll，无法继续。'
    }
}

$arch = $env:PROCESSOR_ARCHITECTURE
if ($arch -eq 'x86' -and $env:PROCESSOR_ARCHITEW6432 -eq 'AMD64') { $arch = 'AMD64' }
if ($arch -ne 'AMD64') { Fail ("仅支持 64 位 Windows（当前架构：" + $arch + "）") }

Write-Host ("安装目录：" + $dir)
Write-Host ("运行账户：" + $id.Name)
Write-Host '提示：安装过程全自动，请勿手动双击 FanGuard.exe（它是 SYSTEM 后台任务，由本脚本负责安装与启动）。' -ForegroundColor DarkGray

# 允许当前用户对程序目录写入（TempTray 需要保存面板样式、写入重置触发文件 fangard.reset 等）
try {
    & icacls $dir /grant ($id.Name + ":(OI)(CI)M") /Q | Out-Null
    Write-Host '[权限] 已授予当前用户对安装目录的修改权限' -ForegroundColor Gray
} catch { }

# ---- ASUS System Control Interface 驱动检查 ----
$sc = Get-PnpDevice -Class System -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'ASUS System Control Interface' } | Select-Object -First 1
if ($sc) {
    $ver = (Get-PnpDeviceProperty -InstanceId $sc.InstanceId -KeyName 'DEVPKEY_Device_DriverVersion' -ErrorAction SilentlyContinue).Data
    Write-Host ("[驱动] " + $sc.FriendlyName + "，版本 " + $ver + "，状态 " + $sc.Status) -ForegroundColor Gray
} else {
    Write-Host '[驱动] 未检测到 ASUS System Control Interface v3（风扇控制接口依赖它，通常随 MyASUS / Armoury Crate 安装）' -ForegroundColor Yellow
}

function Invoke-AsSystemProbe {
    param([string]$OutFile, [int]$WaitSeconds = 15)
    $exe = Join-Path $dir 'FanGuard.exe'
    $act = New-ScheduledTaskAction -Execute $exe -Argument ('--probe "' + $OutFile + '"') -WorkingDirectory $dir
    $pri = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 1)
    Unregister-ScheduledTask -TaskName 'AsusFanGuardProbeTmp' -Confirm:$false -ErrorAction SilentlyContinue
    Register-ScheduledTask -TaskName 'AsusFanGuardProbeTmp' -Action $act -Principal $pri -Settings $set -Force | Out-Null
    Start-ScheduledTask -TaskName 'AsusFanGuardProbeTmp'
    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 300
        if ((Test-Path $OutFile) -and ((Get-Item $OutFile).Length -gt 0)) { break }
    }
    Start-Sleep -Milliseconds 300
    Unregister-ScheduledTask -TaskName 'AsusFanGuardProbeTmp' -Confirm:$false -ErrorAction SilentlyContinue
}

# ---- 1. SYSTEM 权限只读探测 ----
Write-Step '以 SYSTEM 权限探测风扇控制接口（只读，不会改动风扇）'
$probeFile = Join-Path $dir 'probe.txt'
Remove-Item $probeFile -ErrorAction SilentlyContinue
Invoke-AsSystemProbe -OutFile $probeFile
$probeText = @()
if (Test-Path $probeFile) {
    $probeText = Get-Content $probeFile -Encoding UTF8
    Remove-Item $probeFile -ErrorAction SilentlyContinue
}
if ($probeText.Count -gt 0) {
    $probeText | ForEach-Object { Write-Host ("    " + $_) -ForegroundColor Gray }
} else {
    Write-Host '    (探测程序没有输出，可能被安全软件拦截或任务计划执行异常)' -ForegroundColor Yellow
}

$fanCount = 0
$cpuTemp = -1
foreach ($line in $probeText) {
    if ($line -match '^fanCount=(-?\d+)') { $fanCount = [int]$Matches[1] }
    if ($line -match '^cpuTemp=(-?\d+)') { $cpuTemp = [int]$Matches[1] }
}

if ($fanCount -gt 0) {
    Write-Host ("[探测] 通过：检测到 " + $fanCount + " 个风扇，CPU " + $cpuTemp + "°C，风扇控制接口可用") -ForegroundColor Green
} else {
    Write-Host '[探测] 未通过：读不到风扇接口（fanCount <= 0）' -ForegroundColor Yellow
    Write-Host '       常见原因：未安装/版本不匹配的 ASUS System Control Interface v3 驱动，或该机型 EC 不支持此接口。'
    Write-Host '       可尝试：在设备管理器检查 Asus System Control Interface v3；安装/更新 MyASUS 与 Armoury Crate 后再试。'
}
if ($ProbeOnly) { exit 0 }
if (($fanCount -le 0) -and (-not $Force)) {
    Fail '探测未通过，已中止安装。若确认要继续可加 -Force 参数（但风扇控制大概率无效）。'
}

# ---- 2. 注册守护任务（SYSTEM 开机启动）----
Write-Step '注册守护任务 AsusFanGuard（SYSTEM / 开机启动）'
$daemonExe = Join-Path $dir 'FanGuard.exe'
$act = New-ScheduledTaskAction -Execute $daemonExe -WorkingDirectory $dir
$trig = New-ScheduledTaskTrigger -AtStartup
$set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
$pri = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName 'AsusFanGuard' -Action $act -Trigger $trig -Settings $set -Principal $pri -Description 'ASUS TUF/TianXuan fan guard: manual low PWM with temperature fallback to BIOS auto' -Force | Out-Null
Stop-ScheduledTask -TaskName 'AsusFanGuard' -ErrorAction SilentlyContinue
Get-Process FanGuard -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 600
Start-ScheduledTask -TaskName 'AsusFanGuard'
Start-Sleep -Seconds 5

$statusPath = Join-Path $dir 'status.json'
if (Test-Path $statusPath) {
    try {
        $j = Get-Content $statusPath -Raw -Encoding UTF8 | ConvertFrom-Json
        Write-Host ("[守护] 运行中：模式 " + $j.mode + "，占空比 " + $j.pct + "%，CPU " + $j.cpu + "°C，风扇 " + ($j.fans -join '/') + " RPM") -ForegroundColor Green
    } catch {
        Write-Host '[守护] 已启动（状态文件已生成）' -ForegroundColor Green
    }
} else {
    Write-Host '[守护] 任务已启动，但暂未生成 status.json；可查看 fangard.log 了解原因' -ForegroundColor Yellow
}

if ($NoStartup) {
    Write-Host '[托盘] 已跳过 TempTray 自启与启动 (-NoStartup)'
} else {
    # ---- 3. 托盘程序自启 + 以普通权限启动 ----
    Write-Step '配置 TempTray 托盘程序（开机自启 / 普通权限运行 / 任务栏常驻）'
    $trayExe = Join-Path $dir 'TempTray.exe'
    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'TempTray' -Value ('"' + $trayExe + '"') -Type String

    Get-Process TempTray -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
    $user = "$env:USERDOMAIN\$env:USERNAME"
    $uAct = New-ScheduledTaskAction -Execute $trayExe -WorkingDirectory $dir
    $uPri = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
    $uSet = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries
    Unregister-ScheduledTask -TaskName 'TempTrayUserRunTmp' -Confirm:$false -ErrorAction SilentlyContinue
    Register-ScheduledTask -TaskName 'TempTrayUserRunTmp' -Action $uAct -Principal $uPri -Settings $uSet -Force | Out-Null
    Start-ScheduledTask -TaskName 'TempTrayUserRunTmp'
    Start-Sleep -Seconds 3
    Unregister-ScheduledTask -TaskName 'TempTrayUserRunTmp' -Confirm:$false -ErrorAction SilentlyContinue

    # ---- 4. Win11 托盘图标常驻 ----
    function Get-TrayIconKeys([string]$exePath) {
        $r = @()
        Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | ForEach-Object {
            $p = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
            if ($p.ExecutablePath -and ($p.ExecutablePath -ieq $exePath)) { $r += $_ }
        }
        return $r
    }
    function Restart-ExplorerOnce {
        Get-Process explorer -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe }
        Start-Sleep -Seconds 2
    }

    $keys = @()
    $deadline = (Get-Date).AddSeconds(6)
    while ((Get-Date) -lt $deadline) {
        $keys = @(Get-TrayIconKeys $trayExe)
        if ($keys.Count -gt 0) { break }
        Start-Sleep -Milliseconds 400
    }
    if ($keys.Count -eq 0 -and $RestartExplorer) {
        Restart-ExplorerOnce
        $deadline = (Get-Date).AddSeconds(8)
        while ((Get-Date) -lt $deadline) {
            $keys = @(Get-TrayIconKeys $trayExe)
            if ($keys.Count -gt 0) { break }
            Start-Sleep -Milliseconds 400
        }
    }

    $promoted = $false
    if ($keys.Count -gt 0) {
        foreach ($k in $keys) {
            Set-ItemProperty -Path $k.PSPath -Name IsPromoted -Value 1 -Type DWord
            Write-Host ('[托盘] 已设置任务栏常驻显示（key ' + $k.PSChildName + '）')
        }
        $promoted = $true
    } else {
        Write-Host '[托盘] 暂未找到该图标的通知区域设置项；若任务栏未显示温度图标，可在 设置 -> 个性化 -> 任务栏 -> 其他系统托盘图标 中开启。' -ForegroundColor Yellow
    }
    if ($RestartExplorer) {
        if ($promoted) {
            Restart-ExplorerOnce
            Write-Host '[托盘] 已重启资源管理器使常驻设置生效'
        }
    } elseif ($promoted) {
        Write-Host '[托盘] 若任务栏暂未出现温度图标，重启一次资源管理器或注销重登即可。'
    }
}

Write-Host ''
Write-Host '安装完成。' -ForegroundColor Green
Write-Host '  日常使用：单击任务栏右下角的温度图标（如 C48/G39）即可打开悬浮面板；请勿直接双击 FanGuard.exe，它已在后台以 SYSTEM 计划任务运行。' -ForegroundColor Green
Write-Host ("  配置文件：" + (Join-Path $dir 'fanguard.ini') + "（修改后重启 AsusFanGuard 任务生效，如 LowPercent 各机型需按实测调整）")
Write-Host ("  运行日志：" + (Join-Path $dir 'fangard.log'))
Write-Host ("  状态文件：" + (Join-Path $dir 'status.json'))
Write-Host '  卸载方法：双击 卸载.bat，或执行 powershell -ExecutionPolicy Bypass -File ".\uninstall.ps1"'
exit 0
