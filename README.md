# 迈从 MCHOSE 鼠标电量显示 · BatteryStrings

> 免安装的 Windows 托盘鼠标电量监控工具：常驻系统托盘，实时显示迈从 MCHOSE 鼠标的剩余电量与充电状态。

BatteryStrings 1.2.0-beta.1 是一个单文件绿色工具（约 160 KB，依赖系统自带的 .NET Framework 4.x），双击即可运行。它通过 HID 直接与鼠标接收器/有线设备通信，不依赖官方驱动，托盘图标实时显示电量，支持磁吸充电实时推送、多设备独立状态、智能刷新、分级电量通知与开机自启。当前开发分支基于稳定标签 `v1.1.3`，详见 [`BETA1_RELEASE.md`](BETA1_RELEASE.md)。

## 界面预览

![BatteryStrings 主窗口：MCHOSE A7 V3 Ultra+，有线连接，电量 89%，未充电](docs/images/main-window.png)

<p align="center"><sub>主窗口实机截图：MCHOSE A7 V3 Ultra+ · 有线连接 · 电量 89% · 未充电</sub></p>

## 功能特性

- **三套协议支持**：覆盖迈从 MC、E5、LC 三代协议，适配 2.4G 无线、有线与蓝牙连接，可读取电量、充电状态、满电标志、连接模式与固件版本。
- **Win11 风格圆角电池托盘图标**：按电量五档配色（≥60% 绿、31–59% 青、16–30% 黄、6–15% 橙、≤5% 红），充电时显示闪电、满电时显示对勾；无数据/离线为灰色轮廓。
- **磁吸充电实时推送**：监听 HID 输入报告（FF01 子类型 02），充电状态变化即时反映到图标与界面，无需等待轮询；随后自动补一次电量扫描校准百分比。
- **多设备独立状态**：同时接入多个鼠标时各自维护电量、连接与离线状态，下拉框自由切换，推送只更新对应设备，不会把选择跳回别的设备。
- **分级电量通知（1.2.0-beta.1）**：20% / 10% / 5% 三档 Windows 托盘通知，跨档只提示最高严重等级，同一放电轮次不重复；充电回升至 25% / 15% / 10% 后恢复对应档位提醒资格，提醒状态按物理设备保存并在重启后保留；充电、离线、未知、读取失败等状态不触发低电量提醒；可选充满提醒默认关闭，仅接受协议确认的 100% 充满状态。
- **智能刷新策略**：根据窗口是否可见、是否充电、电量高低自动调整扫描间隔；手动“立即刷新”可绕过退避。
- **常驻托盘与开机自启**：关闭窗口时最小化到托盘（可在托盘菜单关闭“常驻托盘”）；开机自启写入当前用户启动项并以 `--tray` 静默启动。
- **主窗口**：设备名、带过渡动画的大号电池电量卡片、状态文字、连接方式、立即刷新、智能自动刷新开关与“设备详情”。
- **设备详情与诊断**：展示设备名、VID / PID、协议、固件版本、连接方式、电量、状态、数据来源、更新时间与监听接口数，一键复制诊断信息。
- **可靠的工程实现**：单实例互斥、HID 扫描在独立子进程内执行并带超时、失败指数退避、热插拔监听与代次校验、休眠唤醒后自动重扫、结构化日志轮转与崩溃日志。
- **命令行模式**：`-c` / `--cli` 输出文本结果，`--sniff` 抓包调试，便于脚本调用与问题反馈。

## 快速开始

1. 下载 [`dist/BatteryStrings.exe`](dist/BatteryStrings.exe)（或 Release 附件）。
2. 双击运行，程序出现在系统托盘并自动检测鼠标。
3. 双击托盘图标打开主窗口，右键打开托盘菜单。

**系统要求**：Windows 10 / 11（x64 或 x86），系统自带 .NET Framework 4.x，无需安装任何运行库。

> 协议逆向自 MCHOSE 官方网页驱动，具体型号的兼容性取决于实际设备与固件版本，详见[兼容性与已知限制](#兼容性与已知限制)。

## 使用说明

### 托盘菜单

| 菜单项 | 作用 |
| --- | --- |
| 打开窗口 | 显示主窗口（也可双击托盘图标） |
| 开机自启 | 勾选后在 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 写入 `BatteryStrings`，登录后按配置以 `--tray` 静默启动 |
| 常驻托盘 | 勾选后点击关闭按钮仅隐藏到托盘；设置保存在 `settings.json` 的 `closeToTray` |
| 设备详情 | 打开诊断信息窗口，可点击“复制诊断信息” |
| 退出 | 彻底退出并释放托盘、监听与图标缓存 |

### 主窗口

- 顶部显示设备名称、连接方式与当前协议；多设备时出现下拉框切换。
- 中间为电池电量卡片与状态文案（充电中 / 已充满 / 放电中 / 未充电 / 离线 / 读取失败等）。
- **立即刷新**：立即执行一次扫描。
- **智能自动刷新**：按下方策略自动扫描；关闭后仅手动刷新，设置同步到 `settings.json` 的 `smartRefresh`。
- **设备详情**：查看并复制完整诊断信息。

### 智能刷新间隔

| 场景 | 间隔 |
| --- | --- |
| 主窗口可见（前台） | 5 秒 |
| 仅托盘常驻（后台） | 30 秒 |
| 充电中 | 10 秒 |
| 低电量（< 20%） | 15 秒 |
| 未检测到设备 | 30 秒 |
| 接收器在线但鼠标离线 | 60 秒 |

## 配置（1.2.0-beta.1）

配置统一保存在 `%LocalAppData%\BatteryStrings\settings.json`，采用“临时文件写入 + 原子替换”保存：

```json
{
  "schemaVersion": 1,
  "startupHidden": true,
  "closeToTray": true,
  "smartRefresh": true,
  "realTimeListener": true,
  "notifications": {
    "low20": true,
    "low10": true,
    "low5": true,
    "fullyCharged": false
  },
  "historyEnabled": false,
  "notificationState": {}
}
```

- 首次运行会只读迁移旧注册表中的 `ResidentTray` 与启动隐藏选择，旧值保留，便于回退 `v1.1.3`。
- 配置文件损坏时会保留为 `settings.json.corrupt-<时间戳>`，并以默认值重新生成。
- `notificationState` 按物理设备保存已提醒档位，用于重启后防重复，一般无需手动修改。
- Beta.1 尚未提供独立设置窗口，直接编辑 JSON 后重启程序生效；设置面板与诊断增强计划在 beta.2 提供。

## 命令行参数

| 参数 | 说明 |
| --- | --- |
| `-c`、`--cli` | 以命令行方式扫描一次并输出设备、协议、电量、充电/满电状态、连接模式与固件版本 |
| `--version` | 输出版本号与发布日期 |
| `--sniff [秒]` | 抓取 HID 通信到当前目录的 `sniff_log.txt`，默认 120 秒 |
| `--tray` | 启动后不显示主窗口，仅驻留托盘（开机自启使用） |
| `--saveicon` | 调试用：导出当前托盘图标到 `icon_dump.png` |
| `--log-dir <目录>` / `--log-fallback-dir <目录>` | 指定主日志目录与回退日志目录（也可用环境变量 `BATTERYSTRINGS_LOG_DIR` / `BATTERYSTRINGS_LOG_FALLBACK_DIR`） |

`--scan-worker` 与 `--test-instance` 为内部参数（分别用于扫描子进程隔离与自动化测试的多实例隔离），一般无需使用。

## 数据与日志

- 配置位于 `%LocalAppData%\BatteryStrings\settings.json`；开机自启仍以 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `BatteryStrings` 项为准。
- 日志位于 `%LocalAppData%\BatteryStrings\Logs`，分为 `app.log`（运行事件）、`error.log`（错误聚合）与 `crash.log`（未处理异常）；单文件上限 1 MB、保留 5 份轮转并自动清理 14 天前的记录。目录不可写时自动回退到 `%TEMP%`，日志写入失败不影响主流程。
- 反馈问题时，可在“设备详情”中复制诊断信息并附上日志目录里的相关文件。

## 从源码构建与测试

需要 Windows 自带的 .NET Framework 4.x C# 编译器（`C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe`）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools/run-tests.ps1
```

- `tools/build.ps1` 将 `src/` 编译为 `dist/BatteryStrings.exe` 并输出 SHA256。
- `tools/run-tests.ps1` 编译并运行回归测试，当前 56 项全部通过（原 45 项覆盖协议解析、扫描调度与超时隔离、HID 监听与推送合并、多设备注册表、刷新策略、托盘文本与图标缓存、日志轮转等；1.2.0-beta.1 新增 11 项通知、配置持久化与恢复专项）。
- `tools/soak-monitor.ps1` 可用于长时间常驻稳定性观察。

## 项目结构

```text
src/
  BatteryStrings.cs        程序入口、HID 协议（MC / E5 / LC）、托盘与主窗口
  Settings.cs              统一 JSON 配置、迁移与损坏恢复
  BatteryNotifications.cs  分级电量通知与防重复状态机
  DeviceRegistry.cs        多设备状态注册表与推送合并
  Listener.cs              HID 输入报告监听（磁吸充电实时推送）
  ScanCoordinator.cs       扫描调度、退避重试与超时控制
  ScanWire.cs              扫描子进程隔离的通信协议
  RefreshPolicy.cs         智能刷新间隔与充电探针
  Diagnostics.cs           版本信息、结构化日志与资源统计
  TrayText.cs              托盘悬停文本（63 字符上限保护）
tests/                     56 项自动化回归测试
tools/                     构建、测试、图标生成与常驻观察脚本
dist/                      预编译的 BatteryStrings.exe 及 Beta 交付物
```

## 兼容性与已知限制

- **协议来源**：三套协议均逆向自 MCHOSE 官方网页驱动，不同型号/固件的实际行为可能有差异；兼容性取决于设备真实上报的数据。
  - `MC`：新一代鼠标（A5 V3 / A7 V3 / K7 V2 / K5 Ultra / R7 等），report ID `0x4D`，设备信息命令 `0x0900`。
  - `E5`：Feature Report `0x11`、命令 `0x06`，字节取反编码。
  - `LC`：Feature Report `0x06`、命令 `0x87`，仅支持有线电量查询。
- 仅支持 Windows。
- 1.2.0-beta.1 尚未进行真实鼠标通知展示、睡眠唤醒、跨屏 DPI 及长期常驻实机验收。
- 长时间常驻与跨屏 DPI 场景尚未完成实机验收。

## 许可证

本项目基于 [MIT License](LICENSE) 开源。