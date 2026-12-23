# BatteryStrings 1.2.2 发布说明

| 项目 | 说明 |
| --- | --- |
| 发布日期 | 2026-12-23 |
| 版本 | 1.2.2 |
| 基线 | v1.2.1 |
| 自动化回归 | 76 / 76 通过（新增 2 项开机自启 / 最小化恢复回归） |
| 真机验证 | MCHOSE A7 V3 Ultra+，MC，82%，`--tray` 启动隐藏，托盘点击恢复完整窗口 |

## 修复内容

修复开机自启（`--tray`）后，从托盘中点击打不开完整窗口的问题。

**根因**：隐藏或最小化启动时窗口客户区宽度为 0，启动扫描完成后 `LayoutDevice` 用 `ClientSize.Width / 416` 计算缩放系数得到 0，把电池面板、状态文字和按钮等控件全部折叠为 0 尺寸，并把窗口客户区设为 0×0，窗口被系统压成 136×39 的最小碎片。之后托盘点击虽然恢复了窗口，但看到的只是无法使用的极小窗口。

**修复**：

- `LayoutDevice` 改用 `LayoutScale`：正常显示时按客户区宽度换算缩放，隐藏或最小化时退回系统 DPI，不再出现 0 倍缩放；窗口尺寸按 DPI 与设备数量（单设备 416×292、多设备 416×324 的逻辑尺寸）重新计算，而非沿用 0 宽度。
- 托盘恢复（`RestoreWindow`）先退出最小化再显示，始终按当前 DPI 与设备数量重套完整布局，并确保窗口位于屏幕工作区内，避免窗口落在屏幕外。
- 托盘单击切换增加完整性判断：只有可见、非最小化且尺寸有效的窗口才执行隐藏，异常尺寸一律走恢复流程。
- 开机自启改为首次显示完成后真正隐藏（原先在 `Load` 中调用 `Hide()` 会被首次显示覆盖，残留为“最小化且可见”状态）；同时移除 `ShowInTaskbar` 的运行时切换，避免每次恢复或关闭到托盘时重建窗口句柄（顺带避免 HID 设备通知句柄失效）。

## 验证

- 自动化回归：76 / 76 全部通过。新增：
  - `beta3 hidden startup scan refresh keeps window full-size and tray click restores complete layout`
  - `beta3 layout while minimized and tray restore keeps full window and stable handle`
- 复现对照：修复前在隐藏/最小化状态执行扫描刷新后恢复，窗口为 `136×39`（客户区 `130×10`）；修复后保持 `416×292` / `416×324`，托盘恢复完整窗口且窗口句柄不变。

正式 EXE 位于 `dist/BatteryStrings.exe`，自动化记录见 `dist/BatteryStrings-1.2.2-tests.txt`，源码包见 `dist/BatteryStrings-1.2.2-source.zip`。
