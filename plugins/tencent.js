const crypto = require('crypto');
const { rawRequest } = require('../lib/httpClient');

const LANG_MAP = {
  auto: 'auto',
  zh: 'zh',
  'zh-tw': 'zh-TW',
  en: 'en',
  ja: 'ja',
  ko: 'ko',
  fr: 'fr',
  de: 'de',
  es: 'es',
  ru: 'ru'
};

function hmacSha256(key, msg, enc) {
  return crypto.createHmac('sha256', key).update(msg, 'utf8').digest(enc);
}

function sha256Hex(msg) {
  return crypto.createHash('sha256').update(msg, 'utf8').digest('hex');
}

module.exports = {
  id: 'tencent',
  name: '腾讯翻译君 (TMT)',
  badge: 'SecretId/Key · 500万/月',
  iconText: '腾',
  iconClass: 'tencent',
  description: '腾讯云机器翻译官方 API，每月 500 万字符免费额度，响应极快',
  requiresKey: true,
  fields: [
    {
      key: 'secretId',
      label: 'SecretId',
      type: 'text',
      placeholder: '在腾讯云访问管理 API 密钥处获取'
    },
    {
      key: 'secretKey',
      label: 'SecretKey',
      type: 'password',
      placeholder: '填写你的 SecretKey'
    },
    {
      key: 'region',
      label: '地域 Region（默认 ap-beijing）',
      type: 'text',
      placeholder: 'ap-beijing / ap-shanghai / ap-guangzhou'
    }
  ],

  async translate({ text, from = 'auto', to = 'zh', pluginConfig = {}, proxyUrl = '' }) {
    const t0 = Date.now();
    const secretId = (pluginConfig.secretId || '').trim();
    const secretKey = (pluginConfig.secretKey || '').trim();
    const region = (pluginConfig.region || 'ap-beijing').trim();

    if (!secretId || !secretKey) {
      throw new Error('请先在「插件 / Key」中填写腾讯翻译君的 SecretId 和 SecretKey');
    }

    const host = 'tmt.tencentcloudapi.com';
    const service = 'tmt';
    const action = 'TextTranslate';
    const version = '2018-03-21';
    const timestamp = Math.floor(Date.now() / 1000);
    const date = new Date(timestamp * 1000).toISOString().slice(0, 10);

    const payload = JSON.stringify({
      SourceText: text,
      Source: LANG_MAP[from] || 'auto',
      Target: LANG_MAP[to] || 'zh',
      ProjectId: 0
    });

    const canonicalHeaders = `content-type:application/json; charset=utf-8\nhost:${host}\nx-tc-action:${action.toLowerCase()}\n`;
    const signedHeaders = 'content-type;host;x-tc-action';
    const canonicalRequest = [
      'POST',
      '/',
      '',
      canonicalHeaders,
      signedHeaders,
      sha256Hex(payload)
    ].join('\n');

    const credentialScope = `${date}/${service}/tc3_request`;
    const stringToSign = [
      'TC3-HMAC-SHA256',
      timestamp,
      credentialScope,
      sha256Hex(canonicalRequest)
    ].join('\n');

    const secretDate = hmacSha256(`TC3${secretKey}`, date);
    const secretService = hmacSha256(secretDate, service);
    const secretSigning = hmacSha256(secretService, 'tc3_request');
    const signature = hmacSha256(secretSigning, stringToSign, 'hex');

    const authorization = `TC3-HMAC-SHA256 Credential=${secretId}/${credentialScope}, SignedHeaders=${signedHeaders}, Signature=${signature}`;

    const res = await rawRequest(`https://${host}/`, {
      method: 'POST',
      headers: {
        Authorization: authorization,
        'Content-Type': 'application/json; charset=utf-8',
        Host: host,
        'X-TC-Action': action,
        'X-TC-Timestamp': String(timestamp),
        'X-TC-Version': version,
        'X-TC-Region': region
      },
      body: payload,
      timeoutMs: 12000,
      proxyUrl
    });

    const data = res.json();
    if (data.Response?.Error) {
      throw new Error(`腾讯翻译错误 (${data.Response.Error.Code}): ${data.Response.Error.Message}`);
    }

    return {
      text: data.Response?.TargetText || '',
      detectedLang: data.Response?.Source || '',
      latencyMs: Date.now() - t0
    };
  }
};
