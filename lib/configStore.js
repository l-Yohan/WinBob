const fs = require('fs');
const path = require('path');

const DATA_DIR = process.env.WINBOB_DATA_DIR || path.join(__dirname, '..', 'data');
const CONFIG_PATH = path.join(DATA_DIR, 'config.json');
const HISTORY_PATH = path.join(DATA_DIR, 'history.json');

const DEFAULT_SHORTCUTS = {
  selectionTranslate: 'Alt+1',
  ocrModal: 'Alt+2',
  focusInput: 'Alt+A',
  translate: 'Enter',
  clipOcr: 'Alt+Shift+S',
  copyFirst: 'Alt+C',
  swapLang: 'Alt+X',
  mergeLines: 'Alt+M',
  togglePlugins: 'Alt+P'
};

const DEFAULT_CONFIG = {
  general: {
    proxyUrl: '',
    themeStyle: 'aurora',      // aurora | sakura | glacier | obsidian | cyber
    windowSize: 'compact',     // compact | standard | wide
    alwaysOnTop: false,
    autoTranslate: true,       // real-time debounced auto-translate
    autoTranslateDelay: 300,   // ms
    ocrMode: 'local',          // local | ai
    defaultTargetLang: 'zh',
    pluginOrder: [],           // custom display order of plugin IDs
    resultSortMode: 'custom'   // custom | speed
  },
  shortcuts: { ...DEFAULT_SHORTCUTS },
  plugins: {
    dict_free: { enabled: true },
    ai_llm: {
      enabled: false,
      preset: 'deepseek',
      baseUrl: 'https://api.deepseek.com/v1',
      apiKey: '',
      model: 'deepseek-chat',
      visionModel: 'gpt-4o-mini'
    },
    bing_free: { enabled: true },
    google_free: { enabled: true, mirrorHost: 'translate.googleapis.com' },
    niutrans: { enabled: false, apiKey: '' },
    caiyun: { enabled: false, token: '' },
    tencent: { enabled: false, secretId: '', secretKey: '', region: 'ap-beijing' },
    volcengine: { enabled: false, accessKeyId: '', secretAccessKey: '' },
    aliyun: { enabled: false, accessKeyId: '', accessKeySecret: '' },
    deepl: { enabled: false, apiKey: '', customUrl: '' },
    baidu: { enabled: false, appId: '', appKey: '' },
    youdao: { enabled: false, appKey: '', appSecret: '' }
  }
};

function ensureDir() {
  if (!fs.existsSync(DATA_DIR)) fs.mkdirSync(DATA_DIR, { recursive: true });
}

function deepMerge(target, source) {
  const out = { ...target };
  if (!source || typeof source !== 'object') return out;
  for (const key of Object.keys(source)) {
    if (
      source[key] &&
      typeof source[key] === 'object' &&
      !Array.isArray(source[key]) &&
      target[key] &&
      typeof target[key] === 'object'
    ) {
      out[key] = deepMerge(target[key], source[key]);
    } else if (source[key] !== undefined) {
      out[key] = source[key];
    }
  }
  return out;
}

function loadConfig() {
  ensureDir();
  if (!fs.existsSync(CONFIG_PATH)) {
    fs.writeFileSync(CONFIG_PATH, JSON.stringify(DEFAULT_CONFIG, null, 2), 'utf8');
    return deepMerge(DEFAULT_CONFIG, {});
  }
  try {
    const raw = JSON.parse(fs.readFileSync(CONFIG_PATH, 'utf8'));
    return deepMerge(DEFAULT_CONFIG, raw);
  } catch {
    return deepMerge(DEFAULT_CONFIG, {});
  }
}

function saveConfig(patch) {
  ensureDir();
  const current = loadConfig();
  const next = deepMerge(current, patch);
  fs.writeFileSync(CONFIG_PATH, JSON.stringify(next, null, 2), 'utf8');
  return next;
}

function loadHistory() {
  ensureDir();
  if (!fs.existsSync(HISTORY_PATH)) return [];
  try {
    const arr = JSON.parse(fs.readFileSync(HISTORY_PATH, 'utf8'));
    return Array.isArray(arr) ? arr : [];
  } catch {
    return [];
  }
}

function addHistory(entry) {
  ensureDir();
  const safeSrc = String(entry.src || '').slice(0, 400);
  const safeDst = String(entry.dst || '').slice(0, 400);
  const list = loadHistory().filter((item) => item.src !== safeSrc);
  list.unshift({
    id: Date.now().toString(36),
    src: safeSrc,
    dst: safeDst,
    from: entry.from || 'auto',
    to: entry.to || 'zh',
    time: new Date().toISOString()
  });
  const trimmed = list.slice(0, 50);
  fs.writeFileSync(HISTORY_PATH, JSON.stringify(trimmed, null, 2), 'utf8');
  return trimmed;
}

function clearHistory() {
  ensureDir();
  fs.writeFileSync(HISTORY_PATH, '[]', 'utf8');
  return [];
}

module.exports = {
  loadConfig,
  saveConfig,
  loadHistory,
  addHistory,
  clearHistory,
  DEFAULT_CONFIG,
  DEFAULT_SHORTCUTS
};
