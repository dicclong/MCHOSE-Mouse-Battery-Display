# 迈从 MCHOSE 鼠标电量显示

BatteryStrings 1.2.0-beta.1 是 Windows 托盘鼠标电量监测工具，支持 MCHOSE 设备的 MC、E5、LC 协议（具体型号兼容性取决于实际设备报告）。当前开发分支基于 v1.1.3 稳定标签。

- 经典圆角电池托盘图标、五档电量配色和充电/满电状态
- 磁吸充电实时推送、独立设备状态、智能刷新
- 20% / 10% / 5% 分级通知、防重复及充电回差，提醒状态跨重启保存
- 统一 JSON 配置、注册表选择迁移、原子保存、损坏文件备份与默认恢复
- 主窗口、常驻托盘、开机自启及可复制诊断信息
- 56 项自动化回归测试通过；实机、长期常驻及跨屏 DPI 尚未完成验收

## 配置

正式运行时配置位于 `%LocalAppData%\BatteryStrings\settings.json`。1.2.0-beta.1 默认开启三档低电量提醒，充满提醒默认关闭；设置面板计划在 beta.2 提供，本版可直接编辑 JSON，修改后重启程序生效。旧注册表值只读迁移并保留，便于回退到 v1.1.3。

## 使用与构建

运行 `dist/BatteryStrings.exe`。从源码构建和测试需要 Windows 自带 .NET Framework C# 编译器：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools/run-tests.ps1
```

源码位于 `src/`，回归测试位于 `tests/`，工具及构建脚本位于 `tools/`。Beta.1 交付说明见 `BETA1_RELEASE.md`。
