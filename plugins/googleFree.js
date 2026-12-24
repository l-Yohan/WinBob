const { rawRequest } = require('../lib/httpClient');

const LANG_MAP = {
  auto: 'auto',
  zh: 'zh-CN',
  'zh-tw': 'zh-TW',
  en: 'en',
  ja: 'ja',
  ko: 'ko',
  fr: 'fr',
  de: 'de',
  es: 'es',
  ru: 'ru'
};

module.exports = {
  id: 'google_free',
  name: 'Google 翻译',
  badge: '免 Key · 多语种',
  iconText: 'G',
  iconClass: 'google',
  description: '无需 AppKey，覆盖 130+ 语种（如网络受限可在插件顶部配置代理或自定义域名）',
  requiresKey: false,
  fields: [
    {
      key: 'mirrorHost',
      label: '接口域名（可选）',
      type: 'text',
      placeholder: 'translate.googleapis.com'
    }
  ],

  async translate({ text, from = 'auto', to = 'zh', pluginConfig = {}, proxyUrl = '' }) {
    const t0 = Date.now();
    const host = (pluginConfig.mirrorHost || 'translate.googleapis.com').trim().replace(/^https?:\/\//, '').replace(/\/+$/, '');
    const sl = LANG_MAP[from] || 'auto';
    const tl = LANG_MAP[to] || 'zh-CN';

    const clients = ['at', 'gtx'];
    let lastError = null;

    for (const client of clients) {
      try {
        const qs = new URLSearchParams({
          client,
          sl,
          tl,
          dt: 't',
          q: text
        });
        const url = `https://${host}/translate_a/single?${qs.toString()}`;
        const res = await rawRequest(url, {
          method: 'GET',
          timeoutMs: 10000,
          proxyUrl
        });
        if (res.status !== 200) {
          lastError = new Error(`Google 翻译请求失败 (HTTP ${res.status})，可检查代理设置`);
          continue;
        }
        const data = res.json();
        const segments = Array.isArray(data && data[0]) ? data[0] : [];
        const translated = segments.map((s) => (s && s[0]) || '').join('');
        const detected = typeof data[2] === 'string' ? data[2] : '';

        return {
          text: translated,
          detectedLang: detected,
          latencyMs: Date.now() - t0
        };
      } catch (e) {
        lastError = e;
      }
    }

    throw lastError || new Error('Google 翻译暂时不可用，请检查网络或代理设置');
  }
};
