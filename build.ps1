# 编译 AsusFanGuard：src -> bin\，并准备配置、安装脚本、Setup/Uninstall 与依赖 DLL
# 用法：powershell -ExecutionPolicy Bypass -File .\build.ps1 [-ForceConfig]
[CmdletBinding()]
param(
    [switch]$ForceConfig
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$bin = Join-Path $root 'bin'
$src = Join-Path $root 'src'
$config = Join-Path $root 'config'
$scripts = Join-Path $root 'scripts'

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    Write-Host ("未找到 .NET Framework 4.x 编译器：" + $csc) -ForegroundColor Red
    exit 1
}
if (-not (Test-Path $bin)) { New-Item -ItemType Directory -Path $bin | Out-Null }

Write-Host '[1/6] 编译 FanGuard.exe'
& $csc -nologo -optimize+ -platform:x64 -out:"$bin\FanGuard.exe" "$src\FanGuard.cs"
if ($LASTEXITCODE -ne 0) { Write-Host 'FanGuard 编译失败' -ForegroundColor Red; exit 1 }

Write-Host '[2/6] 编译 TempTray.exe'
& $csc -nologo -optimize+ -platform:x64 -target:winexe -out:"$bin\TempTray.exe" -r:System.Windows.Forms.dll -r:System.Drawing.dll "$src\TempTray.cs"
if ($LASTEXITCODE -ne 0) { Write-Host 'TempTray 编译失败' -ForegroundColor Red; exit 1 }

Write-Host '[3/6] 编译 Setup.exe'
& $csc -nologo -optimize+ -platform:x64 -target:winexe -win32manifest:"$src\app.manifest" -win32icon:"$src\setup.ico" -out:"$bin\Setup.exe" -r:System.Windows.Forms.dll -r:System.Drawing.dll "$src\Setup.cs" "$src\InstallerUi.cs"
if ($LASTEXITCODE -ne 0) { Write-Host 'Setup 编译失败' -ForegroundColor Red; exit 1 }

Write-Host '[4/6] 编译 Uninstall.exe'
& $csc -nologo -optimize+ -platform:x64 -target:winexe -win32manifest:"$src\app.manifest" -win32icon:"$src\uninstall.ico" -out:"$bin\Uninstall.exe" -r:System.Windows.Forms.dll -r:System.Drawing.dll "$src\Uninstall.cs" "$src\InstallerUi.cs"
if ($LASTEXITCODE -ne 0) { Write-Host 'Uninstall 编译失败' -ForegroundColor Red; exit 1 }

Write-Host '[5/6] 复制配置模板与安装脚本'
foreach ($f in 'fanguard.ini', 'temptray.ini') {
    $srcCfg = Join-Path $config $f
    $dstCfg = Join-Path $bin $f
    if ($ForceConfig -or -not (Test-Path $dstCfg)) {
        Copy-Item -LiteralPath $srcCfg -Destination $dstCfg -Force
    } else {
        Write-Host ("  保留已有配置：" + $f + "（如需覆盖请加 -ForceConfig）") -ForegroundColor Gray
    }
}
foreach ($f in 'install.ps1', 'uninstall.ps1', '安装.bat', '卸载.bat', '安装说明.txt') {
    Copy-Item -LiteralPath (Join-Path $scripts $f) -Destination (Join-Path $bin $f) -Force
}
foreach ($f in 'README.md', 'SECURITY.md', 'LICENSE') {
    Copy-Item -LiteralPath (Join-Path $root $f) -Destination (Join-Path $bin $f) -Force
}

Write-Host '[6/6] 检查 AsusWinIO64.dll'
$dll = Join-Path $bin 'AsusWinIO64.dll'
if (-not (Test-Path $dll)) {
    $cands = @(Get-ChildItem -Path (Join-Path $env:SystemRoot 'System32\DriverStore\FileRepository\asussci2.inf_amd64_*\ASUSSystemAnalysis\AsusWinIO64.dll') -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
    if ($cands.Count -gt 0) {
        Copy-Item -LiteralPath $cands[0].FullName -Destination $dll -Force
        Write-Host ('  已从华硕驱动目录提取：' + $cands[0].FullName) -ForegroundColor Gray
    } else {
        Write-Host '  未找到 AsusWinIO64.dll：请先安装 MyASUS / Armoury Crate（ASUS System Control Interface v3），' -ForegroundColor Yellow
        Write-Host '  或从 https://github.com/Karmel0x/AsusFanControl/releases 获取后放到 bin 目录。' -ForegroundColor Yellow
    }
} else {
    Write-Host '  已存在，跳过' -ForegroundColor Gray
}

Write-Host ''
Write-Host ('构建完成，输出目录：' + $bin) -ForegroundColor Green
Write-Host '安装：双击 bin\Setup.exe（或 安装.bat），也可以管理员 PowerShell 执行：'
Write-Host '  powershell -ExecutionPolicy Bypass -File .\install.ps1 -RestartExplorer'
exit 0
