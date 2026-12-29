# 显卡驱动安装助手

Windows 原生显卡驱动自动识别、选型、复制与静默安装工具，带图形界面与命令行接口。

- **版本**：`v1.0.2.20261229`（版本号末段即构建日期 `2026-12-29`；编译产物文件名自动带版本号）
- **平台**：Windows x64，WPF on .NET Framework 4.8（使用系统自带 `csc.exe` 编译，无需额外安装包或第三方 DLL）
- **权限**：程序清单声明 `requireAdministrator`，启动即请求管理员权限，安装时不再二次提权

## 主要功能

- **离线显卡识别**：内置 688 条 PCI ID 设备名称库（`GPUDeviceNames.txt` 可覆盖），未安装驱动、设备显示为「Microsoft 基本显示适配器」时也能通过 `VEN_xxxx&DEV_xxxx` 识别型号（WMI `Win32_VideoController` + `Win32_PnPEntity` 双路检测）。
- **最新兼容驱动选型**：扫描共享目录中的驱动包，按显卡厂商与架构自动匹配最高兼容版本。
  - NVIDIA：全局最新 WHQL 包
  - AMD：按架构分包 —— `AMD_A`（RDNA1/2，`-win11-a.exe`）、`AMD_B`（RDNA3/3.5/4，`-win11-b.exe`）、`AMD_Vega`（Vega/Polaris，`-vega-polaris.exe`）、`AMD_6500XT`（网吧驱动）
  - Intel 三条线：老平台 UHD/HD（≤10 代，`≤101.2140`）、11–14 代核显（`14_win_*`，7 开头版本）、Core Ultra 与 Arc 显卡（`arc_win_*`，9 开头版本）
- **三种执行模式**：复制并安装、仅复制驱动、仅安装驱动；界面中每项可勾选是否安装，版本下拉可自选其他版本（含超出兼容范围的选项），打开后 3 秒倒计时自动开始安装；倒计时期间顶部显示醒目提示条并提供「取消」按钮，可随时取消本次自动运行（不检测鼠标动作）。
- **实时日志**：所有日志时间戳为 `[yyyy-MM-dd HH:mm:ss]`，支持同步到共享目录；本机 Drivers 现有驱动列表支持右键 / 双击单独安装。
- **命令行调用**：同一个 exe 支持 `copy` / `install` / `help`，控制台子系统，批处理调用会阻塞等待并返回退出码。

## 目录结构

| 文件 | 说明 |
| --- | --- |
| `GPUDriverAutoInstallGUI_v1.0.2.20261229.exe` | 可执行程序（已嵌入图标与管理员清单；文件名随源码版本号自动生成） |
| `GPUDriverAutoInstall.ini` | 配置文件：共享目录、本机目录、日志、超时重试、静默参数、Intel 版本分界 |
| `GPUDeviceNames.txt` | 离线 PCI 设备名称库（`VEN:DEV=名称`，可按需增补） |
| `GPUDriverAutoInstallGUI.cs` | WPF 界面与程序入口源码（纯 C# 构建可视化树，无 XAML 编译任务） |
| `GPUDriverAutoInstall.Cli.cs` | 共享命令行实现（`copy` / `install` / `help`） |
| `GPUDriverAutoInstall.Core.cs` | 核心检测、选型、复制、安装与日志逻辑 |
| `GPUDriverAutoInstall.ico` | 多尺寸应用图标 |
| `GPUDriverAutoInstall.manifest` | `requireAdministrator` 管理员清单 |
| `build_gui.bat` | 手动编译脚本（引用系统 WPF 程序集，无需 NuGet） |
| `README.md` | 本文档 |

> 界面基于 WPF（WindowsBase / PresentationCore / PresentationFramework / System.Xaml），文件夹浏览对话框复用系统 `System.Windows.Forms.FolderBrowserDialog`，因此不引入任何第三方依赖；程序为控制台子系统，批处理调用 `copy` / `install` 时会阻塞等待并返回退出码。

## 快速使用

### 图形界面

1. 将 `GPUDriverAutoInstallGUI_v1.0.2.20261229.exe`、`GPUDriverAutoInstall.ini`、`GPUDeviceNames.txt` 放在同一目录。
2. 双击运行，UAC 确认后即可获得管理员权限。
3. 在「配置设置」中确认共享目录（默认 `\\gjs\技术共享文件夹\_Drivers\GPU`）与本机 Drivers 目录，也可点击「浏览」修改。
4. 回到「检测与安装」页，程序自动检测显卡并列出方案；点击「开始安装」「仅复制驱动」或「仅安装驱动」。

### 命令行

在已提权的命令提示符中调用（会等待执行结束）：

```bat
set "EXE=GPUDriverAutoInstallGUI_v1.0.2.20261229.exe"
"%EXE%" copy                     :: 打开主界面展示进度，仅复制驱动到本机 Drivers
"%EXE%" install                  :: 打开主界面展示进度，仅安装本机 Drivers 中匹配的驱动
"%EXE%" copy --dry-run           :: 打开主界面展示检测与选型计划，不实际复制
"%EXE%" copy --share "\\server\share\GPU" --local "D:\Drivers"
"%EXE%" install --elevate        :: 非管理员时自动 UAC 提权，提权后同样在主界面展示安装进度
"%EXE%" install --no-upload-log  :: 不同步日志到共享目录
"%EXE%" help                     :: 仅在终端输出用法
```

**进度展示（与正常打开界面一致）**：`copy` / `install` 不再只在终端输出日志，也不会新建独立进度窗口，而是直接启动程序主界面并复用同一套流程——检测页的显卡/共享驱动包/安装方案、右侧实时运行日志、底部状态栏与进度条全部实时更新，覆盖以下状态：

| 阶段 | 界面状态栏 | 进度条 / 日志 |
| --- | --- | --- |
| 开始 | `就绪` / `准备复制...` / `准备安装...` | 记录命令行模式、共享/本机目录与计划列表 |
| 执行中 | `复制中 XX%` / `安装中...`（附带当前文件名） | 复制按百分比推进；安装为不确定进度并实时输出安装程序日志 |
| 完成 | `复制完成` / `安装完成` | 进度条 100%，日志给出结果与安装后显卡状态 |
| 失败 | `失败` / `复制部分失败` / `安装部分失败`（红色） | 实时日志与终端同步给出失败原因与失败项数 |

- 命令行模式的主窗口以最小化且不激活的方式启动（最小化到后台、不显示任务栏按钮），不会弹出前台窗口或抢占用户焦点；界面仍按同一流程实时更新状态与进度。手动双击启动时保持原有正常显示行为。
- 命令行模式会禁用界面上的安装/复制/停止按钮，避免人工误操作打断脚本；`--share`、`--local`、`--no-upload-log` 会在界面中同样生效。
- 流程结束（完成或失败）后，界面保留最终状态约 2.5 秒后自动关闭，并返回对应退出码；终端同步输出完整日志与最终退出码，批处理可正常等待。
- `--elevate` 在 `install` 且当前非管理员时先请求 UAC 提权，提权后的进程同样打开主界面展示安装进度，原进程等待其结束并返回相同退出码。
- 只有 `help` 与参数错误保持纯终端输出、不打开界面。

选项：`--share <路径>`、`--local <目录>`、`--dry-run`、`--elevate`、`--no-upload-log`。

退出码：`0` 成功｜`1` 部分或全部失败｜`2` 参数错误｜`3` 未检测到受支持的显卡｜`4` 需要管理员权限或提权被取消｜`5` 共享目录不可访问｜`6` 无可用驱动方案或本机缺少驱动包｜`7` 运行异常。

> 命令行日志使用系统默认控制台编码（中文 Windows 为 GBK/CP936）。程序为控制台子系统，双击启动 GUI 时会自动隐藏多余的控制台窗口；由 `cmd` 等控制台调用时不会隐藏调用方窗口。

## 配置说明（`GPUDriverAutoInstall.ini`）

```ini
[General]
SharePath=\\gjs\技术共享文件夹\_Drivers\GPU
LocalDir=C:\Users\2\Desktop\Drivers
LogName=Install GPU Driver.log.txt
RemoteLog=\\gjs\技术共享文件夹\_Drivers\GPU\Install GPU Driver.log.txt
UploadLog=true
PingHost=gjs
InstallTimeoutMinutes=30
CopyRetries=3

[Intel]
LegacyMaxVersion=101.2140
Uhd750MaxVersion=101.8999
ArcMinVersion=101.9000

[Args]
Nvidia=-s -noreboot
AMD_B=-INSTALL
AMD_A=-INSTALL
AMD_Vega=-INSTALL
AMD_6500XT=-INSTALL
Intel=-o -s -f --outputFullLog --terminateProcesses
```

部署到其他机器时，按实际环境修改 `SharePath`、`LocalDir`、`RemoteLog` 即可；静默参数仅在 `[Args]` 中生效，不再显示于安装界面与运行日志。

## 重新编译

仅在手动双击 `build_gui.bat` 时执行编译，无后台监听或计划任务。修改源码后双击 `build_gui.bat` 即可重新编译。脚本自动从 `GPUDriverAutoInstallGUI.cs` 的 `Version` 常量读取版本号，生成 `GPUDriverAutoInstallGUI_v<版本号>.exe`；以后只需改源码中的 `Version`，产物文件名与界面/命令行显示的版本会自动同步。脚本调用 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，参数为 `/platform:x64 /target:exe`，引用系统自带的 WPF 程序集（`WindowsBase.dll`、`PresentationCore.dll`、`PresentationFramework.dll`、`System.Xaml.dll`），并嵌入图标与管理员清单。

## 注意事项

- 仅复制驱动不会执行安装；仅安装驱动不会访问共享目录，适用于离线安装已复制好的包。
- 「本机 Drivers 现有驱动」列表仅显示按厂商官方命名识别出的显卡驱动安装包，目录中的其他程序或非显卡驱动会被忽略；安装时严格按“③ 勾选安装项与选择版本”中已勾选的显卡执行，取消勾选后不会安装对应驱动。
- 选型依据为共享目录中的驱动包文件名与版本，新增驱动包请遵循厂商官方命名（如 `gfx_win_*`、`14_win_*`、`arc_win_*`、`whql-amd-software-adrenalin-edition-*-win11-a.exe` / `-win11-b.exe` / `-vega-polaris.exe`、`621.47-desktop-win10-win11-64bit-international-dch-whql.exe`）。
- 安装由各厂商官方静默安装程序完成，部分驱动可能要求重启；返回相应退出码时程序会提示择机重启。
