const { rawRequest } = require('../lib/httpClient');

const LANG_MAP = {
  auto: '',
  zh: 'ZH',
  'zh-tw': 'ZH-HANT',
  en: 'EN',
  ja: 'JA',
  ko: 'KO',
  fr: 'FR',
  de: 'DE',
  es: 'ES',
  ru: 'RU'
};

module.exports = {
  id: 'deepl',
  name: 'DeepL 翻译',
  badge: 'AppKey / DeepLX',
  iconText: 'DL',
  iconClass: 'deepl',
  description: '填写 DeepL 官方 API Key（支持免费版 :fx 与 Pro 版），或填写自建 DeepLX 接口地址',
  requiresKey: true,
  fields: [
    {
      key: 'apiKey',
      label: 'DeepL Auth Key',
      type: 'password',
      placeholder: 'xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx:fx'
    },
    {
      key: 'customUrl',
      label: '自定义 DeepLX 地址（可选，留空走官方）',
      type: 'text',
      placeholder: '例如 http://127.0.0.1:1188/translate'
    }
  ],

  async translate({ text, from = 'auto', to = 'zh', pluginConfig = {}, proxyUrl = '' }) {
    const t0 = Date.now();
    const apiKey = (pluginConfig.apiKey || '').trim();
    const customUrl = (pluginConfig.customUrl || '').trim();
    const targetLang = LANG_MAP[to] || 'ZH';
    const sourceLang = LANG_MAP[from] || '';

    // Mode 1: DeepLX custom endpoint
    if (customUrl) {
      const headers = { 'Content-Type': 'application/json' };
      if (apiKey) headers.Authorization = `Bearer ${apiKey}`;
      const res = await rawRequest(customUrl, {
        method: 'POST',
        headers,
        body: {
          text,
          source_lang: sourceLang || 'auto',
          target_lang: targetLang
        },
        timeoutMs: 15000,
        proxyUrl
      });
      if (res.status !== 200) throw new Error(`DeepLX 请求失败 (HTTP ${res.status})`);
      const data = res.json();
      return {
        text: data.data || data.translations?.[0]?.text || '',
        detectedLang: data.source_lang || '',
        latencyMs: Date.now() - t0
      };
    }

    // Mode 2: Official DeepL API
    if (!apiKey) {
      throw new Error('请先在「插件设置」中填写 DeepL Auth Key 或 DeepLX 地址');
    }
    const isFreeKey = apiKey.endsWith(':fx');
    const url = isFreeKey ? 'https://api-free.deepl.com/v2/translate' : 'https://api.deepl.com/v2/translate';
    const body = {
      text: [text],
      target_lang: targetLang
    };
    if (sourceLang) body.source_lang = sourceLang;

    const res = await rawRequest(url, {
      method: 'POST',
      headers: {
        Authorization: `DeepL-Auth-Key ${apiKey}`,
        'Content-Type': 'application/json'
      },
      body,
      timeoutMs: 15000,
      proxyUrl
    });

    if (res.status !== 200) {
      throw new Error(`DeepL API 错误 (HTTP ${res.status}): ${res.text.slice(0, 120)}`);
    }

    const data = res.json();
    const first = data.translations && data.translations[0];
    return {
      text: first ? first.text : '',
      detectedLang: first ? first.detected_source_language : '',
      latencyMs: Date.now() - t0
    };
  }
};
