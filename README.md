# 桌面伴侣

把平板变成电脑的桌面副屏：时钟、天气、正在播放的音乐、Agent 任务进度，以及可触控的镜像/扩展副屏。电脑侧只负责采集与转发，平板侧负责展示与交互，两者通过 USB 直连通信。

## 功能

| 能力 | 说明 |
| --- | --- |
| 主舞台 | 大字时钟、日期与农历、实时天气与三日预报 |
| 音乐 | 封面、同步歌词、播放进度、播放/暂停/上一首/下一首 |
| Agent 任务 | 浮层展示正在运行的 Agent 任务与耗时，可拖动、可展开 |
| 工具 | 番茄钟、倒计时、秒表、喝水提醒（动画宠物，点击打卡） |
| 副屏 | 镜像主屏或扩展桌面，单指触控、双指滚动回传电脑 |
| 设置 | 连接、提醒、天气、显示、后台与帮助（常见问题） |

## 组成

| 目录 | 内容 |
| --- | --- |
| `src/PcCompanion.Core` | PC 核心：协议、ADB、SMTC 媒体、Agent 采集、副屏编码、VDD 驱动 |
| `src/PcCompanion.Desktop` | PC 桌面控制台（WPF）与系统托盘 |
| `src/PcCompanion.Cli` | PC 命令行入口（调试用） |
| `android/` | 平板/手机端（Kotlin + Jetpack Compose） |
| `tests/` | PC 端 xUnit 单元与集成测试 |
| `docs/` | 通信协议与各阶段测试矩阵 |
| `publish/` | 已构建的安装包 |

通信方式：USB + `adb reverse`，NDJSON 协议 v1。端口固定为控制 `17860`、媒体资源 `17861`、副屏视频 `17862`。

## 环境要求

- Windows 10 1809 及以上（需 SMTC 与桌面复制接口）
- Android Platform-Tools（`adb` 需在 PATH 中，或在配置中指定路径）
- Android 15 及以上设备（`minSdk 35`），优先适配小米 Pad 6 Pro，兼容手机竖屏
- 可选：
  - 网易云音乐 Windows 客户端需安装 BetterNCM + InfLink-rs，进度条才会同步
  - 本机运行 NeteaseCloudMusicApi（默认 `127.0.0.1:3000`）可提高在线歌词命中率
  - Node.js（仅运行 NeteaseCloudMusicApi 时需要）

## 快速开始

1. 电脑运行 `publish/DesktopCompanion/DesktopCompanion.exe`，窗口可关闭驻留托盘。
2. 平板安装 `publish/Android/DesktopCompanion-0.7.1.apk`。
3. 用数据线直连电脑，在平板开发者选项中开启 USB 调试，并在弹窗中点“允许”。
4. 平板自动连接并进入主舞台；首次启动会显示连接引导。

## 使用

- **主舞台**：点击屏幕显示控件，10 秒无操作自动隐藏。右上角功能胶囊打开设置、工具与副屏，左上角在时钟与音乐之间切换。
- **副屏**：功能胶囊 → 副屏。镜像模式无需任何驱动；扩展模式需先在电脑端安装扩展屏驱动（同意 UAC 授权），之后在副屏页点重试。
- **扩展屏驱动**：桌面伴侣窗口“扩展屏”卡片提供安装/修复与删除入口，删除后镜像模式不受影响。
- **遇到问题**：设置 → 帮助 → 常见问题，按现象列出原因与处理方法。

## 配置与日志

- 配置文件：`%LOCALAPPDATA%\DesktopCompanion\config.json`
- 日志目录：`%LOCALAPPDATA%\DesktopCompanion\logs`（控制台“打开日志”可直接进入）
- 控制台“导出诊断”会生成一份包含连接、媒体与副屏状态的报告，便于排查。

常用配置项：

| 键 | 默认值 | 说明 |
| --- | --- | --- |
| `Port` | `17860` | 控制端口，媒体与副屏端口在其基础上递增 |
| `AdbPath` | 空 | 指定 adb 可执行文件路径，留空则自动查找 |
| `Serial` | 空 | 多设备时指定序列号 |
| `OnlineLookupEnabled` | `true` | 关闭后 PC 不发起任何外联请求（在线歌词与封面） |
| `NeteaseCloudMusicApiUrl` | `http://127.0.0.1:3000` | 自建歌词源地址，优先级在 QQ 音乐官方之后；留空即跳过 |
| `Mirror.Port` | `17862` | 副屏视频端口 |

## 从源码构建

PC 端（.NET 8 SDK）：

```powershell
dotnet build DesktopCompanion.sln -c Release
dotnet test DesktopCompanion.sln -c Release
dotnet publish src/PcCompanion.Desktop/PcCompanion.Desktop.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

Android 端（JDK 17 + Android SDK API 35）：

```powershell
cd android
.\gradlew.bat testDebugUnitTest
.\gradlew.bat assembleRelease
```

Release APK 使用 `android/keystore` 下的侧载证书签名，证书口令写在 `android/local.properties`（该文件不入库）。

## 已知限制

- 仅支持 USB 连接，不支持无线 ADB。
- 扩展屏依赖内置的 Virtual Display Driver（MIT，SignPath 签名），安装与删除都需要管理员权限。
- 在线歌词只采用歌名、歌手、专辑都匹配的版本，Live 与翻唱版本不采信。
- 副屏触控在系统缩放下已按物理像素校准，但仍建议在主屏与扩展屏使用相同缩放比例。
