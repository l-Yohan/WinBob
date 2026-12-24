param(
  [Parameter(Mandatory = $true)]
  [string]$Version,
  [Parameter(Mandatory = $true)]
  [string]$Summary
)

$ErrorActionPreference = 'Stop'

if ($Version -notmatch '^\d+\.\d+\.\d+$') {
  throw "Invalid version format '$Version'. Use SemVer like 2.0.1 or 2.1.0."
}

$RootDir = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Tag = "v$Version"
$GhExe = 'F:\VSCode-Worktree-Merge\tools\gh_2.108.0\bin\gh.exe'
if (-not (Test-Path $GhExe)) {
  $cmd = Get-Command gh -ErrorAction SilentlyContinue
  if ($cmd) { $GhExe = $cmd.Source } else { throw "GitHub CLI (gh) not found." }
}

Set-Location $RootDir

# Ensure tag does not already exist (never overwrite historical versions!)
$existingTag = git tag -l $Tag
if ($existingTag) {
  throw "Tag $Tag already exists! Every version is preserved — pick a newer version number."
}

Write-Host "[1/6] Updating package.json version -> $Version ..."
$PkgPath = Join-Path $RootDir 'package.json'
$PkgRaw = Get-Content $PkgPath -Raw -Encoding UTF8
$PkgUpdated = [regex]::Replace($PkgRaw, '("version"\s*:\s*)"[^"]+"', "`$1`"$Version`"", 1)
[System.IO.File]::WriteAllText($PkgPath, $PkgUpdated, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "[2/6] Prepending $Tag entry to CHANGELOG.md ..."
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

Write-Host "[3/6] Building versioned portable package WinBob-$Tag-win-x64.zip ..."
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $RootDir 'scripts\build-portable.ps1')
if ($LASTEXITCODE -ne 0) { throw "Portable build failed." }

# Remove unpacked staging folder to save space while preserving ALL historical .zip files in dist/
$StageDir = Join-Path $RootDir "dist\WinBob-$Tag-win-x64"
if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
$ZipPath = Join-Path $RootDir "dist\WinBob-$Tag-win-x64.zip"
if (-not (Test-Path $ZipPath)) { throw "Expected zip not found: $ZipPath" }

Write-Host "[4/6] Security check (ensuring zero private data in git index) ..."
git add -A
$DataTracked = git ls-files data/
if ($DataTracked) {
  throw "ABORT: data/ directory is tracked in git!"
}

Write-Host "[5/6] Committing, tagging $Tag, and pushing to GitHub ..."
git commit -m "release: $Tag"
if ($LASTEXITCODE -ne 0) { throw "git commit failed." }
git tag -a $Tag -m "WinBob $Tag"
git push origin main
if ($LASTEXITCODE -ne 0) { throw "git push main failed." }
git push origin $Tag
if ($LASTEXITCODE -ne 0) { throw "git push tag failed." }

Write-Host "[6/6] Publishing immutable GitHub Release $Tag ..."
$ReleaseNotes = @"
## WinBob $Tag（Windows 绿色便携版）

### 更新内容
$($EntryLines -join "`n")

---
下载下方 **``WinBob-$Tag-win-x64.zip``** 解压后双击 **``WinBob.exe``** 即可直接使用（免安装、保留历史版本可随时回退）。
"@

& $GhExe release create $Tag $ZipPath --title "WinBob $Tag — Windows 绿色便携版" --notes $ReleaseNotes
if ($LASTEXITCODE -ne 0) { throw "gh release create failed." }

Write-Host ""
Write-Host "Release $Tag published successfully!"
& $GhExe release list --limit 10
