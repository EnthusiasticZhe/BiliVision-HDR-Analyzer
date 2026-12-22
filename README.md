# BiliVision HDR Analyzer

![BiliVision HDR Analyzer Banner](docs/banner.png)

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078D6)
![Runtime](https://img.shields.io/badge/.NET-9.0%20WinUI%203-512BD4)

专为 Windows 11 打造的原生态 **WinUI 3 + .NET 9** 哔哩哔哩杜比视界（Dolby Vision）/ HDR 客户端与**同帧亮度对比分析工具**。

本项目内置两套杜比视界渲染引擎——**Windows 11 原生 Media Foundation（MF）官方杜比视界引擎** 与 **桌面杜比 `libmpv`（`gpu-next` + `libplacebo` 满血 scRGB 16F）**，并支持通过 `F6` / `F7` 在同一台电视/显示器上对同一帧画面进行量化亮度对比与诊断，欢迎各位 OLED / MiniLED 玩家与开发者一起测试、讨论与完善！

> *English summary*: An open-source (GPL-3.0) native Windows 11 WinUI 3 client & dual-engine Dolby Vision laboratory tool comparing **Windows Native Media Foundation Official Dolby Vision** against **`libmpv` (`libplacebo` full scRGB 16F)** with exact same-frame luminance correlation reports (`F6`/`F7`).

---

## 核心特性

- **双杜比视界引擎无缝切换**
  - **原生 MF 官方杜比模式**：基于 Windows 11 Media Foundation 官方管线与自研 C++ `MfSignalProbe`（含 ETW 与 MediaEngine 呈现提交事件核对）。
  - **桌面杜比 `libmpv` 满血 scRGB 16F 模式**：基于 `libmpv (gpu-next)` + `libplacebo` 解析杜比视界 Profile 5 (`dvh1` / `dvhe`) RPU 动态元数据与 IPTPQc2 色域重映射，彻底告别普通播放器的绿紫偏色。
- **F6 / F7 同帧 HDR 亮度对比分析**
  - 使用 **Windows Graphics Capture** 采集全屏窗口 FP16 线性 scRGB 信号，按 Windows HDR 标度 `80 × (0.2126 R + 0.7152 G + 0.0722 B)` 换算为 nit 亮度。
  - `F6` 锁定 MF 参考帧显示时间戳；切换至 `libmpv` scRGB 16F 后按 `F7` 以 `absolute+exact` 精确定位（超过 `0.45` 帧偏差自动拒绝对比）。
  - 通过 `96 × 54` 分区对数亮度相关性（`>= 0.98`）与边缘相关性（`>= 0.94`）双重校验后，自动生成交互式 **`HDR-*.html`** 报告（含 `P10 / P50 / P95 / P99` 亮度分布及每 `4 × 4` 像素 `(MF / mpv − 1) × 100%` 色调映射差异表）。
- **实时诊断 HUD（按 `I` 键）与标记（`F8`）**
  - 实时查看片源编码、硬解状态（`d3d11va`）、色彩曲线、显示器峰值亮度、音频直通与丢帧数据。
- **绿色便携与标准安装双版本**
  - 32 项自动化测试通过；随 Releases 提供 MSI 安装包、绿色便携 ZIP、完整离线源码包与 `SHA256SUMS.txt` 校验。

---

## 下载与使用（v1.0.0）

请前往右侧 **[Releases](../../releases/latest)** 下载：

| 发行版本 | 体积 | 适用场景 |
|---|---:|---|
| `BiliVision-HDR-Analyzer-1.0.0-Setup-x64.msi` | ~129 MB | 标准当前用户安装版，带开始菜单快捷方式与完整卸载；配置存放在 `%LOCALAPPDATA%\BiliVision.HDRAnalyzer` |
| `BiliVision-HDR-Analyzer-1.0.0-Portable-x64.zip` | ~134 MB | 绿色免安装版，解压到可写目录运行 `BiliVision.HDRAnalyzer.exe`；数据独立保存在程序旁 `Data/` 目录（**分享或打包时请勿包含 `Data/` 目录**） |
| `BiliVision-HDR-Analyzer-1.0.0-Source.zip` | ~47 MB | 含随附 `libmpv-2.dll` 的完整离线源码归档 |

### 运行前提
- 推荐 **Windows 11 x64**，并已在系统设置中开启 HDR。
- 使用 **原生 MF 官方杜比引擎** 需系统已安装 Microsoft **HEVC 视频扩展** 与 **杜比视界扩展**，且显卡/显示器链路支持硬件解码。
- **SmartScreen 提示说明**：本项目为个人开源作品，未购买商业代码签名证书，Windows 首次运行可能提示“未知发布者”。您可以核对 Release 中的 `SHA256SUMS.txt` 或直接按下方步骤从源码自行编译。

---

## F6 / F7 同帧亮度对比简要步骤

1. 将窗口移到同一台 OLED / HDR 电视或显示器，保持系统 HDR 状态、电视图像模式与 SDR 白位不变。
2. 在设置中将「HDR 与杜比视界引擎」设为 **原生 MF 杜比 · 亮度分析**，播放支持杜比视界的片源并关闭字幕与侧边栏，全屏播放。
3. 在明暗层次丰富的画面按 **`F6`**，等待提示「MF 已采样」。
4. 保持在同一播放页，切回 **桌面杜比 · 满血 scRGB 16F**，画面稳定后按 **`F7`** 自动跳转并采样比对。
5. 按 **`I`** 查看摘要，或在「设置 → 打开亮度报告与日志」查看生成的 `HDR-*.html` 与 `.log` 报告。

> 详细测量原理、相关性阈值与注意事项请查阅项目内的说明文档。

---

## 从源码编译

需要 **.NET 9 SDK**、**MSVC x64** 和 **Windows 11 SDK**（推荐将仓库放在较短路径下）：

```powershell
# 1. 自动下载最新 libmpv-2.dll 到 third_party\libmpv\
pwsh -File .\scripts\fetch-libmpv.ps1

# 2. 编译原生 C++ 探针并自检
.\scripts\build-probe.ps1
.\native\MfSignalProbe.exe --self-test

# 3. 运行 32 项自动化测试
dotnet test tests/BiliVision.Core.Tests/BiliVision.Core.Tests.csproj -c Release

# 4. 发布独立可执行目录并运行离线 MF 自检
dotnet publish src/BiliVision/BiliVision.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -o dist/HDRAnalyzer
.\dist\HDRAnalyzer\BiliVision.HDRAnalyzer.exe --mf-selftest
```

---

## 欢迎共建与反馈

不同品牌电视（LG / Sony / Samsung / 国产 MiniLED）、不同显卡（NVIDIA / AMD / Intel）与 Windows 11 版本下的原生 MF 杜比视界行为差异极大。非常欢迎大家在 **[Issues](../../issues)** 中：
- 分享你的设备型号与 `F6/F7` 对比结论（可使用预设的 **HDR 实测报告模板**，分享前请勿上传 `Data/` 登录文件）；
- 报告卡顿、黑屏、驱动兼容性问题并附带日志；
- 提交 Pull Request 一起优化色调映射、UI 体验或剥离本地 `.mkv/.mp4` 杜比视界分析支持！

---

## 开源许可证与合规免责声明

- **许可证**：本项目源码采用 **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)** 开源协议，以完整兼容随附分发的 `libmpv`（GPLv2+）组件，并保留所有第三方依赖版权与许可声明（详见 `Packaging/Licenses/`）。
- **合规声明**：
  - 本项目为纯粹的免费开源技术研究与播放体验增强工具，与哔哩哔哩（Bilibili）及杜比实验室（Dolby Laboratories）无任何官方关联。
  - 所有内容播放均需用户使用自身账号扫码登录，严格遵循账号自身权限；**不提供、不支持任何绕过会员付费墙、解锁区域版权限制、去除水印或批量下载功能**。
  - 软件按“原样（AS-IS）”提供，不作任何明示或暗示的担保；若在测试过程中出现驱动重置或显示异常，请停止测试并保留日志反馈。
