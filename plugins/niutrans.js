const { rawRequest } = require('../lib/httpClient');

const LANG_MAP = {
  auto: 'auto',
  zh: 'zh',
  'zh-tw': 'cht',
  en: 'en',
  ja: 'ja',
  ko: 'ko',
  fr: 'fr',
  de: 'de',
  es: 'es',
  ru: 'ru'
};

module.exports = {
  id: 'niutrans',
  name: '小牛翻译 (NiuTrans)',
  badge: 'API Key · 20万/天免费',
  iconText: '牛',
  iconClass: 'niutrans',
  description: 'Bob 最受欢迎的国内引擎之一，支持 450+ 语种，每天 20 万字符免费额度',
  requiresKey: true,
  fields: [
    {
      key: 'apiKey',
      label: '小牛 API Key',
      type: 'password',
      placeholder: '在 niutrans.com 控制台获取'
    }
  ],

  async translate({ text, from = 'auto', to = 'zh', pluginConfig = {}, proxyUrl = '' }) {
    const t0 = Date.now();
    const apiKey = (pluginConfig.apiKey || '').trim();
    if (!apiKey) {
      throw new Error('请先在「插件 / Key」中填写小牛翻译 API Key');
    }

    const res = await rawRequest('https://api.niutrans.com/NiuTransServer/translation', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: {
        from: LANG_MAP[from] || 'auto',
        to: LANG_MAP[to] || 'zh',
        apikey: apiKey,
        src_text: text
      },
      timeoutMs: 12000,
      proxyUrl
    });

    const data = res.json();
    if (data.error_code) {
      throw new Error(`小牛翻译错误 (${data.error_code}): ${data.error_msg || '请检查 API Key'}`);
    }

    return {
      text: (data.tgt_text || '').trim(),
      detectedLang: data.from || '',
      latencyMs: Date.now() - t0
    };
  }
};
