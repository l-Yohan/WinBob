param(
  [string]$ImagePath = "",
  [switch]$FromClipboard
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$tempClipFile = ""

try {
  Add-Type -AssemblyName System.Runtime.WindowsRuntime | Out-Null

  if ($FromClipboard) {
    Add-Type -AssemblyName System.Windows.Forms | Out-Null
    Add-Type -AssemblyName System.Drawing | Out-Null
    if (-not [System.Windows.Forms.Clipboard]::ContainsImage()) {
      @{ ok = $false; error = "剪贴板里当前没有图片，请先截图（Win+Shift+S）或复制一张图片后再试。" } | ConvertTo-Json -Compress
      exit 0
    }
    $img = [System.Windows.Forms.Clipboard]::GetImage()
    $tempClipFile = Join-Path ([System.IO.Path]::GetTempPath()) ("winbob_clip_" + [Guid]::NewGuid().ToString("N") + ".png")
    $img.Save($tempClipFile, [System.Drawing.Imaging.ImageFormat]::Png)
    $img.Dispose()
    $ImagePath = $tempClipFile
  }

  if (-not $ImagePath -or -not (Test-Path -LiteralPath $ImagePath)) {
    @{ ok = $false; error = "未找到待识别的图片文件。" } | ConvertTo-Json -Compress
    exit 0
  }

  $resolvedPath = (Resolve-Path -LiteralPath $ImagePath).Path

  # Helper to await WinRT IAsyncOperation<T> in Windows PowerShell 5.1
  $asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and
    $_.GetParameters().Count -eq 1 -and
    $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
  })[0]

  function Await-WinRT($winRtTask, $resultType) {
    $netTask = $asTaskGeneric.MakeGenericMethod($resultType).Invoke($null, @($winRtTask))
    $netTask.Wait(-1) | Out-Null
    return $netTask.Result
  }

  [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime] | Out-Null
  [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType = WindowsRuntime] | Out-Null
  [Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics.Imaging, ContentType = WindowsRuntime] | Out-Null
  [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime] | Out-Null
  [Windows.Media.Ocr.OcrResult, Windows.Foundation, ContentType = WindowsRuntime] | Out-Null

  $storageFile = Await-WinRT ([Windows.Storage.StorageFile]::GetFileFromPathAsync($resolvedPath)) ([Windows.Storage.StorageFile])
  $stream = Await-WinRT ($storageFile.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
  $decoder = Await-WinRT ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
  $softwareBitmap = Await-WinRT ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])

  $ocrEngine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
  if ($null -eq $ocrEngine) {
    $langs = [Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages
    if ($langs.Count -gt 0) {
      $ocrEngine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($langs[0])
    }
  }

  if ($null -eq $ocrEngine) {
    @{ ok = $false; error = "当前 Windows 系统未安装可用的 OCR 语言包，请在系统设置中安装语言包或切换为 AI 视觉 OCR。" } | ConvertTo-Json -Compress
    exit 0
  }

  $ocrResult = Await-WinRT ($ocrEngine.RecognizeAsync($softwareBitmap)) ([Windows.Media.Ocr.OcrResult])

  $lines = @()
  foreach ($line in $ocrResult.Lines) {
    $lineText = ($line.Text -replace "\s+", " ").Trim()
    # Clean extra spaces between adjacent CJK characters introduced by Windows OCR
    $lineText = [regex]::Replace($lineText, "(?<=[\u4e00-\u9fa5])\s+(?=[\u4e00-\u9fa5])", "")
    if ($lineText) { $lines += $lineText }
  }

  $finalText = ($lines -join "`n").Trim()
  $langTag = $ocrEngine.RecognizerLanguage.LanguageTag

  $stream.Dispose()
  $softwareBitmap.Dispose()

  @{
    ok = $true
    text = $finalText
    language = $langTag
    lineCount = $lines.Count
  } | ConvertTo-Json -Compress
}
catch {
  @{
    ok = $false
    error = $_.Exception.Message
  } | ConvertTo-Json -Compress
}
finally {
  if ($tempClipFile -and (Test-Path -LiteralPath $tempClipFile)) {
    Remove-Item -LiteralPath $tempClipFile -Force -ErrorAction SilentlyContinue
  }
}
