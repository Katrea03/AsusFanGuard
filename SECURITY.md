# 安全说明

AsusFanGuard 需要以 SYSTEM 身份运行一个风扇守护进程（`FanGuard.exe`）以及一个管理员权限的安装程序。本文说明 v1.2.0 起的权限模型与安全边界。

## 权限模型

| 组件 | 运行身份 | 位置 | 说明 |
| --- | --- | --- | --- |
| `FanGuard.exe` | SYSTEM（计划任务 `AsusFanGuard`） | `%ProgramFiles%\AsusFanGuard` | 通过华硕 `AsusWinIO64.dll` 控制 EC 风扇 |
| `TempTray.exe` | 当前用户（普通权限） | `%ProgramFiles%\AsusFanGuard` | 读取状态并显示托盘面板 |
| 守护配置与运行数据 | — | `%ProgramData%\AsusFanGuard` | `fanguard.ini`、`status.json`、`fangard.log`、`fangard.state` |
| 托盘配置 | — | `%APPDATA%\AsusFanGuard\temptray.ini` | 用户可写（面板样式） |
| `Setup.exe` / `Uninstall.exe` | 管理员（UAC） | 安装包或程序目录 | 仅负责界面与参数，实际步骤由 `install.ps1` / `uninstall.ps1` 完成 |

目录权限在安装时通过 `icacls` 收紧：

- 程序目录与数据目录：`SYSTEM` 与 `Administrators` 完全控制，`Users` 只读（继承到所有子文件）；移除旧版本留下的普通用户修改权限。
- 普通用户无法写入 `FanGuard.exe`、`AsusWinIO64.dll`、`fanguard.ini`、`status.json`、`fangard.log`、`fangard.state`，因此无法替换 SYSTEM 执行的二进制或篡改守护进程输入。

## 重置最低转速学习（v1.2.0 变更）

v1.1.0 及更早版本由 `TempTray` 在程序目录写入 `fangard.reset` 文件、由 SYSTEM 守护进程删除。若程序目录对普通用户可写，普通用户可借此让 SYSTEM 删除文件或干扰目录内容。

v1.2.0 改为全局命名事件 `Global\AsusFanGuard.Reset`：

- 守护进程启动时以 SDDL `D:(A;;0x100002;;;AU)(A;;GA;;;SY)(A;;GA;;;BA)` 创建事件：SYSTEM 与 Administrators 完全控制，Authenticated Users 仅有 `SYNCHRONIZE | EVENT_MODIFY_STATE`（即等待与 `SetEvent`）；
- `TempTray` 以 `EVENT_MODIFY_STATE` 打开事件并调用 `SetEvent`；守护进程每轮采样检查事件并复位，清空学习记录后恢复 `LowPercent`；
- 普通用户只能发出“重置学习”信号，无法向守护进程投递任意文件操作。

## 安装 / 卸载安全注意事项

- `Setup.exe` / `Uninstall.exe` 使用 `requireAdministrator` 清单，由 Windows 弹出 UAC；`install.ps1` / `uninstall.ps1` 在非管理员上下文中运行时也会通过 `Start-Process -Verb RunAs` 请求提权，并在子进程中把完整输出写入 `%TEMP%\AsusFanGuard-install.log` / `%TEMP%\AsusFanGuard-uninstall.log`。
- 安装时以 SYSTEM 运行的只读探测使用临时计划任务 `AsusFanGuardProbeTmp`，执行前把 `FanGuard.exe` 与 `AsusWinIO64.dll` 复制到 `%TEMP%` 下的随机子目录，结束后立即注销任务并删除目录；探测只读取风扇数量、转速与温度，不修改风扇状态。
- 重启资源管理器时不会从管理员进程直接 `Start-Process explorer.exe`（那样会让资源管理器以高权限运行），也不会在外壳已自动重启后再手动启动（那样会额外弹出“主文件夹”窗口）：脚本只结束 `explorer.exe` 并等待 Winlogon 以当前用户普通令牌自动重启外壳；仅在系统禁用 `AutoRestartShell` 时用当前登录用户的 `Interactive` + `RunLevel Limited` 临时计划任务兜底。
- `Uninstall.exe` 若位于待删除的程序目录内，会先把自身与 `uninstall.ps1` 复制到临时目录再执行，避免文件占用导致删除不完整。
- 安装包不包含 `AsusWinIO64.dll`（版权归 ASUSTeK 所有），安装时从本机华硕驱动目录提取。

## 签名

当前发布版本没有代码签名证书，Windows SmartScreen 可能显示“未知发布者”。请只从项目的 GitHub Releases 页面下载，并核对来源。

## 报告安全问题

如发现安全漏洞，请通过 GitHub 仓库的 Issues 或 Security Advisories 私下/公开报告，并附上复现步骤与受影响版本。请勿在公开 issue 中附带任何个人令牌或敏感信息。

## 历史版本说明

- **v1.1.0 及更早版本**：默认把程序安装到用户可写目录（如 `%LOCALAPPDATA%\Programs\AsusFanGuard` 或安装包所在目录），并执行 `icacls` 给当前用户修改权限；SYSTEM 守护程序与 `fanguard.reset` 触发文件都位于该目录，存在本地提权风险。建议升级到 v1.2.0；升级会自动迁移到受保护目录并清理旧权限。
