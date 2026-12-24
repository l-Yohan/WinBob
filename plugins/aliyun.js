const crypto = require('crypto');
const { rawRequest } = require('../lib/httpClient');

const LANG_MAP = {
  auto: 'auto',
  zh: 'zh',
  'zh-tw': 'zh-tw',
  en: 'en',
  ja: 'ja',
  ko: 'ko',
  fr: 'fr',
  de: 'de',
  es: 'es',
  ru: 'ru'
};

function percentEncode(str) {
  return encodeURIComponent(str)
    .replace(/!/g, '%21')
    .replace(/'/g, '%27')
    .replace(/\(/g, '%28')
    .replace(/\)/g, '%29')
    .replace(/\*/g, '%2A');
}

module.exports = {
  id: 'aliyun',
  name: '阿里云机器翻译',
  badge: 'AK/SK · 100万/月',
  iconText: '阿',
  iconClass: 'aliyun',
  description: '阿里云机器翻译通用版，每月 100 万字符免费额度，电商与技术文档表现出色',
  requiresKey: true,
  fields: [
    {
      key: 'accessKeyId',
      label: 'AccessKey ID',
      type: 'text',
      placeholder: '在阿里云 RAM 控制台获取'
    },
    {
      key: 'accessKeySecret',
      label: 'AccessKey Secret',
      type: 'password',
      placeholder: '填写你的 AccessKey Secret'
    }
  ],

  async translate({ text, from = 'auto', to = 'zh', pluginConfig = {}, proxyUrl = '' }) {
    const t0 = Date.now();
    const ak = (pluginConfig.accessKeyId || '').trim();
    const sk = (pluginConfig.accessKeySecret || '').trim();
    if (!ak || !sk) {
      throw new Error('请先在「插件 / Key」中填写阿里云 AccessKey ID 和 AccessKey Secret');
    }

    const params = {
      AccessKeyId: ak,
      Action: 'TranslateGeneral',
      Format: 'JSON',
      FormatType: 'text',
      Scene: 'general',
      SignatureMethod: 'HMAC-SHA1',
      SignatureNonce: `${Date.now()}_${Math.random().toString(36).slice(2)}`,
      SignatureVersion: '1.0',
      SourceLanguage: LANG_MAP[from] || 'auto',
      SourceText: text,
      TargetLanguage: LANG_MAP[to] || 'zh',
      Timestamp: new Date().toISOString().replace(/\.\d{3}Z$/, 'Z'),
      Version: '2018-10-12'
    };

    const sortedKeys = Object.keys(params).sort();
    const canonicalQuery = sortedKeys.map((k) => `${percentEncode(k)}=${percentEncode(params[k])}`).join('&');
    const stringToSign = `POST&${percentEncode('/')}&${percentEncode(canonicalQuery)}`;
    const signature = crypto.createHmac('sha1', `${sk}&`).update(stringToSign, 'utf8').digest('base64');

    const body = `${canonicalQuery}&Signature=${percentEncode(signature)}`;

    const res = await rawRequest('https://mt.cn-hangzhou.aliyuncs.com/', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/x-www-form-urlencoded'
      },
      body,
      timeoutMs: 12000,
      proxyUrl
    });

    const data = res.json();
    if (data.Code && String(data.Code) !== '200') {
      throw new Error(`阿里云翻译错误 (${data.Code}): ${data.Message || '请检查 AK/SK 与权限'}`);
    }

    return {
      text: data.Data?.Translated || '',
      detectedLang: data.Data?.DetectedLanguage || '',
      latencyMs: Date.now() - t0
    };
  }
};
