param(
  [Parameter(Mandatory = $true)]
  [string]$Version,
  [Parameter(Mandatory = $true)]
  [string]$Summary
)

$ErrorActionPreference = 'Stop'

if ($Version -notmatch '^\d+\.\d+\.\d+$') {
  throw "Invalid version format '$Version'. Use SemVer like 2.1.0."
}

$RootDir = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Tag = "v$Version"
$GhExe = 'F:\VSCode-Worktree-Merge\tools\gh_2.108.0\bin\gh.exe'
if (-not (Test-Path $GhExe)) {
  $cmd = Get-Command gh -ErrorAction SilentlyContinue
  if ($cmd) { $GhExe = $cmd.Source } else { throw "GitHub CLI (gh) not found." }
}

Set-Location $RootDir

$existingTag = git tag -l $Tag
if ($existingTag) {
  throw "Tag $Tag already exists! Every version is preserved — pick a newer version number."
}

Write-Host "[1/7] Updating package.json version -> $Version ..."
$PkgPath = Join-Path $RootDir 'package.json'
$PkgRaw = Get-Content $PkgPath -Raw -Encoding UTF8
$PkgUpdated = [regex]::Replace($PkgRaw, '("version"\s*:\s*)"[^"]+"', "`$1`"$Version`"", 1)
[System.IO.File]::WriteAllText($PkgPath, $PkgUpdated, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "[2/7] Prepending $Tag entry to CHANGELOG.md ..."
$ChangelogPath = Join-Path $RootDir 'CHANGELOG.md'
$Today = (Get-Date).ToString('yyyy-MM-dd')
$EntryLines = ($Summary -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ }) | ForEach-Object {
  if ($_ -match '^[-*]\s') { $_ } else { "- $_" }
}
$NewSection = "## [$Tag] - $Today`r`n`r`n" + ($EntryLines -join "`r`n") + "`r`n`r`n"

if (Test-Path $ChangelogPath) {
  $OldLog = Get-Content $ChangelogPath -Raw -Encoding UTF8
  $Idx = $OldLog.IndexOf("## [")
  if ($Idx -ge 0) {
    $UpdatedLog = $OldLog.Substring(0, $Idx) + $NewSection + $OldLog.Substring($Idx)
  } else {
    $UpdatedLog = $OldLog.TrimEnd() + "`r`n`r`n" + $NewSection
  }
} else {
  $UpdatedLog = "# 更新日志 (CHANGELOG)`r`n`r`n" + $NewSection
}
[System.IO.File]::WriteAllText($ChangelogPath, $UpdatedLog, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "[3/7] Building Lite package (Native WebView2, ~0.6 MB)..."
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $RootDir 'scripts\build-lite.ps1')
if ($LASTEXITCODE -ne 0) { throw "Lite build failed." }

Write-Host "[4/7] Building Full package (Slimmed Electron standalone)..."
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $RootDir 'scripts\build-portable.ps1')
if ($LASTEXITCODE -ne 0) { throw "Full build failed." }

$LiteStage = Join-Path $RootDir "dist\WinBob-$Tag-win-x64-lite"
$FullStage = Join-Path $RootDir "dist\WinBob-$Tag-win-x64-full"
if (Test-Path $LiteStage) { Remove-Item $LiteStage -Recurse -Force }
if (Test-Path $FullStage) { Remove-Item $FullStage -Recurse -Force }

$LiteZip = Join-Path $RootDir "dist\WinBob-$Tag-win-x64-lite.zip"
$FullZip = Join-Path $RootDir "dist\WinBob-$Tag-win-x64-full.zip"
if (-not (Test-Path $LiteZip) -or -not (Test-Path $FullZip)) { throw "Missing release zip artifact." }

$LiteSize = "$([math]::Round((Get-Item $LiteZip).Length / 1KB, 0)) KB"
$FullSize = "$([math]::Round((Get-Item $FullZip).Length / 1MB, 1)) MB"

Write-Host "[5/7] Security check (ensuring zero private data in git index)..."
git add -A
$DataTracked = git ls-files data/
if ($DataTracked) { throw "ABORT: data/ directory is tracked in git!" }

Write-Host "[6/7] Committing, tagging $Tag, and pushing to GitHub..."
git commit -m "release: $Tag"
if ($LASTEXITCODE -ne 0) { throw "git commit failed." }
git tag -a $Tag -m "WinBob $Tag"
git push origin main
if ($LASTEXITCODE -ne 0) { throw "git push main failed." }
git push origin $Tag
if ($LASTEXITCODE -ne 0) { throw "git push tag failed." }

Write-Host "[7/7] Publishing GitHub Release $Tag with BOTH Lite & Full packages..."
$ReleaseNotes = @"
## WinBob $Tag — 双版本绿色便携包（按需自选）

### 选择适合你的版本下载

| 版本 | 压缩包 | 体积 | 特点与适用场景 |
| --- | --- | --- | --- |
| **极致轻量版（推荐）** | ``WinBob-$Tag-win-x64-lite.zip`` | **~$LiteSize** | 原生 C# + 系统自带 WebView2，单进程、极低内存、秒下即用（Win11 / 常规 Win10 推荐） |
| **独立全量版** | ``WinBob-$Tag-win-x64-full.zip`` | **~$FullSize** | 精简 Electron 独立内核（不依赖 WebView2）+ 支持外部 JS 自定义插件热加载 |

> 两版界面（液态水滴玻璃 + 5 套主题）、默认热键（``Alt+1`` 划词 / ``Alt+2`` 35ms 离线截图 OCR / ``Alt+A`` 唤出）、12 个内置引擎及 ``data/config.json`` 配置 **100% 互通**。

### 本版更新内容
$($EntryLines -join "`n")
"@

& $GhExe release create $Tag $LiteZip $FullZip --title "WinBob $Tag — 双版本绿色便携版 (Lite / Full)" --notes $ReleaseNotes
if ($LASTEXITCODE -ne 0) { throw "gh release create failed." }

Write-Host ""
Write-Host "Release $Tag published with BOTH Lite ($LiteSize) & Full ($FullSize) packages!"
& $GhExe release list --limit 10
