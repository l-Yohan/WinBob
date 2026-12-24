const crypto = require('crypto');
const { rawRequest } = require('../lib/httpClient');

const LANG_MAP = {
  auto: '',
  zh: 'zh',
  'zh-tw': 'zh-Hant',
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
  id: 'volcengine',
  name: '火山翻译 (字节跳动)',
  badge: 'AK/SK · 200万/月',
  iconText: '火',
  iconClass: 'volc',
  description: '字节跳动火山引擎机器翻译，每月 200 万字符免费额度，译文质量口碑极高',
  requiresKey: true,
  fields: [
    {
      key: 'accessKeyId',
      label: 'Access Key ID',
      type: 'text',
      placeholder: '在火山引擎密钥管理获取'
    },
    {
      key: 'secretAccessKey',
      label: 'Secret Access Key',
      type: 'password',
      placeholder: '填写你的 Secret Access Key'
    }
  ],

  async translate({ text, from = 'auto', to = 'zh', pluginConfig = {}, proxyUrl = '' }) {
    const t0 = Date.now();
    const ak = (pluginConfig.accessKeyId || '').trim();
    const sk = (pluginConfig.secretAccessKey || '').trim();
    if (!ak || !sk) {
      throw new Error('请先在「插件 / Key」中填写火山翻译的 Access Key ID 和 Secret Access Key');
    }

    const host = 'translate.volcengineapi.com';
    const service = 'translate';
    const region = 'cn-north-1';
    const query = 'Action=TranslateText&Version=2020-06-01';

    const bodyObj = {
      TargetLanguage: LANG_MAP[to] || 'zh',
      TextList: [text]
    };
    if (LANG_MAP[from]) bodyObj.SourceLanguage = LANG_MAP[from];
    const payload = JSON.stringify(bodyObj);

    const now = new Date();
    const xDate = now.toISOString().replace(/[:-]|\.\d{3}/g, '');
    const shortDate = xDate.slice(0, 8);
    const bodyHash = sha256Hex(payload);

    const signedHeaders = 'content-type;host;x-content-sha256;x-date';
    const canonicalHeaders = [
      'content-type:application/json',
      `host:${host}`,
      `x-content-sha256:${bodyHash}`,
      `x-date:${xDate}`,
      ''
    ].join('\n');

    const canonicalRequest = ['POST', '/', query, canonicalHeaders, signedHeaders, bodyHash].join('\n');
    const credentialScope = `${shortDate}/${region}/${service}/request`;
    const stringToSign = ['HMAC-SHA256', xDate, credentialScope, sha256Hex(canonicalRequest)].join('\n');

    const kDate = hmacSha256(sk, shortDate);
    const kRegion = hmacSha256(kDate, region);
    const kService = hmacSha256(kRegion, service);
    const kSigning = hmacSha256(kService, 'request');
    const signature = hmacSha256(kSigning, stringToSign, 'hex');

    const authorization = `HMAC-SHA256 Credential=${ak}/${credentialScope}, SignedHeaders=${signedHeaders}, Signature=${signature}`;

    const res = await rawRequest(`https://${host}/?${query}`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Host: host,
        'X-Date': xDate,
        'X-Content-Sha256': bodyHash,
        Authorization: authorization
      },
      body: payload,
      timeoutMs: 12000,
      proxyUrl
    });

    const data = res.json();
    if (data.ResponseMetadata?.Error) {
      throw new Error(`火山翻译错误: ${data.ResponseMetadata.Error.Message || data.ResponseMetadata.Error.Code}`);
    }

    const first = data.TranslationList && data.TranslationList[0];
    return {
      text: first ? first.Translation : '',
      detectedLang: first ? first.DetectedSourceLanguage : '',
      latencyMs: Date.now() - t0
    };
  }
};
