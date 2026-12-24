$ErrorActionPreference = 'Stop'

$RootDir = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Pkg = Get-Content (Join-Path $RootDir 'package.json') -Raw | ConvertFrom-Json
$Version = $Pkg.version
$DistDir = Join-Path $RootDir 'dist'
$StageName = "WinBob-v$Version-win-x64"
$StageDir = Join-Path $DistDir $StageName
$ZipPath = Join-Path $DistDir "$StageName.zip"
$ElectronDist = Join-Path $RootDir 'node_modules\electron\dist'

if (-not (Test-Path $ElectronDist)) {
  throw "Electron runtime not found at $ElectronDist. Run npm install first."
}

# Ensure WinBobHelper.exe exists
$HelperExe = Join-Path $RootDir 'bin\WinBobHelper.exe'
if (-not (Test-Path $HelperExe)) {
  $csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
  $fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
  $wm = 'C:\Windows\System32\WinMetadata'
  New-Item -ItemType Directory -Path (Split-Path $HelperExe) -Force | Out-Null
  & $csc /nologo /optimize+ /target:exe "/out:$HelperExe" `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    "/r:$fw\System.Runtime.dll" `
    "/r:$wm\Windows.Foundation.winmd" `
    "/r:$wm\Windows.Graphics.winmd" `
    "/r:$wm\Windows.Media.winmd" `
    "/r:$wm\Windows.Globalization.winmd" `
    "/r:$wm\Windows.Storage.winmd" `
    (Join-Path $RootDir 'native\WinBobHelper.cs')
  if ($LASTEXITCODE -ne 0) { throw 'Failed to compile WinBobHelper.exe' }
}

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
New-Item -ItemType Directory -Path $StageDir -Force | Out-Null

Write-Host "[1/4] Copying Electron runtime..."
Copy-Item -Path (Join-Path $ElectronDist '*') -Destination $StageDir -Recurse -Force

# Rename electron.exe -> WinBob.exe
Move-Item (Join-Path $StageDir 'electron.exe') (Join-Path $StageDir 'WinBob.exe') -Force

# Keep only zh-CN and en-US Chromium locales to shrink archive size
$LocalesDir = Join-Path $StageDir 'locales'
if (Test-Path $LocalesDir) {
  Get-ChildItem $LocalesDir -File | Where-Object { $_.Name -notin @('zh-CN.pak', 'en-US.pak') } | Remove-Item -Force
}

# Remove default_app.asar
$DefaultAsar = Join-Path $StageDir 'resources\default_app.asar'
if (Test-Path $DefaultAsar) { Remove-Item $DefaultAsar -Force }

Write-Host "[2/4] Packaging clean WinBob application files (no private keys/data)..."
$AppDir = Join-Path $StageDir 'resources\app'
New-Item -ItemType Directory -Path $AppDir -Force | Out-Null

Copy-Item (Join-Path $RootDir 'package.json') (Join-Path $AppDir 'package.json') -Force
foreach ($sub in @('electron', 'lib', 'public', 'assets')) {
  Copy-Item (Join-Path $RootDir $sub) (Join-Path $AppDir $sub) -Recurse -Force
}

# Copy plugins (built-in + example template only; exclude any local private custom plugins if any)
$PluginsDst = Join-Path $AppDir 'plugins'
New-Item -ItemType Directory -Path (Join-Path $PluginsDst 'custom') -Force | Out-Null
Get-ChildItem (Join-Path $RootDir 'plugins') -File | Copy-Item -Destination $PluginsDst -Force
$ExamplePlugin = Join-Path $RootDir 'plugins\custom\_example.plugin.js.txt'
if (Test-Path $ExamplePlugin) {
  Copy-Item $ExamplePlugin (Join-Path $PluginsDst 'custom\_example.plugin.js.txt') -Force
}

# Copy native helper and fallback OCR script
New-Item -ItemType Directory -Path (Join-Path $AppDir 'bin') -Force | Out-Null
Copy-Item $HelperExe (Join-Path $AppDir 'bin\WinBobHelper.exe') -Force
New-Item -ItemType Directory -Path (Join-Path $AppDir 'scripts') -Force | Out-Null
Copy-Item (Join-Path $RootDir 'scripts\win-ocr.ps1') (Join-Path $AppDir 'scripts\win-ocr.ps1') -Force

# Create portable user guide
$Guide = @"
WinBob v$Version — 极速液态玻璃翻译器 (Windows 绿色便携版)
========================================================

【使用方法】
1. 解压本压缩包到任意文件夹（建议放在 D 盘等非系统盘目录）。
2. 双击 WinBob.exe 即可直接运行，无需安装 Node.js 或其他依赖。
3. 所有配置、历史记录与缓存均保存在同目录的 data\ 文件夹内，绿色便携不污染系统。

【默认全局快捷键】（可在界面右上角「热键」自定义）
- Alt + 1 ：全局划词翻译（任意软件/浏览器选中文字后按下即译）
- Alt + 2 ：全局框选截图 OCR 翻译（Windows 原生离线识别，毫秒级秒填）
- Alt + A ：全局唤出 / 隐藏翻译浮窗
- Alt + C ：复制首条译文
- Esc     ：关闭浮窗（未固定时点击窗口外部也会自动关闭）

【插件与开机自启】
- 开箱即用：内置有道/牛津词典、微软 Bing、Google 翻译。
- 可填 AppKey 扩展：小牛翻译、DeepSeek / OpenAI / 通义 / 智谱 / Kimi / Ollama 等 AI 大模型、彩云小译、腾讯、火山、阿里云、DeepL、百度、有道智云。
- 右键点击桌面右下角任务栏托盘图标，可一键开启「开机自动启动」。
"@
[System.IO.File]::WriteAllText((Join-Path $StageDir '使用说明.txt'), $Guide, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "[3/4] Creating portable ZIP archive..."
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($StageDir, $ZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $true)

$SizeMB = [math]::Round((Get-Item $ZipPath).Length / 1MB, 2)
Write-Host "[4/4] Done! Built: $ZipPath ($SizeMB MB)"
