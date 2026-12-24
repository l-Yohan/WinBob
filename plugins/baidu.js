const crypto = require('crypto');
const { rawRequest } = require('../lib/httpClient');

const LANG_MAP = {
  auto: 'auto',
  zh: 'zh',
  'zh-tw': 'cht',
  en: 'en',
  ja: 'jp',
  ko: 'kor',
  fr: 'fra',
  de: 'de',
  es: 'spa',
  ru: 'ru'
};

module.exports = {
  id: 'baidu',
  name: '百度翻译 API',
  badge: 'AppID + 密钥',
  iconText: '百',
  iconClass: 'baidu',
  description: '填写百度翻译开放平台 APP ID 与密钥（每月免费 100 万字符，国内极速稳定）',
  requiresKey: true,
  fields: [
    {
      key: 'appId',
      label: 'APP ID',
      type: 'text',
      placeholder: '在 fanyi-api.baidu.com 获取'
    },
    {
      key: 'appKey',
      label: '密钥 (Secret Key)',
      type: 'password',
      placeholder: '填写你的百度翻译密钥'
    }
  ],

  async translate({ text, from = 'auto', to = 'zh', pluginConfig = {}, proxyUrl = '' }) {
    const t0 = Date.now();
    const appId = (pluginConfig.appId || '').trim();
    const appKey = (pluginConfig.appKey || '').trim();
    if (!appId || !appKey) {
      throw new Error('请先在「插件设置」中填写百度翻译的 APP ID 和密钥');
    }

    const salt = Date.now().toString();
    const sign = crypto.createHash('md5').update(`${appId}${text}${salt}${appKey}`).digest('hex');

    const form = new URLSearchParams({
      q: text,
      from: LANG_MAP[from] || 'auto',
      to: LANG_MAP[to] || 'zh',
      appid: appId,
      salt,
      sign
    });

    const res = await rawRequest('https://fanyi-api.baidu.com/api/trans/vip/translate', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded'
      },
      body: form.toString(),
      timeoutMs: 12000,
      proxyUrl
    });

    const data = res.json();
    if (data.error_code) {
      throw new Error(`百度翻译错误 (${data.error_code}): ${data.error_msg || '请检查 APP ID 与密钥'}`);
    }
    const translated = (data.trans_result || []).map((r) => r.dst).join('\n');
    return {
      text: translated,
      detectedLang: data.from || '',
      latencyMs: Date.now() - t0
    };
  }
};
