BiliVision HDR Analyzer 1.0.0   /   Windows x64   /   安装版

安装后从开始菜单打开 BiliVision HDR Analyzer。安装范围为当前 Windows 用户。
登录、设置和报告沿用 %LOCALAPPDATA%\BiliVision.HDRAnalyzer。请勿与原分析版同时运行。
可从 Windows 设置中的已安装应用卸载。卸载会保留个人数据。

基础播放

在 B 站登录后选择有播放权限的视频。保留桌面杜比 mpv 和原生 MF 杜比两种模式。
建议使用 Windows 11 x64。原生 MF 杜比仍需系统具备相应 HEVC 和杜比扩展、驱动及显示设备。

同帧分析（可选）

1. 把窗口移到同一台电视，保持桌面 HDR 状态、电视模式和 SDR 白位不变。在设置的“HDR 与杜比视界引擎”选择“原生 MF 杜比 · 亮度分析”，关闭“仅检查码流”。选在线杜比视界画质，关闭字幕和评论侧栏，全屏播放。
2. 在有细节且明暗分布丰富的场景按 F6，程序暂停并保存一个参考帧的统计。等到提示“MF 已采样”。控制条、快捷键提示、诊断面板和弹幕会暂时隐藏。
3. 保持在同一播放页，通过播放控制条的 HDR 菜单切换到“桌面杜比 · 满血 scRGB 16F”。等画面稳定后按 F7。程序会暂停并按参考时间精确跳转，再采样和比较。操作期间不要移动窗口、打开其他面板或切换画质。两次取样结束时均保持暂停，空格可继续播放。
4. 按 I 查看摘要。在“设置 → 打开亮度报告与日志”查看 HDR-*.html 和同名 .log。目录为 %LOCALAPPDATA%\BiliVision.HDRAnalyzer\MF。F8 仍可手动记录当前播放参数。每次 F6 建立新的参考，重复 F7 会在同一日志追加并更新 HTML。退出播放页后参考数据失效。

## 判断结果

- MF 参考时间来自输入视频样本的显示时间戳，与暂停时钟和 MediaEngine 呈现提交事件核对。mpv 只为 F7 使用 absolute+exact，平时拖动进度条的逻辑不变。超过 0.45 帧偏差时拒绝比较。若 mpv 晚约一帧，会尝试稍早定位一次。
- 报告使用 96 × 54 分区的对数亮度相关性和边缘相关性。需要 MF 提交时间吻合、画面相关性至少 0.98 且边缘相关性至少 0.94，才计算相对差。未满足时标记“同帧未确认”。这些是程序采用的经验阈值，时间与结构吻合不能证明解码帧逐像素相同。静止镜头、重复帧和相邻帧非常相似时仍有误差。
- 采用 [Windows Graphics Capture](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture) 采集分析版本身的全屏窗口。按 [Windows HDR 的 scRGB 标度](https://learn.microsoft.com/en-us/windows/win32/direct3darticles/high-dynamic-range) 将 FP16 线性 RGB 按 80 × (0.2126 R + 0.7152 G + 0.0722 B) 换算为亮度，负亮度按零计。平均和百分位包含片内黑边，另列 ≥ 0.1 nit 的非黑区域。P10、P50、P95、P99 分别反映画面暗部、中位和高亮像素的分布。
- 按 MF 亮度分组的表格每 4 × 4 像素取一个位置，对比 mpv 相同坐标。百分比为 (MF / mpv − 1) × 100%，负数表示 MF 较暗。比较不同场景可以帮助区分整体差异和局部色调映射差异。
- 结果反映采集时窗口信号，不能测量电视面板实际亮度、HDMI 模式或杜比插件内部曲线。采集可能影响合成方式，受保护表面、缺少视频层、画面过暗或透明时可能无法取样。若出现黑屏或驱动重置，请停止测试并保留日志。
- 只保存统计、时间和诊断数据，不保存截图。用于比较的稀疏亮度采样留在内存里。分享报告前请注意文件包含视频 CID、时间和设备信息，不要发送登录文件。


第三方组件说明见 Licenses。libmpv 来自 https://github.com/shinchiro/mpv-winbuild-cmake/releases ，构建标识见 Licenses\libmpv-version.txt 。
