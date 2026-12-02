# PhoneNotify

Windows 端 Android USB 手机通知/短信同步与 DWM 实时投屏键鼠工作台（.NET 10 + WinForms）。

## 核心特性

- **短信与通知本地同步**：通过 ADB 自动读取并持续增量同步手机短信与当前通知；支持尾部损坏修复与原子落盘，所有记录均保存在本地 `Data/` 目录（永不上传）。
- **DWM 实时投屏工作台**：基于 Windows DWM Thumbnail 合成实时画面，支持独立视角缩放（50%–400%）、中键平移、非模态拖窗、横竖屏自动跟随以及逐像素 Alpha 按键编辑叠层。
- **自定义键鼠映射**：内置通用预设（`FPS 默认` / `通用默认`）并支持自定义增删改方案（`Data/mapping-*.json`）；支持 WASD 八方向轮盘、8 个独立触点绑定、亚像素 FPS 鼠标视角控制，以及 `F8` 捕获开关 / `F1` 视角锁定 / `Alt` 临时释放 / 失焦自动释放。
- **Android 15+ 物理屏幕控制**：与工作台共用单条 `scrcpy-server` 控制通道，实现连接自动关屏与退出自动亮屏恢复，带故障日志重试且不强制唤醒已睡眠设备。
- **设备状态与共享文件管理**：实时查看电量、温度传感器、温控状态、内存与存储，支持截图、无声录屏（MP4 完整性校验）与 `/sdcard` 目录上传下载。

## 仓库结构

```text
├── src/                        # .NET 10 WinForms 源码
│   ├── Domain/                 # 数据模型、方案校验、视口数学及纯文本/二进制解析器
│   ├── Infrastructure/         # IAdbClient、按需解压、Scrcpy 单通道复用、DWM 合成、原子存储
│   ├── Application/            # 设备监控、消息同步、物理屏服务、输入状态机、工作台控制器
│   └── UI/                     # Fluent Dark 主题、消息气泡列表、工作台视图、设备工具页
├── tests/PhoneNotify.Tests/    # 零第三方依赖的编译期强类型测试工程（基于 FakeAdbClient）
├── scripts/fetch-deps.ps1      # 从 Genymobile/scrcpy GitHub Releases 自动下载并校验依赖
├── .github/workflows/ci.yml    # GitHub Actions 自动构建与无头测试工作流
├── build.ps1                   # 一键单文件发布 + 全量自测 + 高 DPI 离屏布局检查
└── 使用说明.txt                  # 详细功能与快捷键使用指南
```

## 依赖获取与构建

本仓库**不包含第三方预编译二进制**（`adb.exe`、`AdbWinApi.dll`、`AdbWinUsbApi.dll`、`scrcpy.zip` 均通过 `.gitignore` 排除）。构建前或首次运行 `build.ps1` 时，会自动从官方 GitHub Releases 拉取 `scrcpy-win64-v5.0.1.zip` 并校验 SHA-256：

```powershell
# 可选：手动拉取并校验第三方依赖到 src/
powershell -ExecutionPolicy Bypass -File .\scripts\fetch-deps.ps1

# 发布单文件 EXE 并运行全量测试与高 DPI 离屏布局检查
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

发布产物输出在 `artifacts\publish\PhoneNotify.exe`；本地升级时先退出正在运行的 `PhoneNotify.exe` 与投屏进程，再替换运行目录 EXE 即可（保留本地 `Data/`）。

## 测试与调试

- **UI 模拟模式**（不连接手机、不写盘）：
  ```powershell
  .\artifacts\publish\PhoneNotify.exe --ui-test
  ```
- **按模块过滤运行测试**：
  ```powershell
  .\artifacts\tests\PhoneNotify.Tests.exe --filter Input/
  ```
- **独立生成离屏布局预览图**：
  ```powershell
  .\artifacts\tests\PhoneNotify.Tests.exe --render-preview .\artifacts\publish\previews
  ```
- **可选实机 / 可视化探针**（普通 `build.ps1` 不会执行）：
  - `PhoneNotify.Tests.exe --live-screen-probe <adb绝对路径> <USB序列号>`：在已授权设备上验证 Android 15+ 物理关屏、单控制通道滑动及退出恢复。
  - `PhoneNotify.Tests.exe --visual-resize-test` / `--native-drag-test`：基于 `SDL3.dll` 做动态 DWM 合成与拖窗验证。

## 隐私与本地数据

- 所有短信、通知、截屏、录屏及按键方案默认保存在程序同级 `Data/` 目录中，**不会被 Git 追踪**。

## 开源许可与致谢

- 投屏与控制后端基于 [Genymobile/scrcpy](https://github.com/Genymobile/scrcpy)（v5.0.1，详见 [SCRCPY-LICENSE.txt](SCRCPY-LICENSE.txt) 与 [SCRCPY-SOURCE.txt](SCRCPY-SOURCE.txt)）。
- 详细操作说明见 [使用说明.txt](使用说明.txt)。
