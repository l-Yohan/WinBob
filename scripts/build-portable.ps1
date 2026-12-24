$ErrorActionPreference = 'Stop'

$RootDir = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Pkg = Get-Content (Join-Path $RootDir 'package.json') -Raw | ConvertFrom-Json
$Version = $Pkg.version
$DistDir = Join-Path $RootDir 'dist'
$StageName = "WinBob-v$Version-win-x64-full"
$StageDir = Join-Path $DistDir $StageName
$ZipPath = Join-Path $DistDir "$StageName.zip"
$ElectronDist = Join-Path $RootDir 'node_modules\electron\dist'

if (-not (Test-Path $ElectronDist)) {
  throw "Electron runtime not found at $ElectronDist. Run npm install first."
}

# Ensure WinBobHelper.exe exists
$HelperExe = Join-Path $RootDir 'bin\WinBobHelper.exe'
if (-not (Test-Path $HelperExe)) {
  & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $RootDir 'scripts\build-helper.ps1')
  if ($LASTEXITCODE -ne 0) { throw 'Failed to compile WinBobHelper.exe' }
}

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
New-Item -ItemType Directory -Path $StageDir -Force | Out-Null

Write-Host "[1/4] Copying & slimming Electron runtime (Full standalone edition)..."
Copy-Item -Path (Join-Path $ElectronDist '*') -Destination $StageDir -Recurse -Force

# Rename electron.exe -> WinBob.exe
Move-Item (Join-Path $StageDir 'electron.exe') (Join-Path $StageDir 'WinBob.exe') -Force

# Strip bloated non-essential Chromium runtime files (~16 MB saved without affecting functionality!)
$RemoveFiles = @(
  'LICENSES.chromium.html',
  'vk_swiftshader.dll',
  'vk_swiftshader_icd.json',
  'vulkan-1.dll',
  'chrome_200_percent.pak'
)
foreach ($rf in $RemoveFiles) {
  $fp = Join-Path $StageDir $rf
  if (Test-Path $fp) { Remove-Item $fp -Force }
}

# Keep only zh-CN and en-US Chromium locales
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

$PluginsDst = Join-Path $AppDir 'plugins'
New-Item -ItemType Directory -Path (Join-Path $PluginsDst 'custom') -Force | Out-Null
Get-ChildItem (Join-Path $RootDir 'plugins') -File | Copy-Item -Destination $PluginsDst -Force
$ExamplePlugin = Join-Path $RootDir 'plugins\custom\_example.plugin.js.txt'
if (Test-Path $ExamplePlugin) {
  Copy-Item $ExamplePlugin (Join-Path $PluginsDst 'custom\_example.plugin.js.txt') -Force
}

New-Item -ItemType Directory -Path (Join-Path $AppDir 'bin') -Force | Out-Null
Copy-Item $HelperExe (Join-Path $AppDir 'bin\WinBobHelper.exe') -Force
New-Item -ItemType Directory -Path (Join-Path $AppDir 'scripts') -Force | Out-Null
Copy-Item (Join-Path $RootDir 'scripts\win-ocr.ps1') (Join-Path $AppDir 'scripts\win-ocr.ps1') -Force

$Guide = @"
WinBob v$Version — 独立全量版 (Full · 精简 Electron 内核)
=========================================================

【特点】
- 完全独立自带渲染内核，不依赖系统 WebView2，适合老旧精简版 Win10 或纯离线环境。
- 支持 custom-plugins\ 外部 JS 插件热加载扩展。
- 绿色便携：配置、历史与缓存均保存在同目录 data\ 文件夹内，与 Lite 轻量版配置 100% 互通。

【默认全局快捷键】（可在界面右上角「热键」自定义）
- Alt + 1 ：全局划词翻译
- Alt + 2 ：全局框选截图 OCR 翻译
- Alt + A ：全局唤出 / 隐藏翻译浮窗
- Alt + C ：复制首条译文
- Esc     ：隐藏浮窗
"@
[System.IO.File]::WriteAllText((Join-Path $StageDir '使用说明.txt'), $Guide, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "[3/4] Creating slimmed Full ZIP archive..."
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($StageDir, $ZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $true)

$SizeMB = [math]::Round((Get-Item $ZipPath).Length / 1MB, 2)
Write-Host "[4/4] Done! Built Full package: $ZipPath ($SizeMB MB)"
