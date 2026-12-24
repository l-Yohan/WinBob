const fs = require('fs');
const path = require('path');

const dictFree = require('./dictFree');
const aiLlm = require('./openaiCompatible');
const bingFree = require('./bingFree');
const googleFree = require('./googleFree');
const niutrans = require('./niutrans');
const caiyun = require('./caiyun');
const tencent = require('./tencent');
const volcengine = require('./volcengine');
const aliyun = require('./aliyun');
const deepl = require('./deepl');
const baidu = require('./baidu');
const youdao = require('./youdao');

const BUILTIN_PLUGINS = [
  dictFree,
  aiLlm,
  bingFree,
  googleFree,
  niutrans,
  caiyun,
  tencent,
  volcengine,
  aliyun,
  deepl,
  baidu,
  youdao
];

const CUSTOM_DIR = process.env.WINBOB_CUSTOM_PLUGINS_DIR || path.join(__dirname, 'custom');

function loadCustomPlugins() {
  if (!fs.existsSync(CUSTOM_DIR)) {
    fs.mkdirSync(CUSTOM_DIR, { recursive: true });
    return [];
  }
  const loaded = [];
  const files = fs.readdirSync(CUSTOM_DIR).filter((f) => f.endsWith('.js') && !f.startsWith('_'));
  for (const file of files) {
    const fullPath = path.join(CUSTOM_DIR, file);
    try {
      delete require.cache[require.resolve(fullPath)];
      const mod = require(fullPath);
      if (mod && mod.id && mod.name && typeof mod.translate === 'function') {
        loaded.push({
          badge: '自定义插件',
          iconText: (mod.iconText || mod.name.slice(0, 1)).toUpperCase(),
          iconClass: mod.iconClass || 'custom',
          description: mod.description || `外部扩展插件 (${file})`,
          requiresKey: Boolean(mod.requiresKey),
          fields: Array.isArray(mod.fields) ? mod.fields : [],
          ...mod,
          isCustom: true,
          fileName: file
        });
      }
    } catch (err) {
      console.error(`[WinBob] 加载自定义插件失败 (${file}):`, err.message);
    }
  }
  return loaded;
}

function sortPluginsByOrder(plugins, pluginOrder) {
  if (!Array.isArray(pluginOrder) || pluginOrder.length === 0) return plugins;
  const rank = new Map();
  pluginOrder.forEach((id, idx) => {
    if (!rank.has(id)) rank.set(id, idx);
  });
  return [...plugins].sort((a, b) => {
    const ra = rank.has(a.id) ? rank.get(a.id) : 9999;
    const rb = rank.has(b.id) ? rank.get(b.id) : 9999;
    return ra - rb;
  });
}

function getAllPlugins(pluginOrder) {
  const custom = loadCustomPlugins();
  const map = new Map();
  for (const p of BUILTIN_PLUGINS) map.set(p.id, p);
  for (const p of custom) map.set(p.id, p);
  return sortPluginsByOrder(Array.from(map.values()), pluginOrder);
}

function getPluginById(id) {
  return getAllPlugins().find((p) => p.id === id) || null;
}

function getPluginsMetadata(pluginOrder) {
  return getAllPlugins(pluginOrder).map((p) => ({
    id: p.id,
    name: p.name,
    badge: p.badge,
    iconText: p.iconText,
    iconClass: p.iconClass,
    description: p.description,
    requiresKey: Boolean(p.requiresKey),
    wordOnly: Boolean(p.wordOnly),
    isCustom: Boolean(p.isCustom),
    fileName: p.fileName || '',
    presets: p.presets || null,
    fields: p.fields || []
  }));
}

module.exports = {
  getAllPlugins,
  getPluginById,
  getPluginsMetadata,
  CUSTOM_DIR
};
