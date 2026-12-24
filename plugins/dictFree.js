const { rawRequest } = require('../lib/httpClient');

function isSingleEnglishWord(text) {
  return /^[a-zA-Z][a-zA-Z'-]{0,30}$/.test(text.trim());
}

async function queryYoudaoDict(word, proxyUrl) {
  const url = `https://dict.youdao.com/jsonapi?q=${encodeURIComponent(word)}&le=en`;
  const res = await rawRequest(url, {
    method: 'GET',
    timeoutMs: 10000,
    proxyUrl
  });
  if (res.status !== 200) throw new Error(`有道词典 HTTP ${res.status}`);
  const data = res.json();

  const ecWord = data.ec && data.ec.word && data.ec.word[0];
  if (!ecWord) return null;

  const meanings = [];
  if (Array.isArray(ecWord.trs)) {
    for (const trObj of ecWord.trs.slice(0, 6)) {
      const rawLine =
        trObj &&
        trObj.tr &&
        trObj.tr[0] &&
        trObj.tr[0].l &&
        trObj.tr[0].l.i &&
        trObj.tr[0].l.i[0];
      if (!rawLine) continue;
      const m = rawLine.match(/^([a-z]+\.)\s*(.+)$/i);
      if (m) {
        meanings.push({ pos: m[1], def: m[2] });
      } else {
        meanings.push({ pos: '释义', def: rawLine });
      }
    }
  }

  let exampleEn = '';
  let exampleZh = '';
  const blng = data.blng_sents_part && data.blng_sents_part['sentence-pair'];
  if (Array.isArray(blng) && blng[0]) {
    exampleEn = (blng[0].sentence || '').replace(/<[^>]+>/g, '');
    exampleZh = (blng[0]['sentence-translation'] || '').replace(/<[^>]+>/g, '');
  }

  const synonyms = [];
  const synoGroups = data.syno && data.syno.synos;
  if (Array.isArray(synoGroups)) {
    for (const g of synoGroups) {
      const ws = g && g.syno && g.syno.ws;
      if (Array.isArray(ws)) {
        for (const w of ws) {
          if (w && w.w && synonyms.length < 6 && !synonyms.includes(w.w)) {
            synonyms.push(w.w);
          }
        }
      }
    }
  }

  const wfs = [];
  if (Array.isArray(ecWord.wfs)) {
    for (const item of ecWord.wfs) {
      if (item && item.wf && item.wf.name && item.wf.value) {
        wfs.push(`${item.wf.name}: ${item.wf.value}`);
      }
    }
  }

  return {
    word: ecWord['return-phrase'] && ecWord['return-phrase'].l ? ecWord['return-phrase'].l.i : word,
    us: ecWord.usphone ? `/${ecWord.usphone}/` : '',
    uk: ecWord.ukphone ? `/${ecWord.ukphone}/` : '',
    usAudio: `https://dict.youdao.com/dictvoice?audio=${encodeURIComponent(word)}&type=2`,
    ukAudio: `https://dict.youdao.com/dictvoice?audio=${encodeURIComponent(word)}&type=1`,
    meanings,
    exampleEn,
    exampleZh,
    synonyms,
    forms: wfs
  };
}

async function queryFreeDictionaryApi(word, proxyUrl) {
  const url = `https://api.dictionaryapi.dev/api/v2/entries/en/${encodeURIComponent(word)}`;
  const res = await rawRequest(url, { method: 'GET', timeoutMs: 10000, proxyUrl });
  if (res.status !== 200) return null;
  const arr = res.json();
  const entry = Array.isArray(arr) ? arr[0] : null;
  if (!entry) return null;

  const phonetic = entry.phonetic || (entry.phonetics && entry.phonetics.find((p) => p.text)?.text) || '';
  const meanings = [];
  let exampleEn = '';
  const synonyms = [];

  for (const m of (entry.meanings || []).slice(0, 4)) {
    const firstDef = m.definitions && m.definitions[0];
    if (firstDef) {
      meanings.push({ pos: m.partOfSpeech, def: firstDef.definition });
      if (!exampleEn && firstDef.example) exampleEn = firstDef.example;
    }
    for (const s of m.synonyms || []) {
      if (synonyms.length < 6 && !synonyms.includes(s)) synonyms.push(s);
    }
  }

  return {
    word: entry.word || word,
    us: phonetic,
    uk: phonetic,
    meanings,
    exampleEn,
    exampleZh: '',
    synonyms,
    forms: []
  };
}

module.exports = {
  id: 'dict_free',
  name: '有道 / 牛津词典',
  badge: '单字自动展开',
  iconText: '词',
  iconClass: 'dict',
  description: '查询单个英文单词时自动激活，展示英/美音标、词性释义、双语例句与近义词',
  requiresKey: false,
  wordOnly: true,
  fields: [],

  isApplicable(text) {
    return isSingleEnglishWord(text);
  },

  async translate({ text, proxyUrl = '' }) {
    const word = text.trim();
    if (!isSingleEnglishWord(word)) {
      return { skipped: true };
    }
    const t0 = Date.now();
    let dict = null;
    try {
      dict = await queryYoudaoDict(word, proxyUrl);
    } catch {
      // fallback below
    }
    if (!dict) {
      dict = await queryFreeDictionaryApi(word, proxyUrl);
    }
    if (!dict) {
      return { skipped: true };
    }
    const summaryText = dict.meanings.map((m) => `${m.pos} ${m.def}`).join('；');
    return {
      text: summaryText,
      dict,
      detectedLang: 'en',
      latencyMs: Date.now() - t0
    };
  }
};
