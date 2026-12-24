# AsusFanGuard 安装脚本（交互 CLI / Setup.exe 安装引擎）
# 用法（普通 PowerShell 即可，脚本会自动请求管理员权限）：
#   powershell -ExecutionPolicy Bypass -File ".\install.ps1"
#   powershell -ExecutionPolicy Bypass -File ".\install.ps1" -ProbeOnly
# 常用参数：
#   -ProbeOnly        只做驱动检查与 SYSTEM 只读探测，不安装（兼容旧用法）
#   -CheckOnly        只做环境检查并输出检测标记（Setup.exe 环境检测页使用）
#   -Force            探测未通过也继续安装（不推荐）
#   -NoStartup        不写入 TempTray 开机自启（旧行为：同时不启动托盘，除非另指定 -NoLaunch）
#   -NoLaunch         不启动托盘程序（仍可写入开机自启）
#   -RestartExplorer  安装后以普通用户令牌重启一次资源管理器，让托盘图标常驻立即生效
#   -LowPercent N     手动低转速占空比（1-100，GUI 推荐 10-40）
#   -Style ring|ticks 面板样式
#   -CpuHighC/-GpuHighC/-CpuResumeC/-GpuResumeC/-ResumePolls  温度保护与恢复阈值
#   -InstallDir PATH  程序安装目录（默认 %ProgramFiles%\AsusFanGuard）
#   -DataDir PATH     运行数据目录（默认 %ProgramData%\AsusFanGuard）
#   -LogPath PATH     日志文件（默认 %TEMP%\AsusFanGuard-install.log）
#   -Silent           不暂停、少输出（Setup.exe 调用）
[CmdletBinding()]
param(
    [switch]$ProbeOnly,
    [switch]$CheckOnly,
    [switch]$Force,
    [switch]$NoStartup,
    [switch]$NoLaunch,
    [switch]$RestartExplorer,
    [ValidateRange(0, 100)][int]$LowPercent = 0,
    [ValidateSet('ring', 'ticks')][string]$Style = '',
    [ValidateRange(0, 120)][int]$CpuHighC = 0,
    [ValidateRange(0, 120)][int]$GpuHighC = 0,
    [ValidateRange(0, 120)][int]$CpuResumeC = 0,
    [ValidateRange(0, 120)][int]$GpuResumeC = 0,
    [ValidateRange(0, 60)][int]$ResumePolls = 0,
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

if (-not $LogPath) { $LogPath = Join-Path $env:TEMP 'AsusFanGuard-install.log' }
if (-not $InstallDir) { $InstallDir = Join-Path $env:ProgramFiles 'AsusFanGuard' }
if (-not $DataDir) { $DataDir = Join-Path $env:ProgramData 'AsusFanGuard' }
$InstallDir = Normalize-Dir $InstallDir
$DataDir = Normalize-Dir $DataDir
$AppDataDir = Normalize-Dir (Join-Path $env:APPDATA 'AsusFanGuard')

# ---- 自提权（#3：提权逻辑收敛在脚本内，bat 只负责调用）----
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

# ---- 日志（#3：Start-Transcript 写固定日志，失败也能回看原因）----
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

function Check([string]$key, [string]$status, [string]$title, [string]$detail) {
    $d = ($detail -replace '[\r\n|]+', ' ')
    Emit ('check|' + $key + '|' + $status + '|' + $title + '|' + $d)
}

function Get-InteractiveUser {
    try {
        $u = (Get-CimInstance Win32_ComputerSystem -ErrorAction SilentlyContinue).UserName
        if ($u) { return $u }
    } catch { }
    return ($env:USERDOMAIN + '\' + $env:USERNAME)
}

function Find-DriverDll {
    try {
        $items = @(Get-ChildItem -Path (Join-Path $env:SystemRoot 'System32\DriverStore\FileRepository\asussci2.inf_amd64_*\ASUSSystemAnalysis\AsusWinIO64.dll') -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
        if ($items.Count -gt 0) { return $items[0].FullName }
    } catch { }
    return $null
}

function Get-AsusDriverInfo {
    $result = @{ Found = $false; Text = '' }
    try {
        $sc = Get-PnpDevice -Class System -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'ASUS System Control Interface' } | Select-Object -First 1
        if ($sc) {
            $ver = (Get-PnpDeviceProperty -InstanceId $sc.InstanceId -KeyName 'DEVPKEY_Device_DriverVersion' -ErrorAction SilentlyContinue).Data
            $result.Found = $true
            $result.Text = ($sc.FriendlyName + '，版本 ' + $ver + '，状态 ' + $sc.Status)
        }
    } catch { }
    return $result
}

function Set-IniValue([string]$path, [string]$key, [string]$value) {
    $lines = @()
    if (Test-Path -LiteralPath $path) { $lines = @(Get-Content -LiteralPath $path -Encoding UTF8) }
    $found = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = [string]$lines[$i]
        if ($line -match ('^\s*' + [Regex]::Escape($key) + '\s*=')) { $lines[$i] = $key + '=' + $value; $found = $true; break }
    }
    if (-not $found) { $lines += ($key + '=' + $value) }
    $enc = New-Object System.Text.UTF8Encoding($false)
    [IO.File]::WriteAllLines($path, [string[]]$lines, $enc)
}

function Set-RestrictedAcl([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { New-Item -ItemType Directory -Path $path -Force | Out-Null }
    # 先把目录及子项重置为默认继承，再只对目录设置受限 ACL（SYSTEM/Administrators 完全控制，Users 只读），
    # 最后让所有子项重新继承目录 ACL。不要对子项直接套用 (OI)(CI) 授权，否则会留下空 DACL。
    & icacls.exe $path /reset /T /C /Q 2>$null | Out-Null
    $out = & icacls.exe $path /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' /C /Q 2>&1
    if ($LASTEXITCODE -ne 0) { throw ('设置目录权限失败（' + $path + '）：' + (@($out) -join ' ')) }
    $children = @(Get-ChildItem -LiteralPath $path -Force -ErrorAction SilentlyContinue)
    if ($children.Count -gt 0) {
        & icacls.exe (Join-Path $path '*') /reset /T /C /Q 2>$null | Out-Null
    }
}

function Resolve-TrayIconPath([string]$p) {
    if (-not $p) { return '' }
    $r = $p
    # Win11 有时把 Program Files 下的 exe 记成 {FOLDERID_ProgramFiles}\...
    if ($r -match '^\{6D809377-6AF0-444B-8957-A3773F02200E\}\\(.*)$') {
        $r = Join-Path $env:ProgramFiles $Matches[1]
    } elseif ($r -match '^\{905e63b6-c1bf-494e-b29c-65b732d3d21a\}\\(.*)$' -and ${env:ProgramFiles(x86)}) {
        $r = Join-Path ${env:ProgramFiles(x86)} $Matches[1]
    }
    return $r
}

function Get-TrayIconKeys([string]$exePath) {
    $r = @()
    try {
        Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | ForEach-Object {
            $p = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
            if ($p.ExecutablePath) {
                $rp = Resolve-TrayIconPath ([string]$p.ExecutablePath)
                if ($rp -ieq $exePath) { $r += $_ }
            }
        }
    } catch { }
    return $r
}

function Restart-ExplorerAsUser {
    # 管理员进程直接 Start-Process explorer.exe 会让资源管理器以高权限运行。
    # 正常流程：结束 explorer 后由 Winlogon（AutoRestartShell）以当前用户普通令牌自动重启外壳，
    # 不会打开额外的“主文件夹”窗口；千万不要在自动重启完成后再手动启动 explorer.exe，
    # 否则外壳已在运行时再次启动 explorer.exe 会弹出一个文件资源管理器窗口。
    $ex = Join-Path $env:SystemRoot 'explorer.exe'
    $oldProcs = @(Get-Process explorer -ErrorAction SilentlyContinue)
    $oldPids = @($oldProcs | ForEach-Object { $_.Id })
    $restarted = $false
    if ($oldPids.Count -gt 0) {
        try { $oldProcs | Stop-Process -Force -ErrorAction SilentlyContinue } catch { }
        $deadline = (Get-Date).AddSeconds(8)
        while ((Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 250
            $procs = @(Get-Process explorer -ErrorAction SilentlyContinue)
            $fresh = @($procs | Where-Object { $oldPids -notcontains $_.Id })
            if ($fresh.Count -gt 0) { $restarted = $true; break }
        }
    }
    if (-not $restarted) {
        # 极少数关闭了 AutoRestartShell 或 explorer 本来就没运行：用当前用户 Interactive/Limited 临时任务兜底启动。
        $taskUser = Get-InteractiveUser
        try {
            $ea = New-ScheduledTaskAction -Execute $ex
            $ep = New-ScheduledTaskPrincipal -UserId $taskUser -LogonType Interactive -RunLevel Limited
            $es = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries
            Unregister-ScheduledTask -TaskName 'FanGuardExplorerTmp' -Confirm:$false -ErrorAction SilentlyContinue
            Register-ScheduledTask -TaskName 'FanGuardExplorerTmp' -Action $ea -Principal $ep -Settings $es -Force | Out-Null
            Start-ScheduledTask -TaskName 'FanGuardExplorerTmp'
            Start-Sleep -Seconds 3
            Unregister-ScheduledTask -TaskName 'FanGuardExplorerTmp' -Confirm:$false -ErrorAction SilentlyContinue
        } catch { }
    }
    Start-Sleep -Milliseconds 1000
}

function Invoke-SystemProbe {
    param([string]$ExePath, [string]$DllPath, [int]$WaitSeconds = 8)
    # 临时探测目录放在 ProgramData 下并收紧 ACL，避免 SYSTEM 执行用户可写目录中的程序；
    # 新复制出来的 exe/dll 可能被杀软短暂扫描导致首次启动/DLL 加载失败，因此带一次重试。
    $probeParent = Join-Path $env:ProgramData 'AsusFanGuard'
    $parentExisted = Test-Path -LiteralPath $probeParent
    if (-not $parentExisted) { New-Item -ItemType Directory -Path $probeParent -Force | Out-Null }
    $staging = Join-Path $probeParent ('.probe_' + [Guid]::NewGuid().ToString('N'))
    $outFile = Join-Path $staging 'probe.txt'
    $r = @{ Ok = $false; Error = ''; Fields = @{}; Lines = @() }
    try {
        New-Item -ItemType Directory -Path $staging -Force | Out-Null
        & icacls.exe $staging /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' /C /Q 2>$null | Out-Null
        Copy-Item -LiteralPath $ExePath -Destination (Join-Path $staging 'FanGuard.exe') -Force
        Copy-Item -LiteralPath $DllPath -Destination (Join-Path $staging 'AsusWinIO64.dll') -Force
        $exe = Join-Path $staging 'FanGuard.exe'
        $act = New-ScheduledTaskAction -Execute $exe -Argument ('--probe "' + $outFile + '"') -WorkingDirectory $staging
        $pri = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
        $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 1)

        $lastNoOutput = $false
        for ($attempt = 1; $attempt -le 2; $attempt++) {
            $lastNoOutput = $false
            Remove-Item -LiteralPath $outFile -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 600
            Unregister-ScheduledTask -TaskName 'AsusFanGuardProbeTmp' -Confirm:$false -ErrorAction SilentlyContinue
            Register-ScheduledTask -TaskName 'AsusFanGuardProbeTmp' -Action $act -Principal $pri -Settings $set -Force | Out-Null
            Start-ScheduledTask -TaskName 'AsusFanGuardProbeTmp'
            $deadline = (Get-Date).AddSeconds($WaitSeconds)
            while ((Get-Date) -lt $deadline) {
                Start-Sleep -Milliseconds 200
                if ((Test-Path -LiteralPath $outFile) -and ((Get-Item -LiteralPath $outFile).Length -gt 0)) { break }
            }
            Start-Sleep -Milliseconds 250
            Stop-ScheduledTask -TaskName 'AsusFanGuardProbeTmp' -ErrorAction SilentlyContinue
            Unregister-ScheduledTask -TaskName 'AsusFanGuardProbeTmp' -Confirm:$false -ErrorAction SilentlyContinue
            if (Test-Path -LiteralPath $outFile) {
                $lines = @(Get-Content -LiteralPath $outFile -Encoding UTF8)
                $rawText = ($lines -join "`n")
                $dllLoadFailed = ($rawText -match 'error=.*AsusWinIO64\.dll')
                if ($dllLoadFailed -and $attempt -lt 2) { continue }
                $r.Lines = $lines
                foreach ($line in $lines) {
                    $idx = ([string]$line).IndexOf('=')
                    if ($idx -gt 0) {
                        $k = ([string]$line).Substring(0, $idx).Trim()
                        $v = ([string]$line).Substring($idx + 1).Trim()
                        $r.Fields[$k] = $v
                    }
                }
                $r.Ok = $true
                break
            } else {
                $lastNoOutput = $true
                if ($attempt -lt 2) { continue }
            }
        }
        if (-not $r.Ok) {
            if ($lastNoOutput) { $r.Error = '探测程序没有输出，可能被安全软件拦截或任务计划服务异常' }
        }
    } catch {
        $r.Error = $_.Exception.Message
    } finally {
        try { Stop-ScheduledTask -TaskName 'AsusFanGuardProbeTmp' -ErrorAction SilentlyContinue } catch { }
        try { Unregister-ScheduledTask -TaskName 'AsusFanGuardProbeTmp' -Confirm:$false -ErrorAction SilentlyContinue } catch { }
        Start-Sleep -Milliseconds 200
        try { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue } catch { }
        if (-not $parentExisted) {
            try {
                if (@(Get-ChildItem -LiteralPath $probeParent -Force -ErrorAction SilentlyContinue).Count -eq 0) { Remove-Item -LiteralPath $probeParent -Force -ErrorAction SilentlyContinue }
            } catch { }
        }
    }
    return $r
}

function Invoke-EnvironmentChecks {
    $allOk = $true
    Check 'admin' 'ok' '管理员权限' '已以管理员身份运行'

    $is64 = $false
    try { $is64 = [Environment]::Is64BitOperatingSystem } catch { }
    if ($is64) {
        $osName = 'Windows x64'
        try {
            $v = [Environment]::OSVersion.Version
            $verText = '10'
            if ($v.Build -ge 22000) { $verText = '11' } elseif ($v.Major -lt 10) { $verText = [string]$v.Major }
            $osName = 'Windows ' + $verText + ' x64'
        } catch { }
        Check 'arch' 'ok' '64 位 Windows / .NET' ($osName + ' · .NET Framework 4.x')
    } else {
        Check 'arch' 'fail' '64 位 Windows / .NET' '仅支持 64 位 Windows'
        $allOk = $false
    }

    $drv = Get-AsusDriverInfo
    if ($drv.Found) {
        Check 'driver' 'ok' 'ASUS System Control Interface' $drv.Text
    } else {
        Check 'driver' 'warn' 'ASUS System Control Interface' '未检测到 ASUS System Control Interface v3（通常随 MyASUS / Armoury Crate 安装）'
    }

    $srcDll = Join-Path $scriptDir 'AsusWinIO64.dll'
    $dll = $null
    $dllSource = ''
    if (Test-Path -LiteralPath $srcDll) { $dll = $srcDll; $dllSource = '程序目录内置' }
    else {
        $found = Find-DriverDll
        if ($found) { $dll = $found; $dllSource = '华硕驱动目录' }
    }
    if ($dll) {
        Check 'dll' 'ok' 'AsusWinIO64.dll' ('已找到（' + $dllSource + '）：' + $dll)
    } else {
        Check 'dll' 'fail' 'AsusWinIO64.dll' '未找到：请先安装 MyASUS / Armoury Crate（ASUS System Control Interface v3），或把 64 位 AsusWinIO64.dll 放到程序目录后重试'
        $allOk = $false
    }

    $probeExe = Join-Path $scriptDir 'FanGuard.exe'
    if (-not (Test-Path -LiteralPath $probeExe)) {
        Check 'probe' 'fail' 'SYSTEM 只读探测' '缺少 FanGuard.exe，请重新解压完整安装包'
        Emit 'probe|fanCount=0|fan0=|fan1=|cpu=-1|gpu=-1|model=|bios=|error=missing FanGuard.exe|hint='
        $allOk = $false
        return @{ Ok = $allOk; FanCount = -1; Cpu = -1; Gpu = -1; Fan0 = ''; Fan1 = ''; Model = ''; Bios = ''; Error = 'missing FanGuard.exe'; Hint = '' }
    }
    if (-not $dll) {
        Check 'probe' 'fail' 'SYSTEM 只读探测' '缺少 AsusWinIO64.dll，无法探测'
        Emit 'probe|fanCount=0|fan0=|fan1=|cpu=-1|gpu=-1|model=|bios=|error=missing dll|hint='
        $allOk = $false
        return @{ Ok = $allOk; FanCount = -1; Cpu = -1; Gpu = -1; Fan0 = ''; Fan1 = ''; Model = ''; Bios = ''; Error = 'missing dll'; Hint = '' }
    }

    $pr = Invoke-SystemProbe -ExePath $probeExe -DllPath $dll
    $fanCount = -1; $cpu = -1; $gpu = -1
    $f0 = ''; $f1 = ''; $model = ''; $bios = ''; $err = ''; $hint = ''
    if ($pr.Ok) {
        $f = $pr.Fields
        if ($f.ContainsKey('fanCount')) { try { $fanCount = [int]$f['fanCount'] } catch { } }
        if ($f.ContainsKey('cpuTemp')) { try { $cpu = [int]$f['cpuTemp'] } catch { } }
        if ($f.ContainsKey('gpuTemp')) { try { $gpu = [int]$f['gpuTemp'] } catch { } }
        if ($f.ContainsKey('fan0Rpm')) { $f0 = [string]$f['fan0Rpm'] }
        if ($f.ContainsKey('fan1Rpm')) { $f1 = [string]$f['fan1Rpm'] }
        if ($f.ContainsKey('model')) { $model = [string]$f['model'] }
        if ($f.ContainsKey('bios')) { $bios = [string]$f['bios'] }
        if ($f.ContainsKey('error')) { $err = [string]$f['error'] }
        if ($f.ContainsKey('hint')) { $hint = [string]$f['hint'] }
    } else { $err = [string]$pr.Error }

    $cleanErr = ($err -replace '[|\r\n]', ' ')
    $cleanHint = ($hint -replace '[|\r\n]', ' ')
    $cleanModel = ($model -replace '[|\r\n]', ' ')
    $cleanBios = ($bios -replace '[|\r\n]', ' ')
    Emit ('probe|fanCount=' + $fanCount + '|fan0=' + $f0 + '|fan1=' + $f1 + '|cpu=' + $cpu + '|gpu=' + $gpu + '|model=' + $cleanModel + '|bios=' + $cleanBios + '|error=' + $cleanErr + '|hint=' + $cleanHint)

    if ($pr.Ok -and $fanCount -gt 0) {
        $gpuText = '--'
        if ($gpu -ge 0) { $gpuText = ($gpu.ToString() + '°C') }
        $detail = ($fanCount.ToString() + ' 个风扇 · CPU ' + $cpu + '°C · GPU ' + $gpuText + ' · 风扇 ' + $f0 + '/' + $f1 + ' RPM')
        if ($model) { $detail += ' · ' + $model }
        if ($bios) { $detail += ' · BIOS ' + $bios }
        Check 'probe' 'ok' 'SYSTEM 只读探测' $detail
    } else {
        $why = ''
        if (-not $pr.Ok) { $why = $err }
        elseif ($err) { $why = $err }
        elseif ($fanCount -le 0) { $why = '读不到风扇接口（fanCount = ' + $fanCount + '）' }
        if ($hint) { $why = $why + '。' + $hint }
        if (-not $why) { $why = '探测未通过' }
        Check 'probe' 'fail' 'SYSTEM 只读探测' $why
        if (-not $Force) { $allOk = $false }
    }

    return @{ Ok = $allOk; FanCount = $fanCount; Cpu = $cpu; Gpu = $gpu; Fan0 = $f0; Fan1 = $f1; Model = $model; Bios = $bios; Error = $err; Hint = $hint }
}

function Install-Full {
    $required = @('FanGuard.exe', 'TempTray.exe', 'fanguard.ini', 'temptray.ini')
    foreach ($f in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $scriptDir $f))) {
            throw ('安装目录缺少文件：' + $f + '（请把整个安装包完整解压后再运行，或先运行 build.ps1）')
        }
    }

    Stage 'env' 'start' '检查运行环境并做 SYSTEM 只读探测'
    $chk = Invoke-EnvironmentChecks
    if (-not $chk.Ok) {
        if ($Force) { Stage 'env' 'warn' '探测未通过，按 -Force 参数继续安装' }
        else {
            Stage 'env' 'fail' '环境检测未通过，已中止安装'
            throw '环境检测未通过（请查看日志中的检测结果）'
        }
    } else {
        Stage 'env' 'ok' '环境检测通过'
    }

    # ---- 停止旧版本并记录旧安装位置，供迁移与清理 ----
    Stage 'stop-old' 'start' '停止旧版本的守护任务与托盘程序'
    $oldDirs = @()
    try {
        $oldTask = Get-ScheduledTask -TaskName 'AsusFanGuard' -ErrorAction SilentlyContinue
        if ($oldTask) {
            foreach ($a in @($oldTask.Actions)) {
                if ($a.Execute) {
                    $d = Split-Path -Parent $a.Execute
                    if ($d) { $oldDirs += $d }
                }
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

    try { Stop-ScheduledTask -TaskName 'AsusFanGuard' -ErrorAction SilentlyContinue } catch { }
    foreach ($pn in @('FanGuard', 'TempTray')) {
        try { Get-Process $pn -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue } catch { }
    }
    foreach ($tn in @('AsusFanGuardProbeTmp', 'TempTrayUserRunTmp', 'AsusFanGuardAutoTmp', 'FanGuardExplorerTmp')) {
        try { Unregister-ScheduledTask -TaskName $tn -Confirm:$false -ErrorAction SilentlyContinue } catch { }
    }
    Start-Sleep -Milliseconds 600
    $oldNote = ''
    if ($oldDirs.Count -gt 0) { $oldNote = '；检测到旧目录：' + ($oldDirs -join '；') }
    Stage 'stop-old' 'ok' ('已停止旧版本进程与服务' + $oldNote)

    # ---- 复制程序文件（二进制位于仅管理员可写的安装目录）----
    Stage 'install-files' 'start' '复制程序文件到安装目录'
    $srcNorm = Normalize-Dir $scriptDir
    $sameDir = ($srcNorm -ieq $InstallDir)
    if (-not (Test-Path -LiteralPath $InstallDir)) { New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null }
    if (-not $sameDir) {
        foreach ($n in @('FanGuard.exe', 'TempTray.exe', 'uninstall.ps1', 'Uninstall.exe', 'LICENSE', '安装说明.txt', 'README.md', 'SECURITY.md')) {
            $s = Join-Path $scriptDir $n
            if (Test-Path -LiteralPath $s) { Copy-Item -LiteralPath $s -Destination (Join-Path $InstallDir $n) -Force }
        }
    }
    $dstDll = Join-Path $InstallDir 'AsusWinIO64.dll'
    $srcDllLocal = Join-Path $scriptDir 'AsusWinIO64.dll'
    if ($sameDir -and (Test-Path -LiteralPath $dstDll)) {
        # 同目录安装，DLL 已就位
    } elseif (Test-Path -LiteralPath $srcDllLocal) {
        if ($srcDllLocal -ine $dstDll) { Copy-Item -LiteralPath $srcDllLocal -Destination $dstDll -Force }
    } else {
        $drvDll = Find-DriverDll
        if ($drvDll) { Copy-Item -LiteralPath $drvDll -Destination $dstDll -Force }
        elseif (-not (Test-Path -LiteralPath $dstDll)) { throw '缺少 AsusWinIO64.dll，无法继续安装' }
    }
    if (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'FanGuard.exe'))) { throw '复制失败：安装目录缺少 FanGuard.exe' }
    if (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'TempTray.exe'))) { throw '复制失败：安装目录缺少 TempTray.exe' }
    Stage 'install-files' 'ok' ('已复制到 ' + $InstallDir)

    # ---- 写入配置（数据在 ProgramData，托盘配置在用户 AppData）----
    Stage 'config' 'start' '写入配置文件'
    if (-not (Test-Path -LiteralPath $DataDir)) { New-Item -ItemType Directory -Path $DataDir -Force | Out-Null }
    if (-not (Test-Path -LiteralPath $AppDataDir)) { New-Item -ItemType Directory -Path $AppDataDir -Force | Out-Null }
    $iniPath = Join-Path $DataDir 'fanguard.ini'
    $trayIni = Join-Path $AppDataDir 'temptray.ini'
    if (-not (Test-Path -LiteralPath $iniPath)) {
        $migrated = $false
        foreach ($od in $oldDirs) {
            $cand = Join-Path $od 'fanguard.ini'
            if (Test-Path -LiteralPath $cand) { Copy-Item -LiteralPath $cand -Destination $iniPath -Force; $migrated = $true; break }
        }
        if (-not $migrated) { Copy-Item -LiteralPath (Join-Path $scriptDir 'fanguard.ini') -Destination $iniPath -Force }
    }
    if (-not (Test-Path -LiteralPath $trayIni)) {
        $migratedTray = $false
        foreach ($od in $oldDirs) {
            $cand = Join-Path $od 'temptray.ini'
            if (Test-Path -LiteralPath $cand) { Copy-Item -LiteralPath $cand -Destination $trayIni -Force; $migratedTray = $true; break }
        }
        if (-not $migratedTray) { Copy-Item -LiteralPath (Join-Path $scriptDir 'temptray.ini') -Destination $trayIni -Force }
    }
    $statePath = Join-Path $DataDir 'fangard.state'
    if (-not (Test-Path -LiteralPath $statePath)) {
        foreach ($od in $oldDirs) {
            $cand = Join-Path $od 'fangard.state'
            if (Test-Path -LiteralPath $cand) { Copy-Item -LiteralPath $cand -Destination $statePath -Force; break }
        }
    }
    if ($LowPercent -gt 0) { Set-IniValue $iniPath 'LowPercent' ([string]$LowPercent) }
    if ($CpuHighC -gt 0) { Set-IniValue $iniPath 'CpuHighC' ([string]$CpuHighC) }
    if ($GpuHighC -gt 0) { Set-IniValue $iniPath 'GpuHighC' ([string]$GpuHighC) }
    if ($CpuResumeC -gt 0) { Set-IniValue $iniPath 'CpuResumeC' ([string]$CpuResumeC) }
    if ($GpuResumeC -gt 0) { Set-IniValue $iniPath 'GpuResumeC' ([string]$GpuResumeC) }
    if ($ResumePolls -gt 0) { Set-IniValue $iniPath 'ResumePolls' ([string]$ResumePolls) }
    if ($Style) { Set-IniValue $trayIni 'Style' $Style }
    Stage 'config' 'ok' ('配置：' + $iniPath + '；托盘配置：' + $trayIni)

    # ---- 目录权限：SYSTEM/Administrators 完全控制，Users 只读（#2）----
    Stage 'acl' 'start' '收紧目录权限（普通用户不可写入）'
    Set-RestrictedAcl $InstallDir
    Set-RestrictedAcl $DataDir
    try {
        $curUser = $env:USERDOMAIN + '\' + $env:USERNAME
        & icacls.exe $AppDataDir /grant ($curUser + ':(OI)(CI)F') /T /C /Q 2>$null | Out-Null
    } catch { }
    Stage 'acl' 'ok' '程序与数据目录仅管理员/SYSTEM 可写，普通用户仅可读取'

    # ---- 注册 SYSTEM 守护任务 ----
    Stage 'task' 'start' '注册 SYSTEM 守护任务'
    $daemonExe = Join-Path $InstallDir 'FanGuard.exe'
    $act = New-ScheduledTaskAction -Execute $daemonExe -WorkingDirectory $InstallDir
    $trig = New-ScheduledTaskTrigger -AtStartup
    $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
    $pri = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    Register-ScheduledTask -TaskName 'AsusFanGuard' -Action $act -Trigger $trig -Settings $set -Principal $pri -Description 'ASUS TUF/TianXuan fan guard: manual low PWM with temperature fallback to BIOS auto' -Force | Out-Null
    Stage 'task' 'ok' ('任务已注册：' + $daemonExe)

    Stage 'wait-status' 'start' '启动守护进程并等待运行状态'
    $statusPath = Join-Path $DataDir 'status.json'
    $statusText = ''
    $j = $null
    $statusOk = $false
    Start-Sleep -Milliseconds 500
    # 新复制的 exe 可能被杀软短暂扫描占用，任务首次启动可能失败（0x80070020），因此重试启动。
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        Remove-Item -LiteralPath $statusPath -ErrorAction SilentlyContinue
        try { Start-ScheduledTask -TaskName 'AsusFanGuard' -ErrorAction Stop } catch { }
        $waitDeadline = (Get-Date).AddSeconds(7)
        $sawProc = $false
        while ((Get-Date) -lt $waitDeadline) {
            Start-Sleep -Milliseconds 350
            if (Get-Process FanGuard -ErrorAction SilentlyContinue) { $sawProc = $true }
            if (Test-Path -LiteralPath $statusPath) {
                $statusText = Get-Content -LiteralPath $statusPath -Raw -Encoding UTF8 -ErrorAction SilentlyContinue
                if ($statusText) {
                    try {
                        $tryJson = $statusText | ConvertFrom-Json
                        if ([int]$tryJson.cpu -ge 0) { $j = $tryJson; $statusOk = $true; break }
                    } catch { }
                }
            }
        }
        if ($statusOk) { break }
        if ($sawProc) { break }
        if ($attempt -lt 3) {
            Write-Host '        （守护进程启动被延迟，可能是安全软件正在扫描新文件，正在重试…）' -ForegroundColor Yellow
            Start-Sleep -Milliseconds 1200
        }
    }
    if (-not $statusOk -and $statusText) {
        # 超时也保留最近一次可解析的状态，便于提示
        try { $j = $statusText | ConvertFrom-Json; $statusOk = $true } catch { }
    }
    if ($statusOk) {
        Stage 'wait-status' 'ok' ('守护运行中：模式 ' + $j.mode + '，占空比 ' + $j.pct + '%，CPU ' + $j.cpu + '°C，风扇 ' + (@($j.fans) -join '/') + ' RPM')
    } else {
        $proc = Get-Process FanGuard -ErrorAction SilentlyContinue
        $logFile = Join-Path $DataDir 'fangard.log'
        $logTail = ''
        try {
            if (Test-Path -LiteralPath $logFile) {
                $tailLines = @(Get-Content -LiteralPath $logFile -Encoding UTF8 -ErrorAction SilentlyContinue | Select-Object -Last 3)
                $logTail = ($tailLines -join ' / ')
            }
        } catch { }
        if (-not $proc) {
            $m = '守护进程未运行'
            if ($logTail) { $m += '：' + $logTail }
            Stage 'wait-status' 'fail' $m
            throw ($m + '（日志：' + $logFile + '）')
        }
        Stage 'wait-status' 'warn' ('守护进程已运行，但暂未生成 status.json；可查看 ' + $logFile)
    }

    # ---- 托盘程序自启 + 以普通权限启动 + 任务栏常驻 ----
    $launchTray = -not $NoLaunch
    if ($NoStartup -and -not $PSBoundParameters.ContainsKey('NoLaunch')) { $launchTray = $false }
    $trayExe = Join-Path $InstallDir 'TempTray.exe'

    if ($NoStartup) {
        try { Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'TempTray' -ErrorAction SilentlyContinue } catch { }
        Stage 'tray' 'ok' '已跳过 TempTray 开机自启（-NoStartup）'
    } else {
        Stage 'tray' 'start' '写入开机自启'
        try {
            if (-not (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run')) { New-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Force | Out-Null }
            Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'TempTray' -Value ('"' + $trayExe + '"') -Type String
        } catch { throw ('写入开机自启失败：' + $_.Exception.Message) }
        Stage 'tray' 'ok' '已写入 HKCU Run 开机自启'
    }

    if (-not $launchTray) {
        Stage 'tray' 'ok' '未启动托盘程序（-NoLaunch）'
        Stage 'tray-promote' 'ok' '未启动托盘，跳过任务栏常驻设置'
    } else {
        Stage 'tray' 'start' '以普通用户权限启动托盘程序'
        try { Get-Process TempTray -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue } catch { }
        Start-Sleep -Milliseconds 400
        $taskUser = Get-InteractiveUser
        try {
            $uAct = New-ScheduledTaskAction -Execute $trayExe -WorkingDirectory $InstallDir
            $uPri = New-ScheduledTaskPrincipal -UserId $taskUser -LogonType Interactive -RunLevel Limited
            $uSet = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries
            Unregister-ScheduledTask -TaskName 'TempTrayUserRunTmp' -Confirm:$false -ErrorAction SilentlyContinue
            Register-ScheduledTask -TaskName 'TempTrayUserRunTmp' -Action $uAct -Principal $uPri -Settings $uSet -Force | Out-Null
            Start-ScheduledTask -TaskName 'TempTrayUserRunTmp'
        } catch {
            Stage 'tray' 'warn' ('以普通权限启动 TempTray 失败：' + $_.Exception.Message)
        }
        Start-Sleep -Seconds 3
        try { Unregister-ScheduledTask -TaskName 'TempTrayUserRunTmp' -Confirm:$false -ErrorAction SilentlyContinue } catch { }
        Stage 'tray' 'ok' '已以普通用户权限启动 TempTray'

        Stage 'tray-promote' 'start' '设置任务栏图标常驻'
        $promoted = $false
        $keys = @(Get-TrayIconKeys $trayExe)
        if ($keys.Count -eq 0) {
            $deadline = (Get-Date).AddSeconds(5)
            while ((Get-Date) -lt $deadline) {
                Start-Sleep -Milliseconds 400
                $keys = @(Get-TrayIconKeys $trayExe)
                if ($keys.Count -gt 0) { break }
            }
        }
        if ($keys.Count -gt 0) {
            foreach ($k in $keys) { try { Set-ItemProperty -Path $k.PSPath -Name IsPromoted -Value 1 -Type DWord } catch { } }
            $promoted = $true
        }
        if ($RestartExplorer) {
            Restart-ExplorerAsUser
            if (-not $promoted) {
                $deadline = (Get-Date).AddSeconds(8)
                while ((Get-Date) -lt $deadline) {
                    Start-Sleep -Milliseconds 400
                    $keys = @(Get-TrayIconKeys $trayExe)
                    if ($keys.Count -gt 0) { break }
                }
                if ($keys.Count -gt 0) {
                    foreach ($k in $keys) { try { Set-ItemProperty -Path $k.PSPath -Name IsPromoted -Value 1 -Type DWord } catch { } }
                    $promoted = $true
                }
            }
            if ($promoted) { Stage 'tray-promote' 'ok' '已设置任务栏常驻并重启资源管理器' }
            else { Stage 'tray-promote' 'warn' '未找到该图标的通知区域设置项；可在 设置 → 个性化 → 任务栏 → 其他系统托盘图标 中开启' }
        } else {
            if ($promoted) { Stage 'tray-promote' 'ok' '已设置任务栏常驻（如暂未显示，重启一次资源管理器或重新登录即可）' }
            else { Stage 'tray-promote' 'warn' '未找到该图标的通知区域设置项；可在 设置 → 个性化 → 任务栏 → 其他系统托盘图标 中开启' }
        }
    }

    # ---- 清理旧版本目录（不删除当前安装包所在目录）----
    Stage 'cleanup' 'start' '清理旧版本残留'
    $removed = @()
    $kept = @()
    # 先清理所有旧目录对应的任务栏通知区域记录（即使旧目录因是安装包来源而保留）
    foreach ($od in $oldDirs) {
        $odNormChk = Normalize-Dir ([string]$od)
        if (-not $odNormChk -or $odNormChk -ieq $InstallDir) { continue }
        try {
            Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | ForEach-Object {
                $p = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
                if ($p.ExecutablePath) {
                    $raw = [string]$p.ExecutablePath
                    $rp = Resolve-TrayIconPath $raw
                    if (($raw -like ($odNormChk + '\*')) -or ($rp -like ($odNormChk + '\*'))) {
                        Remove-Item -LiteralPath $_.PSPath -Recurse -Force -ErrorAction SilentlyContinue
                    }
                }
            }
        } catch { }
    }
    foreach ($od in $oldDirs) {
        $odNorm = Normalize-Dir ([string]$od)
        if (-not $odNorm) { continue }
        if ($odNorm -ieq $InstallDir) { continue }
        if ($odNorm -ieq $srcNorm) { $kept += ($odNorm + '（当前安装包所在目录，保留）'); continue }
        if ($srcNorm.StartsWith($odNorm + '\', [StringComparison]::OrdinalIgnoreCase)) { $kept += ($odNorm + '（包含当前安装包目录，保留）'); continue }
        if ($odNorm.Length -le 3) { continue }
        if (Test-Path -LiteralPath $odNorm) {
            $owned = ((Test-Path -LiteralPath (Join-Path $odNorm 'FanGuard.exe')) -or ($odNorm -ieq $legacyDefault))
            if (-not $owned) { continue }
            try {
                Set-Location -LiteralPath $env:SystemRoot
                & icacls.exe $odNorm /reset /T /C /Q 2>$null | Out-Null
                Remove-Item -LiteralPath $odNorm -Recurse -Force -ErrorAction Stop
                $removed += $odNorm
            } catch {
                if (Test-Path -LiteralPath $odNorm) { $kept += ($odNorm + '（未能删除，可能文件被占用）') } else { $removed += $odNorm }
            }
        }
    }
    if ($removed.Count -gt 0) { Stage 'cleanup' 'ok' ('已清理旧目录：' + ($removed -join '；')) }
    elseif ($kept.Count -gt 0) { Stage 'cleanup' 'warn' ('保留：' + ($kept -join '；')) }
    else { Stage 'cleanup' 'ok' '没有需要清理的旧版本' }

    # ---- 结果 ----
    Stage 'result' 'start' '完成安装'
    if ($statusOk) {
        Emit ('status|mode=' + $j.mode + '|pct=' + $j.pct + '|lowPct=' + $j.lowPct + '|cpu=' + $j.cpu + '|gpu=' + $j.gpu + '|fans=' + (@($j.fans) -join ',') + '|cpuHigh=' + $j.cpuHigh + '|gpuHigh=' + $j.gpuHigh)
    }
    Emit ('paths|install=' + $InstallDir + '|data=' + $DataDir + '|config=' + $iniPath + '|log=' + (Join-Path $DataDir 'fangard.log') + '|trayconfig=' + $trayIni)
    Stage 'result' 'ok' '安装完成'
    Write-Host ''
    Write-Host '安装完成。' -ForegroundColor Green
    Write-Host ('  程序目录：' + $InstallDir)
    Write-Host ('  数据目录：' + $DataDir + '（fanguard.ini / fangard.log / status.json）')
    Write-Host ('  托盘配置：' + $trayIni)
    if ($statusOk) {
        Write-Host ('  当前状态：模式 ' + $j.mode + '，占空比 ' + $j.pct + '%，CPU ' + $j.cpu + '°C，风扇 ' + (@($j.fans) -join '/') + ' RPM') -ForegroundColor Green
    }
    Write-Host '  日常使用：单击任务栏右下角的温度图标（如 C48/G39）即可打开悬浮面板；请勿直接双击 FanGuard.exe。'
    Write-Host '  卸载方法：运行程序目录下的 Uninstall.exe（或 卸载.bat），或执行 uninstall.ps1。'
}

$exitCode = 0
try {
    if ($CheckOnly -or $ProbeOnly) {
        Stage 'env' 'start' '检查运行环境并做 SYSTEM 只读探测'
        $chk = Invoke-EnvironmentChecks
        if ($chk.Ok) { Stage 'env' 'ok' '环境检测通过' }
        else { Stage 'env' 'fail' '环境检测未通过' }
        if ($ProbeOnly) {
            Write-Host ''
            if ($chk.FanCount -gt 0) {
                Write-Host ('[探测] 通过：检测到 ' + $chk.FanCount + ' 个风扇，CPU ' + $chk.Cpu + '°C，风扇控制接口可用') -ForegroundColor Green
            } else {
                Write-Host '[探测] 未通过：读不到风扇接口（fanCount <= 0）' -ForegroundColor Yellow
            }
        }
        $exitCode = 0
    } else {
        Install-Full
        $exitCode = 0
    }
} catch {
    $msg = $_.Exception.Message
    if (-not $msg) { $msg = [string]$_ }
    $msg = ($msg -replace '[\r\n|]+', ' ')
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
