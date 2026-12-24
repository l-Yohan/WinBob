const { app, BrowserWindow, globalShortcut, ipcMain, Tray, Menu, screen, nativeImage, shell } = require('electron');
const path = require('path');
const fs = require('fs');
const { execFile, spawn } = require('child_process');

const ROOT_DIR = path.join(__dirname, '..');
const APP_VERSION = (() => {
  try { return require(path.join(ROOT_DIR, 'package.json')).version || '2.0.0'; }
  catch { return '2.0.0'; }
})();
const RELEASES_URL = 'https://github.com/l-Yohan/WinBob/releases';

function resolveDataDir() {
  if (!app.isPackaged) return path.join(ROOT_DIR, 'data');
  const portableDir = path.join(path.dirname(process.execPath), 'data');
  try {
    fs.mkdirSync(portableDir, { recursive: true });
    const probe = path.join(portableDir, '.write_probe');
    fs.writeFileSync(probe, '1');
    fs.unlinkSync(probe);
    return portableDir;
  } catch {
    return path.join(app.getPath('appData'), 'WinBob', 'data');
  }
}

const DATA_DIR = resolveDataDir();
process.env.WINBOB_DATA_DIR = DATA_DIR;

if (app.isPackaged) {
  const portableCustomDir = path.join(path.dirname(DATA_DIR), 'custom-plugins');
  process.env.WINBOB_CUSTOM_PLUGINS_DIR = portableCustomDir;
  try {
    fs.mkdirSync(portableCustomDir, { recursive: true });
    const sampleSrc = path.join(ROOT_DIR, 'plugins', 'custom', '_example.plugin.js.txt');
    const sampleDst = path.join(portableCustomDir, '_example.plugin.js.txt');
    if (fs.existsSync(sampleSrc) && !fs.existsSync(sampleDst)) {
      fs.copyFileSync(sampleSrc, sampleDst);
    }
  } catch {}
}

const { loadConfig, saveConfig, loadHistory, addHistory, clearHistory, DEFAULT_SHORTCUTS } = require('../lib/configStore');
const { getAllPlugins, getPluginById, getPluginsMetadata, CUSTOM_DIR } = require('../plugins');
const { runWindowsLocalOcr, runAiVisionOcr } = require('../lib/ocrService');

const HELPER_EXE = path.join(ROOT_DIR, 'bin', 'WinBobHelper.exe');
const TEMP_DIR = path.join(DATA_DIR, 'tmp');
const ICON_PATH = path.join(ROOT_DIR, 'assets', 'icon.png');
const TRAY_ICON_PATH = path.join(ROOT_DIR, 'assets', 'tray.png');

// Keep 100% of Chromium userData & cache strictly inside WinBob's portable data directory
app.setPath('userData', path.join(DATA_DIR, 'userdata'));

// Enforce single instance (NEVER duplicate processes!)
const gotLock = app.requestSingleInstanceLock();
if (!gotLock) {
  app.quit();
  process.exit(0);
}

let mainWindow = null;
let snipWindow = null;
let tray = null;
let rebuildTrayMenu = null;
let isPinned = false;
let isQuitting = false;
let activeTranslateReqId = 0;
let lastShownAt = 0;
let isHotkeyBusy = false;
let lastHotkeyAt = 0;
let lastRegisteredStatus = {};
let outsidePoller = null;
let helperDaemon = null;
let helperDaemonReady = false;
let helperPending = null;
let helperBuf = '';
const GRAB_LOG_PATH = path.join(DATA_DIR, 'grab.log');

function appendGrabLog(info) {
  try {
    ensureDir(path.dirname(GRAB_LOG_PATH));
    const line = `[${new Date().toLocaleTimeString()}] ${JSON.stringify(info)}\n`;
    let lines = [];
    if (fs.existsSync(GRAB_LOG_PATH)) {
      lines = fs.readFileSync(GRAB_LOG_PATH, 'utf8').split('\n').filter(Boolean).slice(-29);
    }
    lines.push(line.trim());
    fs.writeFileSync(GRAB_LOG_PATH, lines.join('\n') + '\n', 'utf8');
  } catch {}
}

function stopHelperDaemon() {
  if (helperDaemon) {
    try { helperDaemon.kill(); } catch {}
    helperDaemon = null;
    helperDaemonReady = false;
  }
  if (helperPending) {
    clearTimeout(helperPending.timer);
    helperPending.reject(new Error('helper stopped'));
    helperPending = null;
  }
}

function startHelperDaemon() {
  if (helperDaemon || !fs.existsSync(HELPER_EXE)) return;
  const child = spawn(HELPER_EXE, ['daemon'], { windowsHide: true, stdio: ['pipe', 'pipe', 'ignore'] });
  helperDaemon = child;
  helperDaemonReady = false;
  helperBuf = '';

  child.stdout.on('data', (chunk) => {
    helperBuf += chunk.toString('utf8');
    let nl;
    while ((nl = helperBuf.indexOf('\n')) !== -1) {
      const line = helperBuf.slice(0, nl).trim();
      helperBuf = helperBuf.slice(nl + 1);
      if (!line) continue;
      try {
        const msg = JSON.parse(line);
        if (msg.ready) {
          helperDaemonReady = true;
          continue;
        }
        if (helperPending) {
          const p = helperPending;
          helperPending = null;
          clearTimeout(p.timer);
          p.resolve(msg);
        }
      } catch {}
    }
  });

  child.on('exit', () => {
    if (helperDaemon === child) {
      helperDaemon = null;
      helperDaemonReady = false;
    }
    if (helperPending) {
      const p = helperPending;
      helperPending = null;
      clearTimeout(p.timer);
      p.reject(new Error('helper exited'));
    }
  });
}

function callHelperDaemon(cmdLine, timeoutMs = 2500) {
  return new Promise((resolve, reject) => {
    if (!helperDaemon || !helperDaemonReady) {
      // Fallback to one-shot execFile if daemon not ready yet
      const parts = cmdLine.split(' ');
      return runHelper([parts[0], ...(parts.length > 1 ? [cmdLine.slice(parts[0].length + 1)] : [])], timeoutMs).then(resolve, reject);
    }
    if (helperPending) {
      return reject(new Error('busy'));
    }
    const timer = setTimeout(() => {
      if (helperPending && helperPending.timer === timer) {
        helperPending = null;
        stopHelperDaemon();
        startHelperDaemon();
        reject(new Error('helper timeout'));
      }
    }, timeoutMs);
    helperPending = { resolve, reject, timer };
    helperDaemon.stdin.write(cmdLine + '\n');
  });
}

function getMainHwndInt() {
  if (!mainWindow || mainWindow.isDestroyed()) return null;
  const buf = mainWindow.getNativeWindowHandle();
  if (!buf) return null;
  if (buf.length >= 8 && typeof buf.readBigUInt64LE === 'function') {
    return buf.readBigUInt64LE(0).toString();
  }
  return String(buf.readUInt32LE(0));
}

function stopOutsidePoller() {
  if (outsidePoller) {
    try { outsidePoller.kill(); } catch {}
    outsidePoller = null;
  }
}

function startOutsidePoller() {
  stopOutsidePoller();
  if (isPinned || isQuitting || !mainWindow || mainWindow.isDestroyed()) return;
  const hwnd = getMainHwndInt();
  if (!hwnd || !fs.existsSync(HELPER_EXE)) return;

  const child = spawn(HELPER_EXE, ['poll-outside', hwnd], { windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'] });
  outsidePoller = child;
  child.stdout.on('data', (chunk) => {
    if (outsidePoller !== child) return;
    if (String(chunk).includes('outside-click')) {
      stopOutsidePoller();
      if (!isPinned && !isQuitting && (!snipWindow || !snipWindow.isVisible())) {
        hideMainWindow();
      }
    }
  });
  child.on('exit', () => {
    if (outsidePoller === child) outsidePoller = null;
  });
}

const SIZE_MAP = {
  compact: { width: 416, height: 572 },
  standard: { width: 468, height: 632 },
  wide: { width: 640, height: 660 }
};

function ensureDir(dir) {
  if (!fs.existsSync(dir)) fs.mkdirSync(dir, { recursive: true });
}

function runHelper(args, timeoutMs = 2000) {
  return new Promise((resolve, reject) => {
    if (!fs.existsSync(HELPER_EXE)) return reject(new Error('WinBobHelper.exe 缺失'));
    execFile(HELPER_EXE, args, { encoding: 'utf8', windowsHide: true, timeout: timeoutMs }, (err, stdout) => {
      if (err && !stdout) return reject(err);
      try { resolve(JSON.parse((stdout || '').trim())); }
      catch { reject(new Error('Helper 输出解析失败')); }
    });
  });
}

function getWindowDimensions() {
  const cfg = loadConfig();
  return SIZE_MAP[cfg.general?.windowSize] || SIZE_MAP.compact;
}

let revealTimer = null;

// Zero-flash single-frame reveal: renders fresh DOM at opacity 0 first, then reveals ONCE cleanly!
function showMainWindow({ nearCursor = true, focusInput = false, clearFirst = false, translateText = null } = {}) {
  if (!mainWindow || mainWindow.isDestroyed()) return;

  clearTimeout(revealTimer);
  lastShownAt = Date.now();
  const alreadyVisible = mainWindow.isVisible();

  if (nearCursor) {
    const cursor = screen.getCursorScreenPoint();
    const display = screen.getDisplayNearestPoint(cursor);
    const wa = display.workArea;
    const [w, h] = mainWindow.getSize();
    let x = cursor.x + 14;
    let y = cursor.y + 18;
    if (x + w > wa.x + wa.width) x = Math.max(wa.x + 8, cursor.x - w - 14);
    if (y + h > wa.y + wa.height) y = Math.max(wa.y + 8, wa.y + wa.height - h - 10);
    mainWindow.setPosition(Math.round(x), Math.round(y), false);
  }

  if (!alreadyVisible) {
    mainWindow.setOpacity(0);
    if (mainWindow.isMinimized()) mainWindow.restore();
    mainWindow.show();
  }

  if (translateText !== null) {
    mainWindow.webContents.send('app:quick-action', { type: 'translate-text', text: translateText });
  } else if (clearFirst) {
    mainWindow.webContents.send('app:quick-action', { type: 'clear-reset' });
  }

  if (focusInput) {
    mainWindow.webContents.send('app:quick-action', { type: 'focus-input' });
  }

  mainWindow.focus();

  if (!alreadyVisible) {
    // Wait 1 paint frame (~24ms) so Chromium swaps the fresh DOM frame before revealing once!
    revealTimer = setTimeout(() => {
      if (mainWindow && !mainWindow.isDestroyed() && mainWindow.isVisible()) {
        mainWindow.setOpacity(1);
      }
    }, 24);
  } else {
    mainWindow.setOpacity(1);
  }

  if (!isPinned) {
    setTimeout(() => {
      if (mainWindow && !mainWindow.isDestroyed() && mainWindow.isVisible() && !isPinned) {
        startOutsidePoller();
      }
    }, 100);
  }
}

function hideMainWindow() {
  clearTimeout(revealTimer);
  stopOutsidePoller();
  if (mainWindow && !mainWindow.isDestroyed() && mainWindow.isVisible()) {
    mainWindow.setOpacity(0);
    mainWindow.hide();
    // Clear stale DOM while hidden so old content can NEVER flash on next open
    mainWindow.webContents.send('app:quick-action', { type: 'clear-reset' });
  }
}

function createMainWindow() {
  const dims = getWindowDimensions();
  const cfg = loadConfig();
  isPinned = Boolean(cfg.general?.alwaysOnTop);

  mainWindow = new BrowserWindow({
    width: dims.width,
    height: dims.height,
    minWidth: 376,
    minHeight: 420,
    frame: false,
    transparent: true,
    hasShadow: false,
    resizable: true,
    alwaysOnTop: true,
    skipTaskbar: true,
    show: false,
    backgroundColor: '#00000000',
    icon: fs.existsSync(ICON_PATH) ? ICON_PATH : undefined,
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      spellcheck: false
    }
  });
  mainWindow.setAlwaysOnTop(true, 'pop-up-menu');

  mainWindow.loadFile(path.join(ROOT_DIR, 'public', 'index.html'));

  mainWindow.once('ready-to-show', () => {
    mainWindow.center();
    showMainWindow({ nearCursor: false, focusInput: true, clearFirst: true });
  });

  mainWindow.on('blur', () => {
    if (Date.now() - lastShownAt < 160) return;
    if (!isPinned && !isQuitting && (!snipWindow || !snipWindow.isVisible())) {
      hideMainWindow();
    }
  });

  mainWindow.on('close', (e) => {
    if (!isQuitting) {
      e.preventDefault();
      hideMainWindow();
    }
  });
}

function destroySnipWindow() {
  if (snipWindow && !snipWindow.isDestroyed()) {
    snipWindow.destroy();
  }
  snipWindow = null;
}

function createSnipWindow() {
  destroySnipWindow();
  snipWindow = new BrowserWindow({
    frame: false,
    transparent: false,
    fullscreen: false,
    alwaysOnTop: true,
    skipTaskbar: true,
    resizable: false,
    movable: false,
    show: false,
    enableLargerThanScreen: true,
    webPreferences: {
      nodeIntegration: true,
      contextIsolation: false
    }
  });
  snipWindow.setAlwaysOnTop(true, 'screen-saver');
  snipWindow.loadFile(path.join(__dirname, 'snip.html'));
  snipWindow.on('closed', () => { snipWindow = null; });
}

async function triggerSelectionTranslate() {
  const now = Date.now();
  // Strict re-entrancy lock + 450ms cooldown prevents key auto-repeat flood!
  if (isHotkeyBusy || now - lastHotkeyAt < 450) return;
  isHotkeyBusy = true;
  lastHotkeyAt = now;

  try {
    const res = await callHelperDaemon('grab-selection', 2400);
    appendGrabLog({
      changed: res?.changed,
      altDown: res?.altDown,
      retriedEsc: res?.retriedEsc,
      sent: res?.sent,
      fgClass: res?.fgClass,
      fgTitle: (res?.fgTitle || '').slice(0, 40),
      len: (res?.text || '').length
    });
    let text = (res && res.text ? res.text : '').trim();
    if (text.length > 5000) {
      text = text.slice(0, 5000);
      mainWindow.webContents.send('app:quick-action', { type: 'toast', message: '文本过长，已自动截取前 5000 字符防止卡顿' });
    }
    if (text) {
      showMainWindow({ nearCursor: true, focusInput: false, clearFirst: false, translateText: text });
    } else {
      showMainWindow({ nearCursor: true, focusInput: true, clearFirst: true });
    }
  } catch (err) {
    showMainWindow({ nearCursor: true, focusInput: true, clearFirst: true });
    mainWindow.webContents.send('app:quick-action', { type: 'toast', message: `划词未获取到文本，可直接粘贴翻译` });
  } finally {
    lastHotkeyAt = Date.now();
    isHotkeyBusy = false;
  }
}

async function triggerSnipOcr() {
  if (isHotkeyBusy) return;
  isHotkeyBusy = true;
  try {
    ensureDir(TEMP_DIR);
    const wasVisible = mainWindow && mainWindow.isVisible();
    if (wasVisible) {
      stopOutsidePoller();
      mainWindow.setOpacity(0);
      mainWindow.hide();
      await new Promise((r) => setTimeout(r, 25));
    }

    const displays = screen.getAllDisplays();
    let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    for (const d of displays) {
      minX = Math.min(minX, d.bounds.x);
      minY = Math.min(minY, d.bounds.y);
      maxX = Math.max(maxX, d.bounds.x + d.bounds.width);
      maxY = Math.max(maxY, d.bounds.y + d.bounds.height);
    }

    // Use lossless .bmp (~12ms vs ~250ms PNG!) and initialize snipWindow in parallel!
    const snapFile = path.join(TEMP_DIR, `snap_${Date.now()}.bmp`);
    const ensureSnipWin = async () => {
      if (!snipWindow || snipWindow.isDestroyed()) {
        createSnipWindow();
        await new Promise((resolve) => snipWindow.webContents.once('did-finish-load', resolve));
      }
    };

    const [info] = await Promise.all([
      callHelperDaemon(`capture-screen ${snapFile}`, 4000),
      ensureSnipWin()
    ]);

    if (!info || !info.ok || !fs.existsSync(snapFile)) {
      destroySnipWindow();
      if (wasVisible) showMainWindow({ nearCursor: false });
      return;
    }

    const imgUrl = `file:///${snapFile.replace(/\\/g, '/')}?t=${Date.now()}`;
    snipWindow.setBounds({ x: minX, y: minY, width: maxX - minX, height: maxY - minY });
    await new Promise((resolve) => {
      const t = setTimeout(resolve, 120);
      ipcMain.once('snip:ready', () => { clearTimeout(t); resolve(); });
      snipWindow.webContents.send('snip:init', { imageUrl: imgUrl });
    });
    if (snipWindow && !snipWindow.isDestroyed()) {
      snipWindow.show();
      snipWindow.focus();
    }
  } catch (err) {
    destroySnipWindow();
    showMainWindow({ nearCursor: false });
    mainWindow.webContents.send('app:quick-action', { type: 'toast', message: `截图启动失败: ${err.message}` });
  } finally {
    isHotkeyBusy = false;
  }
}

function toElectronAccelerator(combo) {
  if (!combo) return '';
  return String(combo)
    .replace(/\bCtrl\b/gi, 'CommandOrControl')
    .replace(/\bMeta\b/gi, 'Super')
    .replace(/~/g, '`')
    .trim();
}

function registerGlobalShortcuts() {
  globalShortcut.unregisterAll();
  const cfg = loadConfig();
  const sc = { ...DEFAULT_SHORTCUTS, ...(cfg.shortcuts || {}) };

  const bindings = [
    { key: 'selectionTranslate', combo: sc.selectionTranslate || 'Alt+1', fn: () => triggerSelectionTranslate() },
    { key: 'ocrModal', combo: sc.ocrModal || 'Alt+2', fn: () => triggerSnipOcr() },
    {
      key: 'focusInput',
      combo: sc.focusInput || 'Alt+A',
      fn: () => {
        if (mainWindow && mainWindow.isVisible() && mainWindow.isFocused()) {
          hideMainWindow();
        } else {
          showMainWindow({ nearCursor: true, focusInput: true, clearFirst: true });
        }
      }
    }
  ];

  const status = {};
  for (const b of bindings) {
    const acc = toElectronAccelerator(b.combo);
    if (!acc || acc === 'Enter') { status[b.key] = false; continue; }
    try {
      status[b.key] = globalShortcut.register(acc, b.fn);
    } catch {
      status[b.key] = false;
    }
  }
  lastRegisteredStatus = status;
  return status;
}

function createTray() {
  const iconImg = fs.existsSync(TRAY_ICON_PATH)
    ? nativeImage.createFromPath(TRAY_ICON_PATH)
    : nativeImage.createFromPath(ICON_PATH);

  tray = new Tray(iconImg);
  tray.setToolTip(`WinBob v${APP_VERSION} — 极速液态玻璃翻译器`);

  const buildMenu = () => {
    const login = app.getLoginItemSettings();
    const cfg = loadConfig();
    const sc = { ...DEFAULT_SHORTCUTS, ...(cfg.shortcuts || {}) };
    return Menu.buildFromTemplate([
      { label: `唤出 / 隐藏 WinBob (${sc.focusInput || 'Alt+A'})`, click: () => (mainWindow.isVisible() ? hideMainWindow() : showMainWindow({ nearCursor: false, focusInput: true, clearFirst: true })) },
      { label: `全局划词翻译 (${sc.selectionTranslate || 'Alt+1'})`, click: () => triggerSelectionTranslate() },
      { label: `全局截图 OCR (${sc.ocrModal || 'Alt+2'})`, click: () => triggerSnipOcr() },
      { type: 'separator' },
      {
        label: '固定窗口（失焦不自动关闭）',
        type: 'checkbox',
        checked: isPinned,
        click: (item) => {
          isPinned = item.checked;
          saveConfig({ general: { alwaysOnTop: isPinned } });
          mainWindow.webContents.send('app:quick-action', { type: 'pin-sync', pinned: isPinned });
        }
      },
      {
        label: '开机自动启动',
        type: 'checkbox',
        checked: Boolean(login.openAtLogin),
        click: (item) => {
          app.setLoginItemSettings({ openAtLogin: item.checked });
          rebuildTrayMenu();
        }
      },
      { type: 'separator' },
      { label: `版本 v${APP_VERSION} · 检查更新 / 历史版本`, click: () => shell.openExternal(RELEASES_URL) },
      { label: '退出 WinBob', click: () => { isQuitting = true; app.quit(); } }
    ]);
  };

  rebuildTrayMenu = () => tray && tray.setContextMenu(buildMenu());
  rebuildTrayMenu();
  tray.on('click', () => {
    if (mainWindow.isVisible()) hideMainWindow();
    else showMainWindow({ nearCursor: false, focusInput: true, clearFirst: true });
  });
}

// =========================================================
// IPC Handlers
// =========================================================
ipcMain.handle('app:bootstrap', () => {
  const cfg = loadConfig();
  return {
    isDesktop: true,
    version: APP_VERSION,
    releasesUrl: RELEASES_URL,
    dataDir: DATA_DIR,
    plugins: getPluginsMetadata(cfg.general?.pluginOrder),
    config: cfg,
    history: loadHistory(),
    defaultShortcuts: { ...DEFAULT_SHORTCUTS },
    customPluginDir: CUSTOM_DIR,
    pinned: isPinned,
    hotkeyStatus: lastRegisteredStatus
  };
});

ipcMain.handle('app:open-external', (_, url) => {
  if (/^https?:\/\//i.test(String(url || ''))) {
    shell.openExternal(String(url));
    return { ok: true };
  }
  return { ok: false };
});

ipcMain.handle('config:save', (_, patch) => {
  const saved = saveConfig(patch);
  if (patch && patch.shortcuts) {
    registerGlobalShortcuts();
    if (rebuildTrayMenu) rebuildTrayMenu();
  }
  if (patch && patch.general && patch.general.windowSize && mainWindow && !mainWindow.isDestroyed()) {
    const dims = SIZE_MAP[patch.general.windowSize] || SIZE_MAP.compact;
    mainWindow.setSize(dims.width, dims.height, false);
  }
  if (patch && patch.general && typeof patch.general.alwaysOnTop === 'boolean') {
    isPinned = patch.general.alwaysOnTop;
  }
  return { ok: true, config: saved, hotkeyStatus: lastRegisteredStatus };
});

ipcMain.handle('plugin:test', async (_, body) => {
  const plugin = getPluginById(body.pluginId);
  if (!plugin) return { ok: false, error: '未找到该插件' };
  const config = loadConfig();
  const pluginConfig = body.pluginConfig || config.plugins?.[plugin.id] || {};
  const proxyUrl = body.proxyUrl !== undefined ? body.proxyUrl : (config.general?.proxyUrl || '');
  try {
    const sampleText = plugin.wordOnly ? 'serendipity' : 'Hello, world!';
    const result = await plugin.translate({
      text: sampleText, from: 'en', to: 'zh', tone: 'standard', pluginConfig, proxyUrl
    });
    return { ok: true, preview: result.text || '连接成功', latencyMs: result.latencyMs || 0 };
  } catch (err) {
    return { ok: false, error: err.message || '测试失败' };
  }
});

ipcMain.handle('history:clear', () => ({ ok: true, history: clearHistory() }));
ipcMain.handle('ocr:snip-start', () => { triggerSnipOcr(); return { ok: true }; });

async function runFastLocalOcrViaDaemon({ imageBase64 = '', fromClipboard = false }) {
  const t0 = Date.now();
  if (!helperDaemon || !helperDaemonReady) {
    return runWindowsLocalOcr({ imageBase64, fromClipboard });
  }
  if (fromClipboard) {
    const res = await callHelperDaemon('ocr-clipboard', 10000);
    if (!res.ok) throw new Error(res.error || '本地 OCR 未识别出文字');
    return {
      mode: 'local',
      engine: `Windows 本地离线 OCR (${res.language || '系统默认'})`,
      text: res.text || '',
      latencyMs: typeof res.ocrMs === 'number' ? res.ocrMs : (Date.now() - t0)
    };
  }
  if (!imageBase64) throw new Error('请提供截图图片或先截屏后再读取剪贴板');
  const m = String(imageBase64).match(/^data:(image\/[a-zA-Z0-9.+-]+);base64,(.+)$/);
  const mime = m ? m[1] : 'image/png';
  const buf = Buffer.from(m ? m[2] : String(imageBase64), 'base64');
  const ext = mime.includes('jpeg') || mime.includes('jpg') ? '.jpg' : '.png';
  ensureDir(TEMP_DIR);
  const tmpFile = path.join(TEMP_DIR, `ocr_${Date.now()}_${Math.random().toString(36).slice(2, 7)}${ext}`);
  try {
    fs.writeFileSync(tmpFile, buf);
    const res = await callHelperDaemon(`ocr-file ${tmpFile}`, 10000);
    if (!res.ok) throw new Error(res.error || '本地 OCR 未识别出文字');
    return {
      mode: 'local',
      engine: `Windows 本地离线 OCR (${res.language || '系统默认'})`,
      text: res.text || '',
      latencyMs: typeof res.ocrMs === 'number' ? res.ocrMs : (Date.now() - t0)
    };
  } finally {
    try { if (fs.existsSync(tmpFile)) fs.unlinkSync(tmpFile); } catch {}
  }
}

ipcMain.handle('ocr:run', async (_, body) => {
  const config = loadConfig();
  const mode = body.mode || config.general?.ocrMode || 'local';
  const proxyUrl = config.general?.proxyUrl || '';
  try {
    let result;
    if (mode === 'ai') {
      let imgB64 = body.imageBase64 || '';
      if (!imgB64 && body.fromClipboard && helperDaemon && helperDaemonReady) {
        const clipRes = await callHelperDaemon('clipboard-image-dataurl', 6000);
        if (!clipRes.ok) throw new Error(clipRes.error || '剪贴板里没有图片');
        imgB64 = clipRes.dataUrl || '';
      }
      result = await runAiVisionOcr({ imageBase64: imgB64, fromClipboard: !imgB64 && Boolean(body.fromClipboard), aiConfig: config.plugins?.ai_llm || {}, proxyUrl });
    } else {
      result = await runFastLocalOcrViaDaemon({ imageBase64: body.imageBase64 || '', fromClipboard: Boolean(body.fromClipboard) });
    }
    return { ok: true, ...result };
  } catch (err) {
    return { ok: false, error: err.message || 'OCR 识别失败' };
  }
});

ipcMain.handle('window:control', (_, action, payload) => {
  if (!mainWindow || mainWindow.isDestroyed()) return { ok: false };
  if (action === 'hide') hideMainWindow();
  else if (action === 'pin') {
    isPinned = typeof payload === 'boolean' ? payload : !isPinned;
    saveConfig({ general: { alwaysOnTop: isPinned } });
    if (isPinned) stopOutsidePoller();
    else if (mainWindow.isVisible()) startOutsidePoller();
    if (rebuildTrayMenu) rebuildTrayMenu();
    return { ok: true, pinned: isPinned };
  } else if (action === 'quit') {
    isQuitting = true;
    app.quit();
  }
  return { ok: true };
});

ipcMain.on('translate:cancel', (_, reqId) => {
  if (reqId === activeTranslateReqId) activeTranslateReqId++;
});

ipcMain.handle('translate:start', async (event, body) => {
  const reqId = Number(body.reqId) || (++activeTranslateReqId);
  activeTranslateReqId = reqId;
  const sender = event.sender;
  const emit = (type, data) => {
    if (reqId !== activeTranslateReqId || sender.isDestroyed()) return;
    sender.send('translate:event', { reqId, type, data });
  };

  const text = String(body.text || '').trim();
  const from = body.from || 'auto';
  const to = body.to || 'zh';
  const tone = body.tone || 'standard';

  if (!text) { emit('done', { count: 0 }); return { reqId }; }

  const config = loadConfig();
  const proxyUrl = config.general?.proxyUrl || '';
  const activePlugins = getAllPlugins(config.general?.pluginOrder).filter((plugin) => {
    const pCfg = config.plugins?.[plugin.id] || {};
    if (!pCfg.enabled) return false;
    if (typeof plugin.isApplicable === 'function' && !plugin.isApplicable(text)) return false;
    return true;
  });

  emit('start', {
    plugins: activePlugins.map((p) => ({
      id: p.id, name: p.name, badge: p.badge, iconText: p.iconText, iconClass: p.iconClass
    }))
  });

  if (activePlugins.length === 0) { emit('done', { count: 0 }); return { reqId }; }

  const resultsById = new Map();
  let fastestGoodTranslation = '';

  Promise.allSettled(
    activePlugins.map(async (plugin) => {
      const pCfg = config.plugins?.[plugin.id] || {};
      try {
        const result = await plugin.translate({
          text, from, to, tone, pluginConfig: pCfg, proxyUrl,
          onChunk: (delta, accumulated) => emit('chunk', { pluginId: plugin.id, delta, accumulated })
        });
        if (result && result.skipped) { emit('skip', { pluginId: plugin.id }); return; }
        if (result && result.text) {
          resultsById.set(plugin.id, result.text);
          if (!fastestGoodTranslation) fastestGoodTranslation = result.text;
        }
        emit('result', { pluginId: plugin.id, ...result });
      } catch (err) {
        emit('plugin_error', { pluginId: plugin.id, error: err.message || '翻译失败' });
      }
    })
  ).then(() => {
    if (reqId !== activeTranslateReqId) return;
    let bestTranslation = fastestGoodTranslation;
    if ((config.general?.resultSortMode || 'custom') !== 'speed') {
      for (const p of activePlugins) {
        if (resultsById.has(p.id)) { bestTranslation = resultsById.get(p.id); break; }
      }
    }
    const history = bestTranslation ? addHistory({ src: text, dst: bestTranslation, from, to }) : null;
    emit('done', { count: activePlugins.length, history });
  });

  return { reqId };
});

ipcMain.on('snip:cancel', () => {
  destroySnipWindow();
  callHelperDaemon('clear-screen', 1000).catch(() => {});
  cleanTempSnaps();
});

ipcMain.on('snip:complete', async (_, crop) => {
  // Instantly close snip overlay so user screen unfreezes in 0ms
  destroySnipWindow();
  cleanTempSnaps();

  const config = loadConfig();
  const mode = config.general?.ocrMode || 'local';
  const x = Math.max(0, Math.round(Number(crop?.x) || 0));
  const y = Math.max(0, Math.round(Number(crop?.y) || 0));
  const w = Math.max(1, Math.round(Number(crop?.w) || 1));
  const h = Math.max(1, Math.round(Number(crop?.h) || 1));

  if (mode === 'ai') {
    try {
      const res = await callHelperDaemon(`crop-dataurl ${x} ${y} ${w} ${h}`, 5000);
      if (res && res.ok && res.dataUrl) {
        showMainWindow({ nearCursor: true, focusInput: false, clearFirst: false });
        mainWindow.webContents.send('app:quick-action', { type: 'ocr-image', dataUrl: res.dataUrl });
        return;
      }
      showMainWindow({ nearCursor: true, focusInput: true, clearFirst: true });
      mainWindow.webContents.send('app:quick-action', { type: 'toast', message: res?.error || '截图裁剪失败' });
    } catch (err) {
      showMainWindow({ nearCursor: true, focusInput: true, clearFirst: true });
      mainWindow.webContents.send('app:quick-action', { type: 'toast', message: `截图失败: ${err.message}` });
    }
    return;
  }

  // Local OCR mode: crop in-memory Bitmap + pre-warmed WinRT OcrEngine (~10-40ms!),
  // then reveal WinBob ALREADY filled with the recognized text and ALREADY translating!
  try {
    const res = await callHelperDaemon(`ocr-crop ${x} ${y} ${w} ${h}`, 10000);
    const text = (res && res.ok && res.text ? res.text : '').trim();
    if (text) {
      showMainWindow({ nearCursor: true, focusInput: false, clearFirst: false, translateText: text });
    } else {
      showMainWindow({ nearCursor: true, focusInput: true, clearFirst: true });
      mainWindow.webContents.send('app:quick-action', { type: 'toast', message: (res && !res.ok && res.error) ? res.error : '未检测到文字' });
    }
  } catch (err) {
    showMainWindow({ nearCursor: true, focusInput: true, clearFirst: true });
    mainWindow.webContents.send('app:quick-action', { type: 'toast', message: `OCR 识别失败: ${err.message}` });
  }
});

function cleanTempSnaps() {
  try {
    if (!fs.existsSync(TEMP_DIR)) return;
    for (const f of fs.readdirSync(TEMP_DIR)) {
      if (f.startsWith('snap_')) { try { fs.unlinkSync(path.join(TEMP_DIR, f)); } catch {} }
    }
  } catch {}
}

app.on('second-instance', () => showMainWindow({ nearCursor: false, focusInput: true, clearFirst: true }));

app.whenReady().then(() => {
  startHelperDaemon();
  createMainWindow();
  createTray();
  registerGlobalShortcuts();
});

app.on('will-quit', () => {
  stopOutsidePoller();
  stopHelperDaemon();
  globalShortcut.unregisterAll();
  cleanTempSnaps();
});

app.on('window-all-closed', (e) => { if (!isQuitting) e.preventDefault(); });
