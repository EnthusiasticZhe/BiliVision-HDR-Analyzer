# BiliVision — Windows 11 原生杜比视界 / HDR 哔哩哔哩桌面客户端

![BiliVision Banner](docs/banner.png)

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078D6)
![Runtime](https://img.shields.io/badge/.NET-9.0%20WinUI%203-512BD4)

**解决 Windows 电脑看 B 站无法原生点亮杜比视界（Dolby Vision）的核心痛点！**

在 Windows 端通过 Chrome / Edge 浏览器或官方 PC 客户端观看 B 站杜比视界（Profile 5 `dvh1` / `dvhe`）片源时，往往面临**根本点不亮杜比视界、缺少杜比画质入口、或普通播放器出现绿紫偏色 / 色彩发灰**的问题。

**BiliVision** 是一款专为 Windows 11 + HDR / OLED / MiniLED 电视与显示器打造的原生态 **WinUI 3 + .NET 9** 高性能客户端，内置 **Windows 原生 Media Foundation 官方杜比视界引擎** 与 **`libmpv`（`gpu-next` + `libplacebo` 满血 scRGB 16F）桌面杜比引擎**，让你在 PC 和客厅 HTPC 上真正享受到高规格杜比视界与 HDR 视听体验。

> *English summary*: A native Windows 11 WinUI 3 (.NET 9) Bilibili client built to solve the long-standing lack of proper **Dolby Vision (Profile 5/8) & HDR playback** in Windows browsers—featuring dual engines (**Windows Native Media Foundation Official DV** + **`libmpv` full scRGB 16F**), per-display HDR/4K scaling profiles, gamepad support, and an optional built-in `F6`/`F7` same-frame HDR debug analyzer.

---

## 核心优势

1. **双引擎彻底搞定 Windows 端 B 站杜比视界（告别绿紫偏色 & 灰蒙蒙）**
   - **原生 MF 官方杜比模式**：直接调用 Windows 11 Media Foundation 官方杜比视界硬解与呈现管线（需系统已装 HEVC 与杜比视界扩展及对应硬件），在支持的电视/显示器上真正走系统原生杜比通路。
   - **桌面杜比 · 满血 scRGB 16F（推荐，不掉 HDR10）**：基于 `libmpv (gpu-next)` + `libplacebo` + D3D11 零拷贝合成，实时解析 Profile 5 动态元数据并完成 IPTPQc2 色域重映射，任何开启 Windows HDR 的屏幕都能获得干净通透的高亮画面；另提供 **HDR10 PQ 直通**、**稳定兼容** 与 **强制 SDR 色调映射** 多种模式按需切换。
2. **多屏独立记忆 & 客厅 4K 大屏 / 手柄友好**
   - 自动通过 **DXGI Output6** 探测当前显示器的 HDR 状态、色深、峰值亮度（nits）与 SDR 白位。
   - **按显示器独立记忆配置**：桌面显示器与客厅 4K OLED 电视各存一套界面缩放、弹幕字号、字幕与 HDR 输出模式，拖窗或 `Win+P` 切屏自动无感切换。
   - 支持 **键鼠 + Xbox 手柄自动切换**，客厅躺沙发看 B 站丝滑顺手。
3. **原生 WinUI 3 高性能完整体验**
   - 非 Electron / WebView 浏览器套壳，Mica 云母材质，启动快、内存占用低。
   - 支持扫码登录、推荐 / 热门 / 分区 / 动态 / 直播 / 搜索（直搜 BV 号）/ 我的收藏追番、全规格 DASH 流协商（杜比视界 `qn=126` / HDR 真彩 `qn=125` / 8K / 4K / AV1 / 杜比全景声 / Hi-Res 无损）与高性能对象池原生弹幕。
   - 按 **`I` 键** 随时呼出 **视界实时画质诊断 HUD**，片源编码、硬解（`d3d11va`）、色彩空间、缓冲与丢帧一目了然。

---

## 重点功能界面实拍

### 1. 原生 WinUI 3 推荐首页（Mica 暗黑材质 + 键鼠/手柄提示）
![首页推荐界面](docs/screenshot-home.png)

### 2. 显示器 HDR 能力探测、多屏独立配置 & 多模式杜比视界引擎切换
![播放与显示设置](docs/screenshot-settings.png)

### 3. 播放页、原生弹幕 & `I` 键实时画质诊断 HUD
![播放页与实时画质诊断HUD](docs/screenshot-player.png)

---

## 下载与安装（v1.0.0 · Windows 11 x64）

请前往右侧 **[Releases](../../releases/latest)** 下载：

| 发行版本 | 体积 | 适用场景 |
|---|---:|---|
| `BiliVision-HDR-Analyzer-1.0.0-Setup-x64.msi` | ~129 MB | 标准当前用户安装版，带开始菜单快捷方式与干净卸载；数据位于 `%LOCALAPPDATA%\BiliVision.HDRAnalyzer` |
| `BiliVision-HDR-Analyzer-1.0.0-Portable-x64.zip` | ~134 MB | 绿色免安装版，解压到可写目录双击 `BiliVision.HDRAnalyzer.exe` 即用；数据独立保存在程序旁 `Data/` 目录（**分享时请勿包含 `Data/`**） |
| `BiliVision-HDR-Analyzer-1.0.0-Source.zip` | ~47 MB | 含随附 `libmpv-2.dll` 的完整离线源码归档 |

### 运行要求与提示
- 推荐 **Windows 11 x64**，并在系统设置中开启 Windows HDR。
- 使用 **原生 MF 官方杜比引擎** 需在微软商店安装 **HEVC 视频扩展** 与 **杜比视界扩展**，且显卡/电视链路支持。
- **SmartScreen 提示**：本项目为个人开源免费发布，未使用商业代码签名证书，首次运行可能提示“未知发布者”；可核对 Release 中的 `SHA256SUMS.txt` 或按下方命令从源码自行编译。

### 常用快捷键
- `Space` / 单击画面：播放 / 暂停 | `Left` / `Right`：快退 / 快进 | `Up` / `Down` / 滚轮：音量
- `F` / `F11` / 双击画面：全屏 | `Esc`：退出全屏或返回上一页
- `D`：开关弹幕 | `M`：静音 | `I`：开关 **实时画质诊断 HUD**

---

## 附带：进阶 Debug 与 HDR 同帧亮度分析工具

为方便开发者与发烧友排查不同显卡/电视在 **原生 MF 杜比** 与 **`libmpv` 满血 scRGB 16F** 之间的亮度、色调映射差异，当前版本随附了一套进阶同帧对比 Debug 工具（日常观影无需使用）：

<details>
<summary>点击展开 F6 / F7 同帧亮度对比 Debug 使用说明</summary>

1. 将窗口移到同一台电视/显示器并保持桌面 HDR、电视模式与 SDR 白位不变；将引擎切至 **原生 MF 杜比 · 亮度分析**，全屏播放杜比视界片源并关闭字幕与侧栏。
2. 在明暗层次丰富的场景按 **`F6`**，程序暂停并记录 MF 参考帧显示时间戳与 Windows Graphics Capture 采集的 FP16 线性 scRGB 亮度统计（换算为 nit）。
3. 保持在同一播放页，切至 **桌面杜比 · 满血 scRGB 16F**，画面稳定后按 **`F7`** 自动以 `absolute+exact` 定位到同一帧采样比对（校验时间偏差 `<= 0.45` 帧、`96 × 54` 对数亮度相关性 `>= 0.98` 及边缘相关性 `>= 0.94`）。
4. 在「设置 → 打开亮度报告与日志」查看生成的交互式 `HDR-*.html` 与 `.log` 诊断文件；按 **`F8`** 可随时手动打诊断标记。

</details>

---

## 从源码编译

需要 **.NET 9 SDK**、**MSVC x64** 和 **Windows 11 SDK**：

```powershell
# 1. 拉取最新 libmpv-2.dll 到 third_party\libmpv\
pwsh -File .\scripts\fetch-libmpv.ps1

# 2. 编译原生 C++ 探针并自检
.\scripts\build-probe.ps1
.\native\MfSignalProbe.exe --self-test

# 3. 运行 32 项自动化测试
dotnet test tests/BiliVision.Core.Tests/BiliVision.Core.Tests.csproj -c Release

# 4. 发布独立运行目录并执行离线 MF 自检
dotnet publish src/BiliVision/BiliVision.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -o dist/HDRAnalyzer
.\dist\HDRAnalyzer\BiliVision.HDRAnalyzer.exe --mf-selftest
```

---

## 欢迎交流与共建

由于 Windows 11 下不同品牌 OLED/MiniLED 电视（LG / Sony / Samsung / 国产电视）与 N/A/I 显卡驱动对原生杜比视界的兼容行为差异很大，非常欢迎在 **[Issues](../../issues)** 分享你的设备实测体验、反馈兼容性问题或提交 PR 一起把 Windows 端 B 站杜比体验打磨到极致！

---

## 开源协议与合规声明

- **许可证**：采用 **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)** 协议开源，完整兼容随附分发的 `libmpv`（GPLv2+）组件，并保留全部第三方依赖版权声明（详见 `Packaging/Licenses/`）。
- **合规免责声明**：
  - 本项目为纯粹的免费开源技术项目，与哔哩哔哩（Bilibili）及杜比实验室（Dolby Laboratories）无任何官方关联。
  - 播放高规格画质需用户使用自身 B 站账号扫码登录并严格遵循自身账号权限；**不支持任何绕过会员限制、解锁区域版权、去水印或批量视频下载功能**。
  - 软件按“原样（AS-IS）”提供，不作任何担保。
