# AsusFanGuard

华硕天选 / TUF 系列笔记本的**风扇守护 + 任务栏温度面板**小工具。

- 用极低的手动 PWM 占空比让内置风扇安静下来（适合搭配外置风压散热器的场景）；
- 在任务栏托盘常驻显示 CPU / GPU 温度与风扇转速，单击即可展开悬浮面板查看详情；
- 内置温度保护、失速看门狗、休眠/唤醒处理，异常时自动把风扇交回 BIOS 自动控制；
- 提供白底卡片风格的 **Setup.exe 安装向导** 与 **Uninstall.exe 卸载向导**，自动完成环境检测、权限收紧与旧版本迁移。

> 仅适用于支持华硕 `AsusWinIO64` 风扇诊断接口（`HealthyTable_*`）的机型（华硕天选 / TUF 系列大多可用，以安装向导的只读探测结果为准）。

## 界面预览

圆环风格（默认）：

![圆环风格](assets/preview-ring.png)

悬停刷新按钮（浅灰圆形高亮 + “立即更新温度”气泡）：

![悬停提示](assets/preview-hover.png)

分段刻度风格（可在右键菜单 `面板样式` 中切换）：

![分段刻度](assets/preview-ticks.png)

发现新版本时的面板（顶栏 `↑新版` 胶囊 + 底部绿色更新入口，点击打开 Release 页面）：

![版本更新提示](assets/preview-update.png)

右键托盘图标打开的快捷菜单（白色圆角卡片，可切换面板样式、重置最低转速学习、开关开机自启、查看版本/有新版）：

![右键快捷菜单](assets/preview-menu.png)

在右键菜单点击 `重置最低转速学习` 后的面板提示（通过全局命名事件通知守护进程，随即清除学习记录并恢复 `LowPercent`）：

![重置提示](assets/preview-notice.png)

### 安装向导 / 卸载向导（v1.2.0 新增）

![安装向导欢迎页](assets/preview-setup-welcome.png)

![环境检测页](assets/preview-setup-check.png)

![安装选项页](assets/preview-setup-options.png)

![安装进度页](assets/preview-setup-progress.png)

![安装完成页](assets/preview-setup-done.png)

![卸载向导](assets/preview-uninstall.png)

## 功能特性

**风扇守护（FanGuard）**

- 以 SYSTEM 计划任务运行，通过 `AsusWinIO64.dll` 的 EC 测试模式把两个内置风扇（CPU / GPU）设为手动低占空比（默认 10%，本机约 500 RPM）；
- 温度保护：CPU 或 GPU 达到上限（默认 80°C）需连续 2 次采样确认（单次达到上限 +3°C 则立即确认），避免单点采样误触发后长时间停留在自动模式；确认后交回 BIOS 自动控制；
- 恢复防抖与热阶梯：BIOS 自动至少停留 `MinAutoDwellSec`（默认 60 秒），恢复线按相对回差取 `max(CpuResumeC, CpuHighC - ResumeMarginC)`（默认 68°C），连续 `ResumePolls` 次满足后先以 `下限 + 10%` 的阶梯占空比恢复，健康运行后再逐级回落；恢复后短时间内再次超温会把热安全下限持久化提高 5%（可一键重置）；
- 自动模式卡住诊断：若 BIOS 自动持续高于恢复线超过 `AutoStuckHintSec`（默认 300 秒），日志会记录原因，面板底部会提示可调整 `CpuResumeC` / `LowPercent`；
- 失速看门狗：手动模式下若风扇转速过低，每次抬升 5% 占空比（最高 40%），仍失速则交回 BIOS 自动；
- 最低占空比自学习：把稳定旋转的最低占空比写入 `fangard.state` 持久化，适配不同机型的 EC 曲线；连续健康运行后只会逐级回落到该安全下限；可在右键菜单 `重置最低转速学习` 一键清除记录并立即恢复 `LowPercent`；
- 休眠/唤醒处理：识别 Modern Standby / 唤醒造成的采样间隔跳变，自动重置回安全占空比并重新写入，避免把休眠停转误判为失速；
- 每 30 秒复写一次手动占空比，防止 Armoury Crate / Fn+F5 切换性能模式后 BIOS 重新接管风扇；
- GPU 温度通过 NVIDIA 的 `nvml.dll`（失败时回退 `nvidia-smi`）读取，几乎零开销；无 N 卡时 GPU 显示 `--`，保护只看 CPU。

**任务栏温度面板（TempTray）**

- 托盘图标实时显示两行温度：`C48`（CPU） / `G39`（GPU），随温度绿 → 黄 → 红变色（<65°C 绿，65–79°C 黄，≥80°C 红）；
- 左键单击托盘图标弹出悬浮面板：圆角白底卡片、环形刻度 / 圆环双仪表、CPU / GPU 温度、风扇 RPM、模式（手动 10% / BIOS 自动）、保护上限与更新时间；
- 刷新按钮：悬停浅灰圆形高亮 + “立即更新温度”气泡；点击变为旋转弧线转一整圈回到初始位置；
- 点击托盘图标打开面板时自动刷新一次；
- 面板样式可在右键菜单的分段控件中自由切换并持久化（`圆环` / `分段刻度`）；
- 版本更新入口：启动时及每 6 小时通过 GitHub Releases API 检查新版本；检测到新版本时，面板顶栏显示 `↑新版` 胶囊、底部胶囊变为绿色 `发现新版本 vX.Y.Z · 点击查看并更新`，点击打开 Release 页面；右键菜单“关于 AsusFanGuard”也会显示 `有新版`；
- 数据过期或守护进程未运行时，面板变灰并给出提示；
- 托盘图标由程序按 DPI 绘制（100% / 125% / 150% 缩放），Win11 下自动设为任务栏常驻显示；
- 开机自启（HKCU Run），以普通用户权限运行，不弹窗、无窗口。

**Setup.exe / Uninstall.exe 向导（v1.2.0 新增）**

- 白底圆角卡片风格，与托盘面板一致；`app.manifest` 声明 `requireAdministrator`，启动时由 Windows 请求 UAC；
- 欢迎页自动检测已安装版本（含 v1.1.0 旧位置），提供安装 / 更新修复 / 卸载入口；
- 环境检测页：管理员权限、64 位 Windows/.NET、`ASUS System Control Interface` 版本、`AsusWinIO64.dll` 提取、**SYSTEM 只读探测**（临时计划任务，约 2~5 秒，显示风扇数量、转速、CPU/GPU 温度、机型与 BIOS）；失败时给出明确原因并可重试；
- 安装选项页：安装位置（默认 `%ProgramFiles%\AsusFanGuard`）、`LowPercent` 滑块 10–40、面板样式（圆环 / 分段刻度）、开机自启、完成后启动托盘、重启资源管理器让图标常驻；可展开高级设置调整温度上限 / 恢复阈值；
- 进度页：分步清单 + 进度条 + 可展开日志；完成后显示安装路径、数据目录与当前模式/温度/转速，可打开温度面板或安装目录；失败时显示红色错误摘要、日志路径与重试/返回选项，不会闪退；
- 独立卸载向导：列出将清理的项目，可选是否删除程序文件与运行数据，停止守护任务、执行 `FanGuard.exe --auto` 交回 BIOS、清理开机自启/托盘设置并删除目录；
- 安装逻辑单一来源：`Setup.exe` / `Uninstall.exe` 只负责界面与参数，实际步骤由参数化、阶段化的 `install.ps1` / `uninstall.ps1` 完成（输出 `[FG]` 阶段标记供 GUI 显示）。

## 兼容性与系统要求

| 项目 | 要求 |
| --- | --- |
| 系统 | Windows 10 / 11 x64（.NET Framework 4.x，系统自带） |
| 驱动 | **ASUS System Control Interface v3**（随 MyASUS / Armoury Crate 安装，设备管理器 → 系统设备） |
| 机型 | 支持 `AsusWinIO64` 风扇接口的华硕机型（天选 / TUF 系列大多可用）。已在 **ASUS TUF Gaming F15 FX506HCB**（i5-11400H + RTX 3050，驱动 3.1.73.0）实测 |
| 独显 | GPU 温度依赖 NVIDIA 驱动（`nvml.dll` / `nvidia-smi`）；非 N 卡时 GPU 列显示 `--` |
| 权限 | 安装/卸载需要管理员权限（UAC）；风扇守护以 SYSTEM 计划任务运行；托盘面板为普通用户权限 |

不同代际的天选 / TUF 机型 EC 行为不同，安装脚本会先以 SYSTEM 权限做**只读探测**（不改变风扇状态），只有读到 `fanCount > 0` 才继续安装；未通过时会中止并提示原因。

## 安装部署

> **请勿直接双击 `FanGuard.exe`**：它是需要以 SYSTEM 身份运行的后台守护进程，必须由安装脚本注册为计划任务并由它启动；直接运行（或缺少 `AsusWinIO64.dll` 时）无法正常工作。日常使用只需要托盘面板，由安装程序自动配置。

### 方式一：使用 Release 包（推荐）

1. 到 [Releases](../../releases) 下载最新 zip，**把整个压缩包解压到一个文件夹**（例如 `D:\Tools\AsusFanGuard`）。  
   ⚠️ 不要只把其中某个 exe 单独拷出来——文件夹里应同时包含：`Setup.exe`、`Uninstall.exe`、`FanGuard.exe`、`TempTray.exe`、`install.ps1`、`uninstall.ps1`、`fanguard.ini`、`temptray.ini`、`安装.bat`、`卸载.bat`、`安装说明.txt`。
2. **双击 `Setup.exe`**，在“用户账户控制”弹窗中点“是”，按向导完成：欢迎页 → 环境检测（驱动检查 + SYSTEM 只读探测 + DLL 提取）→ 安装选项 → 自动安装。约 15~30 秒；默认勾选“重启资源管理器让图标常驻”，期间任务栏会闪一下。
3. 安装成功后，任务栏右下角会出现两行温度图标（如 `C48` / `G39`），**单击图标**即可展开悬浮面板。

`安装.bat` 作为兜底保留：存在 `Setup.exe` 时它会直接启动向导；不存在时回退到 `install.ps1`。

也可以手动用管理员 PowerShell 执行（与 Setup.exe 使用同一套安装引擎）：

```powershell
cd /d "解压后的文件夹路径"
# 只读探测，确认机型兼容（不改动风扇）
powershell -ExecutionPolicy Bypass -File .\install.ps1 -ProbeOnly

# 安装并立即让任务栏图标常驻（会重启一次资源管理器）
powershell -ExecutionPolicy Bypass -File .\install.ps1 -RestartExplorer
```

> 脚本检测到非管理员时会自动通过 UAC 重新以管理员身份启动自身，并把完整过程写入 `%TEMP%\AsusFanGuard-install.log`。直接运行 `install.ps1` 与双击 `安装.bat` 效果相同。
>
> 压缩包里不包含 `AsusWinIO64.dll` 是正常的：它是华硕驱动（ASUS System Control Interface v3）的组件，安装程序会自动从本机驱动目录提取。若提取失败，请先安装/更新 MyASUS 或 Armoury Crate，或从 [Karmel0x/AsusFanControl](https://github.com/Karmel0x/AsusFanControl/releases) 获取 `AsusWinIO64.dll` 放到安装包目录后重试。
>
> 更详细的一步步图文说明（含常见报错处理）见压缩包内的 `安装说明.txt`。

### 方式二：从源码构建

需要 Windows 自带的 .NET Framework 4.x 编译器（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`），无需安装任何 SDK：

```powershell
git clone https://github.com/Katrea03/AsusFanGuard.git
cd AsusFanGuard
powershell -ExecutionPolicy Bypass -File .\build.ps1
cd bin
# 双击 Setup.exe，或以管理员 PowerShell 执行：
powershell -ExecutionPolicy Bypass -File .\install.ps1 -RestartExplorer
```

`build.ps1` 会把 `src\*.cs` 编译到 `bin\`（`FanGuard.exe`、`TempTray.exe`、`Setup.exe`、`Uninstall.exe`），复制 `config\`、`scripts\`、`README.md`、`LICENSE`，并尝试提取 `AsusWinIO64.dll`；加 `-ForceConfig` 可用模板覆盖 `bin\` 里的已有配置。

### 安装位置与权限（v1.2.0 起）

| 内容 | 位置 | 权限 |
| --- | --- | --- |
| 程序文件（exe / dll / 卸载程序） | `%ProgramFiles%\AsusFanGuard` | SYSTEM、Administrators 完全控制；Users 只读 |
| 守护配置与运行数据（`fanguard.ini`、`status.json`、`fangard.log`、`fangard.state`） | `%ProgramData%\AsusFanGuard` | SYSTEM、Administrators 完全控制；Users 只读 |
| 托盘配置（`temptray.ini`） | `%APPDATA%\AsusFanGuard` | 当前用户可写 |

- 安装脚本会删除旧版遗留的“普通用户可写程序目录”授权，确保普通用户无法替换 SYSTEM 执行的 `FanGuard.exe` / `AsusWinIO64.dll` 或篡改守护配置；
- “重置最低转速学习”改为通过全局命名事件 `Global\AsusFanGuard.Reset` 通知守护进程：普通用户只有 `SetEvent` 权限（SDDL 授予 Authenticated Users `EVENT_MODIFY_STATE`），不再需要向程序目录写触发文件；
- 从 v1.1.0 及更早版本升级时，安装脚本会停止旧任务、迁移 `fanguard.ini` / `temptray.ini` / `fangard.state`、重新注册任务，并清理旧安装目录与旧通知区域记录。

### install.ps1 参数

| 参数 | 说明 |
| --- | --- |
| （无） | 完整安装：环境检测 → 停止旧版本 → 复制到安全目录 → 写配置 → 收紧 ACL → 注册守护任务并等待状态 → 启动托盘 → 设置任务栏常驻 → 清理旧版本 |
| `-ProbeOnly` | 只做驱动检查与 SYSTEM 只读探测，不安装（兼容旧用法） |
| `-CheckOnly` | 只做环境检测并输出 `[FG]` 检测标记（Setup.exe 环境检测页使用） |
| `-Force` | 探测未通过也强制安装（不推荐） |
| `-NoStartup` | 不写入 TempTray 开机自启（单独使用时会同时跳过启动托盘，除非另指定 `-NoLaunch`） |
| `-NoLaunch` | 不启动托盘程序（仍可写入开机自启） |
| `-RestartExplorer` | 安装完成后以当前登录用户的普通令牌重启一次资源管理器，让托盘图标常驻立即生效 |
| `-LowPercent N` | 手动低转速占空比（1–100，向导推荐 10–40） |
| `-Style ring\|ticks` | 托盘面板样式 |
| `-CpuHighC / -GpuHighC` | 温度保护上限（°C） |
| `-CpuResumeC / -GpuResumeC / -ResumePolls` | 恢复手动低转速的阈值与连续采样次数 |
| `-InstallDir PATH` | 程序安装目录（默认 `%ProgramFiles%\AsusFanGuard`） |
| `-DataDir PATH` | 运行数据目录（默认 `%ProgramData%\AsusFanGuard`） |
| `-LogPath PATH` | 日志文件（默认 `%TEMP%\AsusFanGuard-install.log`） |
| `-Silent` | 不暂停、供 GUI 调用 |

### 卸载

推荐双击程序目录下的 **`Uninstall.exe`**（或安装包里的 `Uninstall.exe` / `卸载.bat`），在“用户账户控制”中确认后按向导操作：可勾选是否删除程序文件与运行数据；向导会停止守护任务、以 SYSTEM 执行 `FanGuard.exe --auto` 把风扇交回 BIOS 自动控制、清理开机自启与托盘图标设置。`Uninstall.exe` 会自动复制到临时目录运行，确保待删除目录不被自身占用。

也可以手动执行：

```powershell
# 只移除任务 / 自启 / 托盘设置，保留程序文件与数据
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1

# 同时删除程序目录与运行数据 / 用户配置
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1 -RemoveFiles -RemoveData
```

`uninstall.ps1` 参数：`-RemoveFiles`（删除程序目录及检测到的旧版本目录）、`-RemoveData`（删除 `%ProgramData%\AsusFanGuard` 与 `%APPDATA%\AsusFanGuard`）、`-InstallDir`、`-DataDir`、`-LogPath`（默认 `%TEMP%\AsusFanGuard-uninstall.log`）、`-Silent`。非管理员运行时同样会自动请求 UAC。

## 使用说明

- **托盘图标**：两行数字，上为 CPU 温度（`C48`），下为 GPU 温度（`G39`）；悬停显示摘要（温度、风扇转速、模式）。
- **左键单击托盘图标**：弹出悬浮面板（再次单击或点击面板外 / 按 `Esc` 收起）。
- **面板顶栏**：`刷新` 按钮（悬停提示“立即更新温度”，点击旋转一圈并重新读取数据）与 `关闭` 按钮。
- **右键托盘图标**：弹出圆角白色快捷菜单（Octans 风格）——顶栏显示 `AsusFanGuard` 与当前版本；`面板样式（全局）` 分段按钮（`圆环` / `分段刻度`）；图标行：`打开温度面板`、`立即刷新`、`打开守护日志`、`打开风扇配置`、`重置最低转速学习`、`开机自动启动`（右侧开关）、`关于 AsusFanGuard`（显示版本，有新版本时显示绿色 `有新版`，点击打开 Release 页面）、`退出`。点击外部或按 `Esc` 关闭。其中 `重置最低转速学习` 会发出全局事件 `Global\AsusFanGuard.Reset`，SYSTEM 守护进程在下一轮采样（约 2 秒内）清空 `fanguard.state` 的学习值并立刻恢复 `LowPercent`，同时弹出温度面板并显示提示。
- 面板中两个卡片分别显示 CPU / GPU 温度、风扇转速；底部胶囊显示当前风扇模式（手动占空比或 BIOS 自动）、保护上限与“N 秒前更新”。

## 配置说明

### `fanguard.ini`（`%ProgramData%\AsusFanGuard`）

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `LowPercent` | `10` | 手动低转速占空比（%）。各机型 EC 曲线不同：本机 FX506HCB 实测 5%=停转、8%≈400 RPM、10%≈560 RPM |
| `CpuHighC` / `GpuHighC` | `80` | 温度保护上限：任一达到即交回 BIOS 自动控制 |
| `CpuResumeC` / `GpuResumeC` | `60` / `55` | 降温后恢复手动低转速的阈值 |
| `ResumePolls` | `3` | 恢复条件需连续满足的采样次数 |
| `ResumeMarginC` | `12` | 相对回差：恢复线取 `max(CpuResumeC, CpuHighC - ResumeMarginC)`，避免恢复线过低导致长期停在 BIOS 自动 |
| `MinAutoDwellSec` | `60` | 进入 BIOS 自动后至少停留的秒数，避免刚切自动就立刻恢复造成抖动 |
| `AutoStuckHintSec` | `300` | 自动模式持续高于恢复线超过该秒数后写诊断日志并在面板提示 |
| `HotRelapseWindowSec` | `300` | 恢复后该秒数内再次超温，则把学习到的安全下限提高 5% 并持久化 |
| `PollSeconds` | `2` | 采样周期，也是 `status.json` 的刷新间隔 |
| `ReassertSeconds` | `30` | 手动占空比复写周期（防止其他软件切模式后接管） |

- 该目录仅管理员 / SYSTEM 可写，修改 `fanguard.ini` 需要管理员权限（例如在管理员记事本中打开，或重新运行 Setup.exe 在选项中调整）。
- 修改后重启任务生效：
  ```powershell
  powershell -Command "Stop-ScheduledTask -TaskName AsusFanGuard; Start-ScheduledTask -TaskName AsusFanGuard"
  ```
- `fangard.state` 保存失速看门狗学习到的最低安全占空比（`learnedMinPct`）。**右键托盘图标 → `重置最低转速学习`** 即可一键重置（无需手动命令）；等价于删除该文件并重启守护任务（会重新从 `LowPercent` 起测）。

### 机型适配建议（如 ASUS TX Gaming FA608PM / R9 8940HX）

不同代际 EC 曲线差异较大。对于默认 10% 占空比下温度偏高、容易触发 80°C 的机型，可在 `Setup.exe` 高级设置或 `fanguard.ini` 中尝试：

| 键 | FA608PM 建议值 | 说明 |
| --- | --- | --- |
| `LowPercent` | `20` | 提高一点基础风量，减少频繁触发温度保护 |
| `CpuHighC` / `GpuHighC` | `88` / `88` | 放宽保护上限（散热条件允许时） |
| `CpuResumeC` / `GpuResumeC` | `72` / `62` | 提高恢复阈值，配合 `ResumeMarginC=12` 让温度回落到合理区间即可恢复手动 |
| `ResumePolls` | `5` | 连续更多次采样满足再恢复，减少抖动 |

修改后可用右键菜单 `重置最低转速学习` 清除之前学习到的下限，再重启 `AsusFanGuard` 任务生效。安装向导的环境检测会显示机型与 BIOS 版本，便于按机型调整。若仍长时间停在 BIOS 自动，面板底部和日志会给出诊断提示。

### `temptray.ini`（`%APPDATA%\AsusFanGuard`）

| 键 | 可选值 | 说明 |
| --- | --- | --- |
| `Style` | `ring`（默认）/ `ticks` | 面板仪表样式：圆环 / 分段刻度；也可在右键菜单中切换并自动保存 |

## 工作原理与安全机制

1. `FanGuard.exe` 以 SYSTEM 权限通过 `AsusWinIO64.dll` 调用华硕 EC 的“风扇诊断/测试模式”接口（`HealthyTable_SetFanIndex` / `SetFanTestMode` / `SetFanPwmDuty` / `FanRPM`、`Thermal_Read_Cpu_Temperature`），把两个风扇切到手动 PWM 并定期复写。
2. 每 `PollSeconds` 秒读取 CPU 温度、GPU 温度（NVML）、风扇转速，写出 `%ProgramData%\AsusFanGuard\status.json`；`TempTray.exe` 读取它并更新托盘图标与面板。
3. 保护逻辑：
   - **超温**：CPU ≥ `CpuHighC` 或 GPU ≥ `GpuHighC` → `SetFanTestMode(0)` 交回 BIOS 自动控制；温度回落到恢复阈值以下并持续 `ResumePolls` 次采样后，恢复 `LowPercent`；
   - **失速**：手动模式下任一风扇 RPM < 100 持续 3 次采样（且距上次写入超过 25 秒、非休眠恢复期）→ 占空比 +5% 并记入 `fangard.state`；最高 40% 仍失速 → 交回 BIOS 自动；
   - **休眠/唤醒**：轮询间隔明显拉长（> `PollSeconds` + 2 秒）视为 Modern Standby / 休眠，重置回 `FloorPct()` 并重新写入，避免把待机时风扇停转误判为失速；恢复后 25 秒内不做失速判定；
   - **模式冲突**：每 `ReassertSeconds` 秒复写一次手动占空比，Armoury Crate / Fn+F5 切换后仍能拉回低转速。
4. 退出 / 卸载 / 关闭任务后：执行 `FanGuard.exe --auto` 会调用 `SetFanTestMode(0)` 把风扇交回 BIOS 自动；即便未执行，重启后 EC 也会自行复位。
5. 权限隔离（v1.2.0）：程序与配置 / 运行数据均位于仅管理员与 SYSTEM 可写的目录，普通用户对 `FanGuard.exe`、`AsusWinIO64.dll`、`fanguard.ini` 只有读取权限；重置学习通过受 SDDL 限制的全局命名事件完成，详情见 [SECURITY.md](SECURITY.md)。

> **注意**：手动低转速会显著降低内置风扇的散热能力。请确保机身通风良好（例如搭配外置散热器），或仅在轻载场景使用；默认 80°C 的保护阈值可按需在安装向导中下调，以更早交回 BIOS 自动控制。

## 目录结构

```
AsusFanGuard/
├── src/
│   ├── FanGuard.cs          # 风扇守护守护进程（SYSTEM）
│   ├── TempTray.cs          # 任务栏温度面板（WinForms）
│   ├── InstallerUi.cs       # 安装/卸载向导共用的白底卡片 UI 与脚本运行器
│   ├── Setup.cs             # Setup.exe 安装向导
│   ├── Uninstall.cs         # Uninstall.exe 卸载向导
│   └── app.manifest         # requireAdministrator + PerMonitorV2 DPI
├── config/
│   ├── fanguard.ini         # 守护配置模板
│   └── temptray.ini         # 面板配置模板
├── scripts/
│   ├── install.ps1          # 参数化 / 阶段化安装引擎（Setup.exe 与 CLI 共用）
│   ├── uninstall.ps1        # 参数化卸载引擎（Uninstall.exe 与 CLI 共用）
│   ├── 安装.bat             # 兜底入口：启动 Setup.exe，否则回退 install.ps1
│   ├── 卸载.bat             # 兜底入口：启动 Uninstall.exe，否则回退 uninstall.ps1
│   └── 安装说明.txt         # 随 Release 分发的安装说明
├── assets/                  # README 预览图
├── build.ps1                # 编译到 bin\ 并准备运行文件
├── bin/                     # 构建输出 & 本机运行目录（.gitignore）
├── SECURITY.md
└── README.md
```

## 常见问题

**Q：运行/双击 `FanGuard.exe` 弹出 “System.DllNotFoundException: 无法加载 DLL ‘AsusWinIO64.dll’” 或控制台窗口？**
A：`FanGuard.exe` 是给计划任务以 SYSTEM 调用的守护进程，**不要直接双击运行**。该报错说明 `FanGuard.exe` 同目录缺少 `AsusWinIO64.dll`（它属于华硕驱动组件，不随仓库/Release 分发）。请使用 `Setup.exe` 安装：安装向导会自动从本机华硕驱动目录提取 DLL、创建 SYSTEM 计划任务并启动托盘面板。如果确实需要手动运行，请把 64 位 `AsusWinIO64.dll` 放到 `FanGuard.exe` 同一目录；新版程序在直接运行时会给出安装提示而不是抛出原始异常。

**Q：`Setup.exe` 提示环境检测未通过 / `-ProbeOnly` 显示 fanCount ≤ 0？**
A：说明系统读不到 `AsusWinIO64` 的风扇接口。请确认设备管理器里存在 `ASUS System Control Interface v3` 且状态正常；尝试通过 MyASUS 更新/重装该驱动；或确认该机型是否支持此接口（部分新机型/其他品牌不可用）。华硕历史上有过驱动 3.1.41.0 导致第三方风扇工具失效的情况，如遇到可回退驱动版本（社区做法是降到 3.1.38.0）。安装失败时可在向导错误页打开 `%TEMP%\AsusFanGuard-install.log` 查看详情。

**Q：为什么安装需要管理员权限 / 为什么风扇守护需要 SYSTEM？**
A：在 ASUS System Control Interface v3.1.73.0 下，`AsusWinIO64.dll` 的 `HealthyTable_*` 接口只对 SYSTEM 权限开放（管理员权限也会返回 -1）。因此安装向导会请求管理员权限（UAC），并注册以 SYSTEM 运行的计划任务。

**Q：Windows SmartScreen 提示“未知发布者 / 已保护你的电脑”？**
A：当前版本未使用付费代码签名证书，从网络下载的 exe 可能触发 SmartScreen。请核对下载来源（GitHub Releases）后点击“更多信息 → 仍要运行”。

**Q：从 v1.1.0 升级后配置还在吗？**
A：在。新版安装脚本会从旧安装目录迁移 `fanguard.ini`、`temptray.ini` 与 `fangard.state`，重新注册 SYSTEM 任务，并清理旧目录与旧权限；程序文件会迁移到 `%ProgramFiles%\AsusFanGuard`，运行数据迁移到 `%ProgramData%\AsusFanGuard`。

**Q：GPU 温度显示 `--`？**
A：GPU 温度走 NVIDIA 的 `nvml.dll`（或 `nvidia-smi`）。非 NVIDIA 显卡或驱动组件缺失时会显示 `--`，此时温度保护只看 CPU，其余功能不受影响。

**Q：托盘图标在任务栏里看不到？**
A：Windows 11 默认把新托盘图标收进“隐藏的图标”。安装向导会设置任务栏常驻（`NotifyIconSettings` 的 `IsPromoted=1`）并按选项重启一次资源管理器；若仍未显示，可重新登录一次，或到 `设置 → 个性化 → 任务栏 → 其他系统托盘图标` 中开启。也可以直接右键托盘图标的 `^` 折叠区，把图标拖到任务栏上。

**Q：10% 占空比太吵 / 风扇停转？**
A：在 `Setup.exe` 的安装选项页调整 `LowPercent`（或管理员编辑 `%ProgramData%\AsusFanGuard\fanguard.ini` 后重启 `AsusFanGuard` 任务）。各机型 EC 曲线差异较大；如果设定的值会让风扇停转，失速看门狗会自动抬升 5% 并把安全下限写入 `fangard.state`。想清除已学习的下限、回到 `LowPercent`，直接在右键菜单点击 `重置最低转速学习` 即可。

**Q：温度降下来了，风扇却一直停在 BIOS 自动模式不恢复？**
A：v1.2.0 起默认带有防抖与诊断：超温需连续 2 次采样确认（或单次达到上限 +3°C）；自动模式至少停留 60 秒，恢复线为 `max(CpuResumeC, CpuHighC - ResumeMarginC)`（默认 68°C），连续 3 次低于恢复线后先以 `下限 + 10%` 恢复，健康运行后再逐级回落。若自动持续高于恢复线超过 300 秒，`%ProgramData%\AsusFanGuard\fangard.log` 会记录 `BIOS auto waiting ...`，托盘面板底部也会提示可调整 `CpuResumeC` / `LowPercent`。仍不恢复时可参考上方“机型适配建议”调高 `CpuResumeC` 或 `LowPercent`。

**Q：面板上的刷新按钮点了好像没变化？**
A：它只是立即重新读取一次 `status.json`（数据源每 2 秒更新一次），数值可能不变；点击后按钮会变成旋转弧线转一整圈作为反馈，悬停还会显示“立即更新温度”。

## 致谢

- [Karmel0x/AsusFanControl](https://github.com/Karmel0x/AsusFanControl) 与 [Darren80/AsusFanControlEnhanced](https://github.com/Darren80/AsusFanControlEnhanced)：验证并公开了 `AsusWinIO64.dll` 的 `HealthyTable_*` 风扇接口用法；
- 面板视觉风格参考了本机另一款托盘工具 Octans（键盘/鼠标电量监控）的圆角卡片与圆环仪表设计。

## 许可

[MIT](LICENSE) © 2026 Katrea03

`AsusWinIO64.dll` 版权归 ASUSTeK COMPUTER INC. 所有，不包含在本仓库中。
