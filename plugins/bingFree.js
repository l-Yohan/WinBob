const { rawRequest } = require('../lib/httpClient');

let cachedAuth = null;

const LANG_MAP = {
  auto: 'auto-detect',
  zh: 'zh-Hans',
  'zh-tw': 'zh-Hant',
  en: 'en',
  ja: 'ja',
  ko: 'ko',
  fr: 'fr',
  de: 'de',
  es: 'es',
  ru: 'ru'
};

async function getBingWebAuth(proxyUrl) {
  if (cachedAuth && Date.now() < cachedAuth.expireAt) {
    return cachedAuth;
  }

  const res = await rawRequest('https://cn.bing.com/translator', {
    method: 'GET',
    headers: {
      'Accept-Language': 'zh-CN,zh;q=0.9,en;q=0.8'
    },
    timeoutMs: 12000,
    proxyUrl
  });

  if (res.status !== 200 || !res.text) {
    throw new Error(`无法访问 Bing 翻译页面 (HTTP ${res.status})`);
  }

  const igMatch = res.text.match(/IG:"([A-Za-z0-9]+)"/);
  const paramsMatch = res.text.match(/params_AbusePreventionHelper\s*=\s*\[(\d+),"([^"]+)",(\d+)\]/);

  if (!igMatch || !paramsMatch) {
    throw new Error('未能解析 Bing 翻译会话令牌，建议在「插件设置」中启用其它引擎');
  }

  const setCookies = res.headers['set-cookie'];
  const cookieHeader = Array.isArray(setCookies)
    ? setCookies.map((c) => c.split(';')[0]).join('; ')
    : '';

  cachedAuth = {
    ig: igMatch[1],
    key: paramsMatch[1],
    token: paramsMatch[2],
    cookie: cookieHeader,
    expireAt: Date.now() + Math.min(Number(paramsMatch[3]) || 1800000, 15 * 60 * 1000)
  };
  return cachedAuth;
}

module.exports = {
  id: 'bing_free',
  name: '微软 Bing 翻译',
  badge: '免 Key · 稳定',
  iconText: 'Bi',
  iconClass: 'bing',
  description: '无需配置 AppKey，国内直连稳定快速，自动检测语种',
  requiresKey: false,
  fields: [],

  async translate({ text, from = 'auto', to = 'zh', proxyUrl = '' }) {
    const t0 = Date.now();
    const auth = await getBingWebAuth(proxyUrl);
    const fromLang = LANG_MAP[from] || 'auto-detect';
    const toLang = LANG_MAP[to] || 'zh-Hans';

    const form = new URLSearchParams({
      fromLang,
      text,
      to: toLang,
      token: auth.token,
      key: auth.key,
      tryFetchingGenderDebiasedTranslations: 'true'
    });

    const url = `https://cn.bing.com/ttranslatev3?isVertical=1&&IG=${auth.ig}&IID=translator.5028`;
    const res = await rawRequest(url, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded',
        Origin: 'https://cn.bing.com',
        Referer: 'https://cn.bing.com/translator',
        ...(auth.cookie ? { Cookie: auth.cookie } : {})
      },
      body: form.toString(),
      timeoutMs: 12000,
      proxyUrl
    });

    if (res.status !== 200) {
      cachedAuth = null;
      throw new Error(`微软 Bing 翻译失败 (HTTP ${res.status})`);
    }

    const data = res.json();
    if (!Array.isArray(data) || !data[0] || !data[0].translations) {
      cachedAuth = null;
      throw new Error('Bing 返回格式异常，请重试或配置其它 AppKey 插件');
    }

    const item = data[0];
    return {
      text: item.translations[0]?.text || '',
      detectedLang: item.detectedLanguage?.language || '',
      latencyMs: Date.now() - t0
    };
  }
};
