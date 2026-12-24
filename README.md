# WinBob — Windows 极速液态玻璃划词 & 截图 OCR 翻译器

灵感源自 macOS **Bob**，专为 Windows 打造的轻量、高性能、高颜值液态水滴玻璃（Liquid Droplet Glass）桌面翻译软件。

> **双版本免安装绿色便携包**：前往右侧 **[Releases](https://github.com/l-Yohan/WinBob/releases/latest)** 按需自选：
> - **极致轻量版（推荐，~0.6 MB）**：`WinBob-v2.1.0-win-x64-lite.zip` — 原生 C# + 系统自带 WebView2，单进程、极低内存、秒下即用（Win11 / 常规 Win10 推荐）；
> - **独立全量版（精简 Electron，~80 MB）**：`WinBob-v2.1.0-win-x64-full.zip` — 完全自带内核不依赖 WebView2 + 支持外部 JS 自定义插件热加载。
> 两版界面、快捷键、12 个内置翻译引擎、35ms 离线截图 OCR 及 `data/config.json` 配置 **100% 互通**。

---

## 核心特性

- **极速全局划词翻译（`Alt + 1`）**：常驻 0% CPU 原生 C# 守护进程，毫秒级抑制 Chrome/Edge 的 Alt 菜单焦点劫持，网页与任意桌面软件均可一键划词、跟手弹出、失焦/点外部自动关闭。
- **毫秒级原生离线截图 OCR（`Alt + 2`）**：内置预热 `Windows.Media.Ocr.OcrEngine`，全屏框选松手后在内存中直接裁剪识别（~30ms），弹窗出现即已完成填入并并行翻译；同时支持切换 **AI 视觉大模型 OCR** 与 `Ctrl + V` 粘贴图片识别。
- **Bob 同款 12+ 翻译引擎并行对照 & 自由排序**：
  - **免 Key 开箱即用**：有道/牛津词典（音标、例句、发音）、微软 Bing 翻译、Google 翻译
  - **填 AppKey 扩展**：小牛翻译（NiuTrans）、AI 语境大模型（DeepSeek / OpenAI / 通义千问 / 智谱 / Kimi / 硅基流动 / Gemini / 本地 Ollama，支持流式输出与标准/学术/口语风格）、彩云小译、腾讯翻译君、火山翻译、阿里云翻译、DeepL / DeepLX、百度翻译、有道智云
  - **译文结果自由排序**：支持在译文卡片直接拖拽标题栏或点 `↑ ↓` 排序，也支持一键切换 **「自定义顺序 / 速度优先」**，自动持久化记住。
  - **外部插件热加载**：支持向 `custom-plugins/` 放入自定义 JS 插件免重启扩展。
- **5 套液态水滴玻璃主题 & 零卡顿性能**：
  - 内置「液态极光 / 落日樱霞 / 翡翠冰川 / 暗夜黑曜 / 赛博霓虹」5 套静态高性能视觉主题
  - 输入防抖自动翻译 + 100 条 LRU 内存缓存 0ms 秒出 + 单实例锁 + 系统托盘开机自启

---

## 默认快捷键（支持界面内自定义录制）

| 快捷键 | 功能 | 范围 |
| --- | --- | --- |
| `Alt + 1` | 全局划词翻译 | 系统全局 |
| `Alt + 2` | 全局框选截图 OCR 翻译 | 系统全局 |
| `Alt + A` | 全局唤出 / 隐藏翻译浮窗 | 系统全局 |
| `Alt + C` | 复制首条译文 | 窗口内 |
| `Alt + X` | 互换源语言 / 目标语言 | 窗口内 |
| `Alt + M` | 智能合并换行（去除 PDF 断行） | 窗口内 |
| `Alt + P` | 开关插件设置中心 | 窗口内 |
| `Esc` | 隐藏浮窗到系统托盘 | 窗口内 |

---

## 其他电脑快速下载使用

1. 打开 **[Releases 页面](https://github.com/l-Yohan/WinBob/releases/latest)**，下载 `WinBob-v2.0.0-win-x64.zip`。
2. 解压到任意文件夹（例如 `D:\WinBob`）。
3. 双击 **`WinBob.exe`** 启动：
   - 所有配置、历史与缓存自动保存在同目录 `data/` 下，不污染系统盘；
   - 点击右上角「插件」可配置小牛翻译、DeepSeek 等 API Key；
   - 右键点击任务栏托盘图标可一键开启「开机自动启动」。

---

## 源码开发与自行打包

环境要求：Windows 10 / 11、Node.js 16+（`.NET Framework 4.x` 为 Windows 自带，用于编译 `WinBobHelper.exe`）。

```powershell
git clone https://github.com/l-Yohan/WinBob.git
cd WinBob
npm install
npm run build:helper
npm start
```

打包绿色便携版 ZIP：

```powershell
npm run build:portable
```

产物将输出至 `dist/WinBob-v<版本号>-win-x64.zip`。

---

## 版本管理与迭代发布（每版永久保留）

每次版本迭代都会自动：
1. 递增 `package.json` 版本号并写入 [CHANGELOG.md](./CHANGELOG.md)；
2. 打包全新的版本化便携包 `dist/WinBob-v<版本号>-win-x64.zip`（保留本地所有历史版本压缩包）；
3. 创建不可变的 Git Tag（如 `v2.0.0`、`v2.0.1`）并推送至 GitHub；
4. 发布独立的 GitHub Release，**不会覆盖旧版本**，历史版本均可随时在 [Releases](https://github.com/l-Yohan/WinBob/releases) 回溯下载。

一键发布新版本示例：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/release-version.ps1 -Version 2.0.2 -Summary "优化划词速度与新增翻译插件"
```

