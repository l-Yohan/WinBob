const { rawRequest } = require('../lib/httpClient');

const LANG_MAP = {
  auto: 'auto',
  zh: 'zh',
  'zh-tw': 'zh',
  en: 'en',
  ja: 'ja'
};

module.exports = {
  id: 'caiyun',
  name: '彩云小译 (Caiyun)',
  badge: 'Token · 中英日地道',
  iconText: '彩',
  iconClass: 'caiyun',
  description: 'Bob 经典必装引擎，中/英/日互译流畅自然，国内直连极快',
  requiresKey: true,
  fields: [
    {
      key: 'token',
      label: '彩云小译 Token',
      type: 'password',
      placeholder: '在 dashboard.caiyunapp.com 获取'
    }
  ],

  async translate({ text, from = 'auto', to = 'zh', pluginConfig = {}, proxyUrl = '' }) {
    const t0 = Date.now();
    const token = (pluginConfig.token || '').trim();
    if (!token) {
      throw new Error('请先在「插件 / Key」中填写彩云小译 Token');
    }

    const src = LANG_MAP[from] || 'auto';
    const dst = LANG_MAP[to];
    if (!dst) {
      throw new Error('彩云小译目前仅支持中、英、日互译');
    }

    const res = await rawRequest('https://api.interpreter.caiyunai.com/v1/translator', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'x-authorization': `token ${token}`
      },
      body: {
        source: text.split('\n'),
        trans_type: `${src}2${dst}`,
        request_id: `winbob_${Date.now()}`,
        detect: src === 'auto'
      },
      timeoutMs: 12000,
      proxyUrl
    });

    if (res.status !== 200) {
      throw new Error(`彩云小译请求失败 (HTTP ${res.status}): ${res.text.slice(0, 100)}`);
    }

    const data = res.json();
    const target = Array.isArray(data.target) ? data.target.join('\n') : (data.target || '');
    return {
      text: target.trim(),
      latencyMs: Date.now() - t0
    };
  }
};
