const fs = require('fs');
const os = require('os');
const path = require('path');
const crypto = require('crypto');
const { execFile, spawn } = require('child_process');
const { rawRequest } = require('./httpClient');

const OCR_SCRIPT = path.join(__dirname, '..', 'scripts', 'win-ocr.ps1');
const LOCAL_TMP_DIR = process.env.WINBOB_DATA_DIR
  ? path.join(process.env.WINBOB_DATA_DIR, 'tmp')
  : path.join(__dirname, '..', 'data', 'tmp');

function parseDataUrl(dataUrl) {
  const m = String(dataUrl || '').match(/^data:(image\/[a-zA-Z0-9.+-]+);base64,(.+)$/);
  if (!m) {
    return { mime: 'image/png', buffer: Buffer.from(String(dataUrl || ''), 'base64'), base64: String(dataUrl || '') };
  }
  return {
    mime: m[1],
    buffer: Buffer.from(m[2], 'base64'),
    base64: m[2]
  };
}

function runWindowsLocalOcr({ imageBase64 = '', fromClipboard = false }) {
  return new Promise((resolve, reject) => {
    const t0 = Date.now();
    let tempFile = '';
    const args = ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', OCR_SCRIPT];

    if (fromClipboard) {
      args.push('-FromClipboard');
    } else {
      if (!imageBase64) {
        return reject(new Error('请提供截图图片或先截屏后再读取剪贴板'));
      }
      const { mime, buffer } = parseDataUrl(imageBase64);
      const ext = mime.includes('jpeg') || mime.includes('jpg') ? '.jpg' : '.png';
      if (!fs.existsSync(LOCAL_TMP_DIR)) fs.mkdirSync(LOCAL_TMP_DIR, { recursive: true });
      tempFile = path.join(LOCAL_TMP_DIR, `winbob_ocr_${crypto.randomBytes(6).toString('hex')}${ext}`);
      fs.writeFileSync(tempFile, buffer);
      args.push('-ImagePath', tempFile);
    }

    execFile('powershell.exe', args, { encoding: 'utf8', windowsHide: true, maxBuffer: 4 * 1024 * 1024, timeout: 25000 }, (err, stdout, stderr) => {
      if (tempFile && fs.existsSync(tempFile)) {
        try { fs.unlinkSync(tempFile); } catch {}
      }
      if (err && !stdout) {
        return reject(new Error(`本地 OCR 执行失败: ${stderr || err.message}`));
      }
      const out = (stdout || '').trim();
      const jsonLine = out.split(/\r?\n/).reverse().find((l) => l.trim().startsWith('{')) || out;
      try {
        const parsed = JSON.parse(jsonLine);
        if (!parsed.ok) {
          return reject(new Error(parsed.error || '本地 OCR 未识别出文字'));
        }
        resolve({
          mode: 'local',
          engine: `Windows 本地离线 OCR (${parsed.language || '系统默认'})`,
          text: parsed.text || '',
          latencyMs: Date.now() - t0
        });
      } catch {
        reject(new Error(`OCR 输出解析失败: ${out.slice(0, 160)}`));
      }
    });
  });
}

function getClipboardImageBase64() {
  return new Promise((resolve, reject) => {
    const psCmd = `
      [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
      Add-Type -AssemblyName System.Windows.Forms
      Add-Type -AssemblyName System.Drawing
      if (-not [System.Windows.Forms.Clipboard]::ContainsImage()) {
        Write-Output '{"ok":false,"error":"剪贴板里没有图片，请先截图（Win+Shift+S）"}'
        exit 0
      }
      $img = [System.Windows.Forms.Clipboard]::GetImage()
      $ms = New-Object System.IO.MemoryStream
      $img.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
      $b64 = [Convert]::ToBase64String($ms.ToArray())
      $img.Dispose(); $ms.Dispose()
      Write-Output ('{"ok":true,"dataUrl":"data:image/png;base64,' + $b64 + '"}')
    `;
    execFile('powershell.exe', ['-NoProfile', '-Command', psCmd], { encoding: 'utf8', windowsHide: true, maxBuffer: 25 * 1024 * 1024, timeout: 15000 }, (err, stdout) => {
      if (err && !stdout) return reject(new Error('读取剪贴板图片失败'));
      try {
        const parsed = JSON.parse((stdout || '').trim());
        if (!parsed.ok) return reject(new Error(parsed.error || '剪贴板里没有图片'));
        resolve(parsed.dataUrl);
      } catch {
        reject(new Error('读取剪贴板图片数据失败'));
      }
    });
  });
}

async function runAiVisionOcr({ imageBase64 = '', fromClipboard = false, aiConfig = {}, proxyUrl = '' }) {
  const t0 = Date.now();
  const baseUrl = (aiConfig.baseUrl || '').trim().replace(/\/+$/, '');
  const apiKey = (aiConfig.apiKey || '').trim();
  const visionModel = (aiConfig.visionModel || aiConfig.model || 'gpt-4o-mini').trim();
  const isLocal = /^https?:\/\/(127\.0\.0\.1|localhost)/i.test(baseUrl);

  if (!baseUrl || (!apiKey && !isLocal)) {
    throw new Error('使用 AI 视觉 OCR 需要先在「插件设置 → AI 语境翻译」中填写支持视觉的模型 API Key（如 GPT-4o / Gemini / 通义千问 VL / 智谱 GLM-4V）');
  }

  let dataUrl = imageBase64;
  if (fromClipboard && !dataUrl) {
    dataUrl = await getClipboardImageBase64();
  }
  if (!dataUrl) {
    throw new Error('请粘贴或上传一张图片');
  }
  if (!dataUrl.startsWith('data:')) {
    dataUrl = `data:image/png;base64,${dataUrl}`;
  }

  const endpoint = baseUrl.endsWith('/chat/completions') ? baseUrl : `${baseUrl}/chat/completions`;
  const headers = { 'Content-Type': 'application/json' };
  if (apiKey) headers.Authorization = `Bearer ${apiKey}`;

  const res = await rawRequest(endpoint, {
    method: 'POST',
    headers,
    body: {
      model: visionModel,
      temperature: 0.1,
      messages: [
        {
          role: 'user',
          content: [
            {
              type: 'text',
              text: '请精确识别并提取这张图片中的所有文字内容。保持原有段落和代码/公式结构，不要添加任何额外说明、前缀或翻译，只输出识别到的原文。'
            },
            {
              type: 'image_url',
              image_url: { url: dataUrl }
            }
          ]
        }
      ]
    },
    timeoutMs: 45000,
    proxyUrl
  });

  if (res.status !== 200) {
    let detail = '';
    try {
      const errJson = res.json();
      detail = errJson.error?.message || errJson.message || '';
    } catch {
      detail = res.text.slice(0, 140);
    }
    throw new Error(`AI 视觉 OCR 失败 (HTTP ${res.status})${detail ? `: ${detail}` : ''}`);
  }

  const data = res.json();
  const text = (data.choices?.[0]?.message?.content || '').trim();
  return {
    mode: 'ai',
    engine: `AI 视觉 OCR (${visionModel})`,
    text,
    latencyMs: Date.now() - t0
  };
}

function triggerWindowsSnip() {
  return new Promise((resolve) => {
    try {
      const child = spawn('explorer.exe', ['ms-screenclip:'], { detached: true, stdio: 'ignore' });
      child.unref();
      resolve({ ok: true });
    } catch (e) {
      resolve({ ok: false, error: e.message });
    }
  });
}

module.exports = {
  runWindowsLocalOcr,
  runAiVisionOcr,
  triggerWindowsSnip
};
