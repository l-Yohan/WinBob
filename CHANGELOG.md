# 更新日志 (CHANGELOG)

所有版本均永久保存在 [GitHub Releases](https://github.com/l-Yohan/WinBob/releases) 及对应 Git Tag 中，可随时回溯或下载历史便携版。

## [v2.1.0] - 2026-12-24

- 新增极致轻量版（WinBob-v2.1.0-win-x64-lite.zip，仅 ~319 KB！）：采用原生 C# + 系统自带 Edge WebView2 单进程内核，内存直降至 ~60 MB，100% 保留液态玻璃 UI、5 套主题、译文排序、12 个内置引擎、Alt+1 划词与 14ms 原生离线截图 OCR。
- 同步提供精简独立全量版（WinBob-v2.1.0-win-x64-full.zip）：剔除 Electron 冗余文件进一步瘦身，完全不依赖 WebView2 且支持外部 JS 插件热加载。
- 同一 Release 下双包并存，按需自由选择下载，data/config.json 配置 100% 互通，且历史版本 v2.0.0 / v2.0.1 均完整保留。

## [v2.0.1] - 2026-12-24

- 软件内置版本号显示：设置中心标题栏、扩展/版本页及系统托盘菜单均实时展示当前版本号，支持一键直达 GitHub Releases 查看全部历史版本与下载更新。
- 新增版本迭代保留体系：新增 CHANGELOG.md 与一键发布脚本 scripts/release-version.ps1，每次迭代自动打独立 Git Tag、保留本地及 GitHub 全部历史版本便携包（绝不覆盖旧版）。

## [v2.0.0] - 2026-12-24

### 初始正式版发布
- **液态水滴玻璃 UI**：内置 5 套零卡顿视觉主题（液态极光 / 落日樱霞 / 翡翠冰川 / 暗夜黑曜 / 赛博霓虹）、自定义玻璃语言下拉框、紧凑高对比原文与加粗译文排版。
- **全局极速划词 (`Alt + 1`)**：0% CPU 常驻原生 C# 守护进程，自动抑制 Chrome / Edge 的 Alt 菜单栏焦点劫持，单帧无闪烁跟手弹出，失焦/点击外部自动隐藏。
- **毫秒级原生离线截图 OCR (`Alt + 2`)**：内置预热 `Windows.Media.Ocr.OcrEngine` + 内存直裁（~35ms 识别），松手弹窗即已完成填入并并行翻译；同时支持 AI 视觉大模型 OCR 与 `Ctrl + V` 粘贴图片。
- **12+ Bob 同款翻译插件 & 自由排序**：内置有道/牛津词典、微软 Bing、Google、小牛翻译、AI 大模型（DeepSeek / OpenAI / 通义 / 智谱 / Kimi / Ollama）、彩云、腾讯、火山、阿里云、DeepL、百度、有道智云，支持外部插件热加载；译文卡片支持直接拖拽 / `↑↓` 排序及「手动序 / 速度序」切换。
- **Windows 绿色便携版**：无需安装 Node.js，解压双击 `WinBob.exe` 即用，支持系统托盘右键一键开机自启。
