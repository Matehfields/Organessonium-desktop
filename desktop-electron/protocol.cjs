const { createReadStream } = require('node:fs');
const fs = require('node:fs/promises');
const path = require('node:path');
const { Readable } = require('node:stream');

const origin = 'https://organessonium.local';
const mediaOrigin = 'https://media.organessonium.local';
const pages = new Set(['/index.html', '/setup.html']);
const types = new Map([
  ['.html', 'text/html; charset=utf-8'], ['.css', 'text/css; charset=utf-8'],
  ['.js', 'text/javascript; charset=utf-8'], ['.mjs', 'text/javascript; charset=utf-8'],
  ['.json', 'application/json'], ['.wasm', 'application/wasm'], ['.woff2', 'font/woff2'],
  ['.ttf', 'font/ttf'], ['.png', 'image/png'], ['.svg', 'image/svg+xml']
]);

function parse(url) {
  try {
    const uri = new URL(url);
    return uri.username || uri.password ? null : uri;
  } catch { return null; }
}

function isAppPage(url) {
  const uri = parse(url);
  return uri?.origin === origin && pages.has(uri.pathname);
}

function isPdfUrl(url) {
  const uri = parse(url);
  return uri?.origin === mediaOrigin && !uri.search && /^\/pdf\/[a-f0-9]{32}$/.test(uri.pathname);
}

function contained(root, file) {
  const relative = path.relative(root, file);
  return relative && relative !== '..' && !relative.startsWith('..' + path.sep) && !path.isAbsolute(relative);
}

async function openAsset(root, url, method) {
  try {
    const uri = parse(url);
    if (uri?.origin !== origin || !['GET', 'HEAD'].includes(method)) return new Response(null, { status: 404 });
    const parts = uri.pathname.slice(1).split('/').map(decodeURIComponent);
    if (parts.some(part => !part || part.startsWith('.') || /[\\/:\u0000-\u001f]/.test(part)))
      return new Response(null, { status: 404 });
    const file = await fs.realpath(path.join(root, ...parts));
    const type = types.get(path.extname(file).toLowerCase());
    if (!type || !contained(root, file)) return new Response(null, { status: 404 });
    const attributes = await fs.stat(file);
    if (!attributes.isFile()) return new Response(null, { status: 404 });
    const body = method === 'HEAD' ? null : Readable.toWeb(createReadStream(file));
    return new Response(body, { headers: { 'Content-Type': type, 'Content-Length': attributes.size,
      'X-Content-Type-Options': 'nosniff' } });
  } catch { return new Response(null, { status: 404 }); }
}

function proxyMedia(request, endpoint) {
  const uri = parse(request.url);
  if (uri?.origin !== mediaOrigin || !['GET', 'HEAD'].includes(request.method) ||
      (!isPdfUrl(request.url) && !/^\/(preview|video-cache|thumbnail)\/[a-z\d_.-]+$/i.test(uri.pathname)))
    return new Response(null, { status: 404 });
  const headers = { 'X-Organessonium-Host': endpoint.key };
  const range = request.headers.get('Range');
  if (range) headers.Range = range;
  return fetch(`http://127.0.0.1:${endpoint.port}${uri.pathname}${uri.search}`, {
    method: request.method, headers, signal: request.signal, redirect: 'error'
  }).catch(() => new Response(null, { status: 503 }));
}

function isFrameBlob(url) {
  return /^blob:https:\/\/organessonium\.local\/[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(url);
}

module.exports = { origin, mediaOrigin, isAppPage, isPdfUrl, isFrameBlob, openAsset, proxyMedia };
