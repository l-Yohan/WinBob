$ErrorActionPreference = 'Stop'

$RootDir = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$OutExe = Join-Path $RootDir 'bin\WinBobHelper.exe'
$SrcCs = Join-Path $RootDir 'native\WinBobHelper.cs'

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wm = 'C:\Windows\System32\WinMetadata'

if (-not (Test-Path $csc)) {
  Write-Warning "csc.exe not found at $csc; skipping native helper build."
  exit 0
}

New-Item -ItemType Directory -Path (Split-Path $OutExe) -Force | Out-Null

& $csc /nologo /optimize+ /target:exe "/out:$OutExe" `
  /r:System.Drawing.dll /r:System.Windows.Forms.dll `
  "/r:$fw\System.Runtime.dll" `
  "/r:$wm\Windows.Foundation.winmd" `
  "/r:$wm\Windows.Graphics.winmd" `
  "/r:$wm\Windows.Media.winmd" `
  "/r:$wm\Windows.Globalization.winmd" `
  "/r:$wm\Windows.Storage.winmd" `
  $SrcCs

if ($LASTEXITCODE -ne 0) {
  throw "Failed to compile WinBobHelper.exe"
}
Write-Host "Built $OutExe"
