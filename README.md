# BluePhoneNotify

Windows 端商业级深色 **Android USB 手机实时模拟器 · 原生键鼠游戏工作台 · 短信与通知本地同步套件**（.NET 10 + WinForms + DWM 零拷贝合成 + `scrcpy 5.0.1`）。

## 核心特性

- **启动即模拟器主工作台**：
  - **DWM 1:1 物理像素合成 + OpenGL 三线性 Mipmap 超清原画 + 超低延迟音频**：动态将离屏渲染缓冲区与高分屏（125%/150%/200% DPI）画布物理像素 1:1 点对点对齐（通过 `DwmQueryThumbnailSourceSize` 消除跨进程 DPI 缩放与二次重采样发虚），默认启用 OpenGL 3.0+ GPU 三线性 Mipmap 抗锯齿过滤、`原生全分辨率 + H.265 (HEVC) + 40~64 Mbps` 超清原画编码及 USB `RAW 15ms` 无损低延迟音频流（支持 60 / 90 / 120 FPS 与一键超清预设切换）。
  - **模拟器侧边快捷控制栏与原生输入法直打**：点击手机画面任意输入框即可直接调用电脑原生输入法（微软拼音 / 搜狗 / 微信输入法等，候选框自动跟随手机点击光标位置）流畅输入中英文与表情；内置多字短语原子合并与剪贴板节流队列，杜绝连打丢字；右侧竖置快捷栏一键控制旋转、通知栏/控制中心、快速截图、MP4 录屏、物理息屏/亮屏、音量加减及 Android 三大导航键（返回 / 桌面 / 多任务），并支持 `.apk` / 普通文件拖入画面自动安装或传输至 `/sdcard/Download`。
- **专业手游键鼠引擎（FPS / MOBA / RPG）**：
  - **原生 `WM_INPUT` Raw Input 1:1 转向**：无系统指针加速干扰的亚像素平滑视角控制，支持 FPS 准星锁定与 RPG 按住右键转视角，内置开火垂直压枪调节。
  - **`Alt` 呼出鼠标奔跑不断触**：支持单击切换或按住 `Alt` 呼出自由鼠标（舔包、点地图、滚轮翻背包），期间仅释放视角与鼠标开火键，**`WASD` 移动轮盘保持连续奔跑不断触**；支持 `Shift` 轮盘外推锁定疾跑。
  - **丰富战术组件与全键位支持**：单方案最多 **64** 个绑定（动态 10 指触控槽位分配），涵盖普通点击/长按、高频连点宏（2–40 CPS）、方向划屏手势（可视化拖拽起点与终点箭头）、小眼睛自由观察（`V` 键独立环顾）及滚轮上下切枪；完整支持 **`Tab`、`CapsLock`、空格、回车、方向键、符号键、小键盘及鼠标侧键/中键**。
  - **内嵌零画面缩放键位编辑器 & `F12` 透视 HUD**：进入键位编辑时窗口自动向外侧展开属性抽屉，**手机画面区域保持 100% 原始像素不缩放、零卡顿**；所有改动自动持久化落盘，支持自由创建自定义名称方案与任意方案改名（`Data/mapping-*.json`）；游玩时按 `F12` 随时开关半透明键位提示浮层。
- **独立呼出子窗口（不遮挡/不中断模拟器画面）**：
  - **`✉ 消息同步 ↗`**：独立深色子窗口实时增量同步并备份手机短信与通知至本地 `Data/` 目录（永不上传），保留圆角气泡、点击展开收起、按住拖拽滚动、全文搜索分类与尾部损坏自动隔离恢复。
  - **`⚙ 设备与文件 ↗`**：独立子窗口实时监控电量、充电状态、电池与 CPU/GPU 传感器温度、温控状态、内存与存储，支持截图、MP4 录屏校验及 `/sdcard` 目录可视化上传下载。
- **通用 ADB 服务纯协议直连 & 多项目共享 ADB 管道复用 & 在线覆盖更新**：
  - **自建通用 ADB 服务与既有 ADB 全兼容直连**：内置纯 C# ADB Smart-Socket & Sync v1 协议栈 (`AdbSmartSocketClient`)、无头 CLI 垫片 (`AdbCliShim`) 与进程内端口转发桥 (`LocalAdbForwardBridge`)。自动探测电脑上自建的通用 ADB 转接/代理服务（支持 IPv4/IPv6 双栈及自定义 `host:port`）或其他项目（Unity / Android Studio）已拉起的 ADB 守护进程，**绝不误将非 `adb.exe` 服务进程当作客户端执行，绝不因协议版本差异发送 `host:kill`，且无需外部代理实现 `adb forward` / `reverse` / `exec:` 即可完整跑通 120FPS 音画串流、F8 键鼠触控、无损截图、文件收发与短信通知同步**！
  - **`ADB诊断`**：支持查看当前接入模式、直接输入任意自定义通用 ADB 服务地址（`host:port`）一键接入，以及 Windows 底层 `WinUSB ADB Interface` 硬件在位检测与授权密钥修复。
  - **GitHub Release 在线更新**：启动自动静默检查新版本，顶栏亮起 `⬆ 更新 vX.Y.Z` 提示，点击即可查看更新日志、校验 `SHA-256` 并**一键原地覆盖升级重启**（完整保留 `Data/` 数据与键位）。
- **Android 15+ 物理屏幕省电控制**：单条 `scrcpy-server` 控制通道同时承载键鼠触控与物理面板息屏降温，程序退出（`×`）自动在受控超时内恢复手机亮屏并保留恢复日志兜底。

## 安装与下载

前往本仓库 **Releases** 页面下载最新发布包：
- **图形安装向导（推荐）**：`BluePhoneNotify-Setup-v2.1.0-win-x64.exe`（内置 .NET 10 运行时、投屏组件与 19 键 `Default 默认` 战术方案，支持 1:1 物理像素超清原画投屏、自定义通用 ADB 服务纯协议直连、多项目 ADB 无损共享复用、在线一键覆盖更新并完整保留 `Data/` 数据）。
- **绿色便携版**：`BluePhoneNotify-Portable-v2.1.0-win-x64.zip`（解压后双击 `PhoneNotify.exe` 即可运行）。

## 仓库结构

```text
├── src/                                  # .NET 10 WinForms 主程序源码
│   ├── Assets/                           # 多分辨率矢量品牌图标 app.ico
│   ├── Domain/                           # 键位方案、模拟器配置、键码映射、视口数学与解析器
│   ├── Infrastructure/                   # ADB 客户端、Scrcpy 5.0.1 双向控制协议、RawInput、原子存储
│   ├── Application/                      # 10指键鼠映射状态机、工作台控制器、消息同步与物理屏服务
│   └── UI/                               # 商业化深色主题控件、模拟器工作台、DWM 叠层、消息与设备子窗口
├── installer/BluePhoneNotify.Installer/  # 独立图形化 Windows 安装与卸载向导工程
├── tests/PhoneNotify.Tests/              # 38 项自动化单元测试与多 DPI 离屏渲染校验套件
├── scripts/
│   ├── fetch-deps.ps1                    # 从 Genymobile/scrcpy 官方 Release 自动拉取并校验二进制依赖
│   ├── generate-icon.ps1                 # 生成多分辨率矢量应用图标
│   └── build-release.ps1                 # 一键构建图形安装包 Setup.exe、便携版 ZIP 与 SHA256 校验清单
├── .github/workflows/
│   ├── ci.yml                            # Push / PR 自动编译与无头测试流水线
│   └── release.yml                       # Tag 触发自动打包并发布 GitHub Release 安装包
└── build.ps1                             # 本地一键单文件编译 + 38 项全量自测 + 高 DPI 布局检查
```

## 从源码构建与打包

本仓库不包含第三方预编译二进制（`adb.exe`、`scrcpy.zip` 等在首次构建时由 `scripts/fetch-deps.ps1` 自动从官方 Release 下载并校验 SHA-256）：

```powershell
# 1. 编译单文件主程序并运行全量 38 项自动化测试与高 DPI 布局校验
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 2. 构建 Release 图形安装包 (Setup.exe) 与绿色便携版 (Portable.zip)
powershell -ExecutionPolicy Bypass -File .\scripts\build-release.ps1 -Version 2.1.0
```

打包产物输出至 `artifacts\release\`：
- `BluePhoneNotify-Setup-v2.0.6-win-x64.exe`
- `BluePhoneNotify-Portable-v2.0.6-win-x64.zip`
- `SHA256SUMS.txt`

## 调试与测试命令

- **UI 模拟预览模式**（无需连接手机、不读写本地数据）：
  ```powershell
  .\artifacts\publish\PhoneNotify.exe --ui-test
  ```
- **按模块过滤执行测试**：
  ```powershell
  .\artifacts\tests\PhoneNotify.Tests.exe --filter Input/
  ```

## 隐私与开源许可

- 所有短信、通知、截图、录屏及自定义键位方案均仅保存在本地运行目录 `Data/` 下，**零联网上传，且已被 `.gitignore` 严格排除**。
- 投屏与控制协议基于 [Genymobile/scrcpy](https://github.com/Genymobile/scrcpy)（v5.0.1，详见 [SCRCPY-LICENSE.txt](SCRCPY-LICENSE.txt) 与 [SCRCPY-SOURCE.txt](SCRCPY-SOURCE.txt)）。
