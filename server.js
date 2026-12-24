const http = require('http');
const fs = require('fs');
const path = require('path');
const { loadConfig, saveConfig, loadHistory, addHistory, clearHistory, DEFAULT_SHORTCUTS } = require('./lib/configStore');
const { getAllPlugins, getPluginById, getPluginsMetadata, CUSTOM_DIR } = require('./plugins');
const { runWindowsLocalOcr, runAiVisionOcr, triggerWindowsSnip } = require('./lib/ocrService');

const PORT = Number(process.env.PORT) || 3890;
const HOST = '127.0.0.1';
const PUBLIC_DIR = path.join(__dirname, 'public');

const MIME_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.ico': 'image/x-icon'
};

function sendJson(res, status, data) {
  const payload = JSON.stringify(data);
  res.writeHead(status, {
    'Content-Type': 'application/json; charset=utf-8',
    'Cache-Control': 'no-store'
  });
  res.end(payload);
}

function readJsonBody(req, maxBytes = 20 * 1024 * 1024) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let size = 0;
    req.on('data', (chunk) => {
      size += chunk.length;
      if (size > maxBytes) {
        reject(new Error('请求体过大'));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on('end', () => {
      const raw = Buffer.concat(chunks).toString('utf8');
      if (!raw) return resolve({});
      try {
        resolve(JSON.parse(raw));
      } catch {
        reject(new Error('JSON 格式无效'));
      }
    });
    req.on('error', reject);
  });
}

function sendSse(res, eventName, data) {
  if (res.writableEnded) return;
  res.write(`event: ${eventName}\n`);
  res.write(`data: ${JSON.stringify(data)}\n\n`);
}

function serveStatic(req, res) {
  const reqPath = (req.url || '/').split('?')[0];
  let filePath = path.join(PUBLIC_DIR, reqPath === '/' ? 'index.html' : reqPath);
  filePath = path.normalize(filePath);
  if (!filePath.startsWith(PUBLIC_DIR)) {
    res.writeHead(403);
    res.end('Forbidden');
    return;
  }
  if (!fs.existsSync(filePath) || fs.statSync(filePath).isDirectory()) {
    res.writeHead(404);
    res.end('Not Found');
    return;
  }
  const ext = path.extname(filePath).toLowerCase();
  res.writeHead(200, { 'Content-Type': MIME_TYPES[ext] || 'application/octet-stream' });
  fs.createReadStream(filePath).pipe(res);
}

async function handleTranslateStream(req, res) {
  const body = await readJsonBody(req);
  const text = String(body.text || '').trim();
  const from = body.from || 'auto';
  const to = body.to || 'zh';
  const tone = body.tone || 'standard';

  res.writeHead(200, {
    'Content-Type': 'text/event-stream; charset=utf-8',
    'Cache-Control': 'no-cache, no-transform',
    Connection: 'keep-alive'
  });

  if (!text) {
    sendSse(res, 'done', { count: 0 });
    res.end();
    return;
  }

  const config = loadConfig();
  const proxyUrl = config.general?.proxyUrl || '';
  const allPlugins = getAllPlugins(config.general?.pluginOrder);

  const activePlugins = allPlugins.filter((plugin) => {
    const pCfg = config.plugins?.[plugin.id] || {};
    if (!pCfg.enabled) return false;
    if (typeof plugin.isApplicable === 'function' && !plugin.isApplicable(text)) return false;
    return true;
  });

  sendSse(res, 'start', {
    plugins: activePlugins.map((p) => ({
      id: p.id,
      name: p.name,
      badge: p.badge,
      iconText: p.iconText,
      iconClass: p.iconClass
    }))
  });

  if (activePlugins.length === 0) {
    sendSse(res, 'done', { count: 0 });
    res.end();
    return;
  }

  let firstGoodTranslation = '';

  await Promise.allSettled(
    activePlugins.map(async (plugin) => {
      const pCfg = config.plugins?.[plugin.id] || {};
      try {
        const result = await plugin.translate({
          text,
          from,
          to,
          tone,
          pluginConfig: pCfg,
          proxyUrl,
          onChunk: (delta, accumulated) => {
            sendSse(res, 'chunk', {
              pluginId: plugin.id,
              delta,
              accumulated
            });
          }
        });

        if (result && result.skipped) {
          sendSse(res, 'skip', { pluginId: plugin.id });
          return;
        }

        if (!firstGoodTranslation && result && result.text) {
          firstGoodTranslation = result.text;
        }

        sendSse(res, 'result', {
          pluginId: plugin.id,
          ...result
        });
      } catch (err) {
        sendSse(res, 'plugin_error', {
          pluginId: plugin.id,
          error: err.message || '翻译失败'
        });
      }
    })
  );

  let updatedHistory = null;
  if (firstGoodTranslation) {
    updatedHistory = addHistory({ src: text, dst: firstGoodTranslation, from, to });
  }

  sendSse(res, 'done', {
    count: activePlugins.length,
    history: updatedHistory
  });
  res.end();
}

const server = http.createServer(async (req, res) => {
  const urlPath = (req.url || '/').split('?')[0];

  try {
    if (req.method === 'GET' && urlPath === '/api/bootstrap') {
      const cfg = loadConfig();
      const pkg = require('./package.json');
      return sendJson(res, 200, {
        version: pkg.version || '2.0.0',
        releasesUrl: 'https://github.com/l-Yohan/WinBob/releases',
        plugins: getPluginsMetadata(cfg.general?.pluginOrder),
        config: cfg,
        history: loadHistory(),
        defaultShortcuts: DEFAULT_SHORTCUTS,
        customPluginDir: CUSTOM_DIR
      });
    }

    if (req.method === 'POST' && urlPath === '/api/config') {
      const patch = await readJsonBody(req);
      const saved = saveConfig(patch);
      return sendJson(res, 200, { ok: true, config: saved });
    }

    if (req.method === 'POST' && urlPath === '/api/translate/stream') {
      return await handleTranslateStream(req, res);
    }

    if (req.method === 'POST' && urlPath === '/api/plugin/test') {
      const body = await readJsonBody(req);
      const plugin = getPluginById(body.pluginId);
      if (!plugin) return sendJson(res, 404, { ok: false, error: '未找到该插件' });
      const config = loadConfig();
      const pluginConfig = body.pluginConfig || config.plugins?.[plugin.id] || {};
      const proxyUrl = body.proxyUrl !== undefined ? body.proxyUrl : (config.general?.proxyUrl || '');
      try {
        const sampleText = plugin.wordOnly ? 'serendipity' : 'Hello, world!';
        const result = await plugin.translate({
          text: sampleText,
          from: 'en',
          to: 'zh',
          tone: 'standard',
          pluginConfig,
          proxyUrl
        });
        return sendJson(res, 200, {
          ok: true,
          preview: result.text || '连接成功',
          latencyMs: result.latencyMs || 0
        });
      } catch (err) {
        return sendJson(res, 200, {
          ok: false,
          error: err.message || '测试失败'
        });
      }
    }

    if (req.method === 'POST' && urlPath === '/api/ocr') {
      const body = await readJsonBody(req);
      const config = loadConfig();
      const mode = body.mode || config.general?.ocrMode || 'local';
      const proxyUrl = config.general?.proxyUrl || '';
      try {
        const result =
          mode === 'ai'
            ? await runAiVisionOcr({
                imageBase64: body.imageBase64 || '',
                fromClipboard: Boolean(body.fromClipboard),
                aiConfig: config.plugins?.ai_llm || {},
                proxyUrl
              })
            : await runWindowsLocalOcr({
                imageBase64: body.imageBase64 || '',
                fromClipboard: Boolean(body.fromClipboard)
              });
        return sendJson(res, 200, { ok: true, ...result });
      } catch (err) {
        return sendJson(res, 200, { ok: false, error: err.message || 'OCR 识别失败' });
      }
    }

    if (req.method === 'POST' && urlPath === '/api/ocr/snip') {
      const result = await triggerWindowsSnip();
      return sendJson(res, 200, result);
    }

    if (req.method === 'DELETE' && urlPath === '/api/history') {
      const history = clearHistory();
      return sendJson(res, 200, { ok: true, history });
    }

    if (req.method === 'GET') {
      return serveStatic(req, res);
    }

    sendJson(res, 404, { error: 'Not Found' });
  } catch (err) {
    if (!res.headersSent) {
      sendJson(res, 500, { ok: false, error: err.message || '服务器内部错误' });
    } else if (!res.writableEnded) {
      res.end();
    }
  }
});

server.listen(PORT, HOST, () => {
  console.log(`\n  WinBob 本地翻译服务已启动: http://${HOST}:${PORT}\n`);
});
