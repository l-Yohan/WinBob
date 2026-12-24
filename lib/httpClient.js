const http = require('http');
const https = require('https');
const tls = require('tls');
const zlib = require('zlib');
const { URL } = require('url');

// Persistent Keep-Alive agents with strict free-socket limits to prevent handle buildup
const keepAliveHttpAgent = new http.Agent({ keepAlive: true, maxSockets: 16, maxFreeSockets: 6, timeout: 25000, keepAliveMsecs: 15000 });
const keepAliveHttpsAgent = new https.Agent({ keepAlive: true, maxSockets: 16, maxFreeSockets: 6, timeout: 25000, keepAliveMsecs: 15000 });

function parseProxy(proxyUrl) {
  const raw = (proxyUrl || process.env.HTTPS_PROXY || process.env.HTTP_PROXY || '').trim();
  if (!raw) return null;
  try {
    const u = new URL(raw.includes('://') ? raw : `http://${raw}`);
    return {
      protocol: u.protocol,
      hostname: u.hostname,
      port: Number(u.port) || (u.protocol === 'https:' ? 443 : 80),
      auth: u.username ? `${decodeURIComponent(u.username)}:${decodeURIComponent(u.password)}` : ''
    };
  } catch {
    return null;
  }
}

function openProxiedTlsSocket(proxy, targetHost, targetPort, timeoutMs) {
  return new Promise((resolve, reject) => {
    const headers = { Host: `${targetHost}:${targetPort}` };
    if (proxy.auth) {
      headers['Proxy-Authorization'] = 'Basic ' + Buffer.from(proxy.auth).toString('base64');
    }
    const req = http.request({
      host: proxy.hostname,
      port: proxy.port,
      method: 'CONNECT',
      path: `${targetHost}:${targetPort}`,
      headers,
      timeout: timeoutMs
    });
    req.on('connect', (res, socket) => {
      if (res.statusCode !== 200) {
        socket.destroy();
        reject(new Error(`代理连接失败 (HTTP ${res.statusCode})`));
        return;
      }
      const tlsSocket = tls.connect({ socket, servername: targetHost }, () => resolve(tlsSocket));
      tlsSocket.on('error', reject);
    });
    req.on('timeout', () => req.destroy(new Error('代理连接超时')));
    req.on('error', reject);
    req.end();
  });
}

function decodeStream(res) {
  const enc = (res.headers['content-encoding'] || '').toLowerCase();
  if (enc === 'gzip') return res.pipe(zlib.createGunzip());
  if (enc === 'deflate') return res.pipe(zlib.createInflate());
  if (enc === 'br' && zlib.createBrotliDecompress) return res.pipe(zlib.createBrotliDecompress());
  return res;
}

async function rawRequest(urlStr, options = {}) {
  const {
    method = 'GET',
    headers = {},
    body = null,
    timeoutMs = 18000,
    proxyUrl = '',
    onData = null,
    redirectCount = 0
  } = options;

  const urlObj = new URL(urlStr);
  const isHttps = urlObj.protocol === 'https:';
  const proxy = parseProxy(proxyUrl);

  const reqHeaders = {
    'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36',
    'Accept-Encoding': onData ? 'identity' : 'gzip, deflate',
    ...headers
  };

  let payload = body;
  if (payload && typeof payload === 'object' && !Buffer.isBuffer(payload)) {
    payload = JSON.stringify(payload);
    if (!reqHeaders['Content-Type'] && !reqHeaders['content-type']) {
      reqHeaders['Content-Type'] = 'application/json; charset=utf-8';
    }
  }
  if (payload !== null && payload !== undefined) {
    const buf = Buffer.isBuffer(payload) ? payload : Buffer.from(String(payload), 'utf8');
    reqHeaders['Content-Length'] = buf.length;
    payload = buf;
  }

  let reqOptions;
  let transport;

  if (proxy && isHttps) {
    const socket = await openProxiedTlsSocket(proxy, urlObj.hostname, Number(urlObj.port) || 443, timeoutMs);
    transport = https;
    reqOptions = {
      method,
      hostname: urlObj.hostname,
      port: Number(urlObj.port) || 443,
      path: urlObj.pathname + urlObj.search,
      headers: reqHeaders,
      agent: false,
      createConnection: () => socket
    };
  } else if (proxy && !isHttps) {
    transport = http;
    if (proxy.auth) reqHeaders['Proxy-Authorization'] = 'Basic ' + Buffer.from(proxy.auth).toString('base64');
    reqHeaders.Host = urlObj.host;
    reqOptions = {
      method,
      hostname: proxy.hostname,
      port: proxy.port,
      path: urlStr,
      headers: reqHeaders,
      agent: false
    };
  } else {
    transport = isHttps ? https : http;
    reqOptions = {
      method,
      hostname: urlObj.hostname,
      port: Number(urlObj.port) || (isHttps ? 443 : 80),
      path: urlObj.pathname + urlObj.search,
      headers: reqHeaders,
      agent: isHttps ? keepAliveHttpsAgent : keepAliveHttpAgent
    };
  }

  return new Promise((resolve, reject) => {
    const req = transport.request(reqOptions, (res) => {
      if ([301, 302, 303, 307, 308].includes(res.statusCode) && res.headers.location && redirectCount < 3) {
        const nextUrl = new URL(res.headers.location, urlStr).toString();
        res.resume();
        rawRequest(nextUrl, { ...options, redirectCount: redirectCount + 1 }).then(resolve, reject);
        return;
      }

      const stream = decodeStream(res);
      const chunks = [];

      stream.on('data', (chunk) => {
        if (onData) {
          try { onData(chunk.toString('utf8'), res.statusCode); } catch {}
        }
        chunks.push(chunk);
      });

      stream.on('end', () => {
        const text = Buffer.concat(chunks).toString('utf8');
        resolve({
          status: res.statusCode,
          headers: res.headers,
          text,
          json() { return JSON.parse(text); }
        });
      });

      stream.on('error', reject);
    });

    req.setTimeout(timeoutMs, () => req.destroy(new Error(`请求超时 (${Math.round(timeoutMs / 1000)}s)`)));
    req.on('error', (err) => reject(new Error(err.message || '网络请求失败')));
    if (payload) req.write(payload);
    req.end();
  });
}

module.exports = { rawRequest };
