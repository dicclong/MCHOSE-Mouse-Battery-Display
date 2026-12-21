# BatteryStrings 1.2.0-beta.1 交付说明

发布日期：2026-12-21  
稳定基线：v1.1.3（7411e06）  
开发分支：beta/1.2.0

## 本版已交付

- 20%、10%、5% 三档低电量 Windows 托盘通知；点击通知可打开主窗口。
- 单次跨越多档只提示最高严重等级，同一放电轮次不重复提示。
- 20%/10%/5% 档分别在回升到至少 25%/15%/10% 后恢复提醒资格。
- 按物理设备独立保存提醒状态，程序重启后继续防重复。
- 充电、离线、未知、读取失败及无效电量状态抑制低电量通知。
- 可选充满提醒，仅接受 100% 且协议确认 Full/ChargeStatus=2 的状态；默认关闭。
- 统一 `%LocalAppData%\BatteryStrings\settings.json` 配置。
- 首次运行迁移旧 ResidentTray 与启动隐藏选择；旧注册表值保留，便于回退。
- 配置临时文件写入、Flush 与原子替换；损坏文件保留为 `settings.json.corrupt-*` 后恢复默认。
- 智能刷新、常驻托盘与实时监听开关接入统一配置；开机自启仍以系统 Run 项为准。

## 默认配置示例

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

Beta.1 尚无设置窗口；手动修改 JSON 后需重启程序。

## 自动化验证

- 原有回归：45 项通过。
- Beta.1 新增专项：11 项通过。
- 合计：56/56 通过，失败 0。
- 覆盖配置往返、原子保存、迁移、版本升级、损坏恢复、全部关键提醒序列、多设备、防重复、回差、重启持久化、状态抑制、开关及 MainForm 扫描集成。
- 原有模拟 HID 实时充电推送回归保持通过。

## 构建产物

- `dist/BatteryStrings.exe`：单 EXE，164352 字节。
- 文件版本：1.2.0.0；产品版本：1.2.0-beta.1。
- EXE SHA-256：`B39B20863B59D75F39DD1E27791069F4C93B862F0CD8726FFAEC1A75873CC11F`。
- `dist/BatteryStrings-1.2.0-beta.1-source.zip`：源码、测试与构建脚本。
- `dist/BatteryStrings-1.2.0-beta.1-tests.txt`：完整测试输出。
- `dist/SHA256SUMS.txt`：交付文件校验值。

复现命令：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/run-tests.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1
```

## 尚未验收与后续边界

- 未进行真实鼠标上的通知展示、充放电、多设备、睡眠唤醒及跨屏 DPI 实测。
- 未执行 500 次窗口/刷新压力、24/72 小时常驻等资源验收。
- 设置窗口、状态文案完善与诊断增强属于 beta.2。
- 可选七日历史、续航统计及压力/常驻验收属于 beta.3。
