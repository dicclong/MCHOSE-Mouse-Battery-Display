# 迈从 MCHOSE 鼠标电量显示

BatteryStrings 1.1.3 是 Windows 托盘鼠标电量监测工具，支持 MCHOSE 设备的 MC、E5、LC 协议（具体型号兼容性取决于实际设备报告）。

- 经典圆角电池托盘图标、五档电量配色和充电/满电状态
- 磁吸充电实时推送、独立设备状态、智能刷新
- 主窗口、常驻托盘、开机自启及可复制诊断信息
- 45 项自动化回归测试通过，长期常驻及跨屏 DPI 尚未完成实机验收

## 使用与构建

运行 `dist/BatteryStrings.exe`。从源码构建和测试需要 Windows 自带 .NET Framework C# 编译器：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools/run-tests.ps1
```

源码位于 `src/`，回归测试位于 `tests/`，工具及构建脚本位于 `tools/`。本地历史测试记录保留在工作区。
