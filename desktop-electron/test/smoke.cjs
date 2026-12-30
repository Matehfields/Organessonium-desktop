const assert = require('node:assert/strict');
const { mkdtempSync, mkdirSync, existsSync, rmSync, readFileSync, realpathSync } = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { once } = require('node:events');
const { app, nativeTheme } = require('electron');
const { start } = require('../main.cjs');
const { openAsset } = require('../protocol.cjs');

const pages = [];
app.on('web-contents-created', (_event, contents) => contents.on('did-start-navigation', navigation => {
  if (navigation.isMainFrame) pages.push(navigation.url);
}));

const base = mkdtempSync(path.join(os.tmpdir(), 'organessonium-electron-'));
const profile = path.join(base, 'browser');
mkdirSync(profile);
app.setPath('userData', profile);
const timer = setTimeout(() => { console.error('Timeout na janela Electron.'); app.exit(1); }, 45000);

async function waitFor(contents, expression) {
  for (let attempt = 0; attempt < 100; attempt++) {
    if (await contents.executeJavaScript(expression)) return;
    await new Promise(resolve => setTimeout(resolve, 50));
  }
  throw new Error('Estado esperado da interface não foi exibido.');
}

async function verifyNativePdf(browser) {
  // A local one-page PDF with a distinctive colored rectangle exercises the native renderer.
  const contents = browser.webContents;
  const drawing = '0.8 0.1 0.6 rg\n20 20 160 160 re f\n';
  const objects = ['<< /Type /Catalog /Pages 2 0 R >>', '<< /Type /Pages /Count 1 /Kids [3 0 R] >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources <<>> /Contents 4 0 R >>',
    `<< /Length ${drawing.length} >>\nstream\n${drawing}endstream`];
  let pdf = '%PDF-1.4\n';
  const offsets = objects.map((object, index) => {
    const offset = pdf.length;
    pdf += `${index + 1} 0 obj\n${object}\nendobj\n`;
    return offset;
  });
  const xref = pdf.length;
  pdf += `xref\n0 5\n0000000000 65535 f \n${offsets.map(offset => `${String(offset).padStart(10, '0')} 00000 n \n`).join('')}` +
    `trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`;
  const bytes = Buffer.from(pdf, 'ascii');
  const url = 'https://media.organessonium.local/pdf/00000000000000000000000000000001';
  const web = realpathSync(path.resolve(__dirname, '../../Organessonium/Organessonium/web'));
  // Use the browser's virtual resource mechanism with the local PDF, without a Discord connection.
  contents.session.protocol.unhandle('https');
  contents.session.protocol.handle('https', request => request.url === url
    ? new Response(request.method === 'HEAD' ? null : bytes, { headers: { 'Content-Type': 'application/pdf',
      'Content-Length': String(bytes.length), 'Content-Disposition': 'inline', 'Cache-Control': 'no-store' } })
    : openAsset(web, request.url, request.method));
  await contents.executeJavaScript(`closeSettings();
    window.__pdf={fileId:'pdf',threadId:'pdf',name:'teste.pdf',type:'file',path:'/',parentFolderId:'root'};
    window._onAppsLoaded([window.__pdf]);window.bridge.requestPreview=(id,name)=>window._onPreviewReady('pdf',name,
    JSON.stringify({threadId:id,directUrl:${JSON.stringify(url)}}),id); openPreview(window.__pdf);`);
  await waitFor(contents, `document.querySelector('.preview-pdf-frame')?.src===${JSON.stringify(url)}`);
  let capturedFrame = false;
  let captureError;
  for (let attempt = 0; attempt < 30; attempt++) {
    let pixels;
    try {
      pixels = (await contents.capturePage()).toBitmap();
      capturedFrame = true;
    } catch (error) {
      if (process.platform !== 'linux' || !String(error).includes('UnknownVizError')) throw error;
      captureError = error;
      await new Promise(resolve => setTimeout(resolve, 200));
      continue;
    }
    let painted = 0;
    for (let index = 0; index < pixels.length; index += 4) {
      const red = Math.max(pixels[index], pixels[index + 2]);
      const blue = Math.min(pixels[index], pixels[index + 2]);
      if (blue >= 145 && blue <= 160 && pixels[index + 1] >= 20 && pixels[index + 1] <= 34 && red >= 195 && red <= 213) painted++;
    }
    if (painted > 500) { await contents.executeJavaScript('closePreview()'); return; }
    await new Promise(resolve => setTimeout(resolve, 200));
  }
  if (!capturedFrame && captureError) {
    throw new Error('O compositor Linux não disponibilizou uma captura do PDF.', { cause: captureError });
  }
  throw new Error('O visualizador nativo do Electron não exibiu o PDF local.');
}

async function smoke() {
  const isolatedData = path.join(base, 'OrganessoniumData');
  const { browser, backend } = await start({ isolatedData, background: true });
  if (process.platform === 'win32') {
    const expectedProfile = path.join(isolatedData, 'WebView', 'Electron');
    assert.equal(app.getPath('userData'), expectedProfile);
    assert.equal(app.getPath('sessionData'), expectedProfile);
    assert.ok(browser.webContents.session.storagePath?.startsWith(expectedProfile + path.sep));
  }
  const contents = browser.webContents;
  if (contents.isLoading()) await once(contents, 'did-finish-load');
  await waitFor(contents, `window.__organessoniumSettings?.dataPath && document.querySelector('#inp-token')`);
  const setup = await contents.executeJavaScript(`({
    platform: window.organessoniumHost.platform,
    isolation: typeof require === 'undefined' && typeof process === 'undefined',
    hasSettings: JSON.parse(window.bridge.getSettings()).botTokenConfigured === false &&
      !Object.hasOwn(JSON.parse(window.bridge.getSettings()), 'botToken'),
    doc: document.querySelector('#setup-token-step').classList.contains('hidden') === false
  })`);
  assert.deepEqual(setup, { platform: process.platform, isolation: true, hasSettings: true, doc: true });
  assert.match(pages[0], /\/splash\.html$/);
  assert.match(pages[1], /\/setup\.html$/);
  if (process.env.ORGANESSONIUM_TEST_BACKEND_HOST) assert.equal(backend.spawnfile, process.execPath);
  assert.ok(existsSync(path.join(isolatedData, 'organessonium.db')));
  await contents.executeJavaScript(`document.querySelector('#inp-token').value = 'test'; document.querySelector('#setup-next').click();`);
  await waitFor(contents, `!document.querySelector('#setup-security-step').classList.contains('hidden')`);

  // Load the shared library layout without supplying credentials or reaching Discord.
  await browser.loadURL('https://organessonium.local/index.html');
  await waitFor(contents, `window.__organessoniumSettings?.dataPath && document.querySelector('#sidebar-settings')`);
  assert.equal(await contents.executeJavaScript(`!customElements.get('video-player') &&
    getComputedStyle(document.querySelector('.logo-omega')).maskImage.includes('brand-symbol.png') &&
    getComputedStyle(document.body).fontFamily.includes('Selawik')`), true);
  assert.equal(await contents.executeJavaScript(`document.fonts.load('14px Selawik').then(fonts => fonts.some(font => font.status === 'loaded'))`), true);
  await contents.executeJavaScript(`document.querySelector('#sidebar-settings').click()`);
  await waitFor(contents, `!document.querySelector('#settings-panel').classList.contains('hidden')`);
  if (process.platform !== 'darwin') {
    const setOverlay = browser.setTitleBarOverlay.bind(browser);
    const nextOverlay = () => new Promise(resolve => {
      browser.setTitleBarOverlay = options => {
        setOverlay(options);
        browser.setTitleBarOverlay = setOverlay;
        resolve(options);
      };
    });
    let changed = nextOverlay();
    await contents.executeJavaScript('window.bridge.setPreviewVisible(true);');
    const preview = await changed;
    assert.equal(preview.color, '#00000000');
    assert.equal(preview.symbolColor, '#e9e9e9');
    changed = nextOverlay();
    await contents.executeJavaScript('window.bridge.setPreviewVisible(false);');
    assert.equal((await changed).symbolColor, nativeTheme.shouldUseDarkColors ? '#e9e9e9' : '#191919');
  }
  if (process.platform === 'linux' && process.env.ORGANESSONIUM_REPORT_MEMORY === '1') {
    const metrics = app.getAppMetrics().map(({pid, type}) => ({ pid, type }));
    metrics.push({ pid: backend.pid, type: 'Backend' });
    const totals = {};
    for (const { pid, type } of metrics) {
      try {
        const smaps = readFileSync(`/proc/${pid}/smaps_rollup`, 'utf8');
        const pss = Number(/^Pss:\s+(\d+)\s+kB/m.exec(smaps)?.[1]);
        if (Number.isFinite(pss)) totals[type] = (totals[type] || 0) + pss;
      } catch { /* Sandboxed subprocesses can restrict access to smaps. */ }
    }
    console.log('MEMORIA_PSS_KIB', JSON.stringify(totals));
  }
  if (process.platform !== 'linux') {
    // The Linux smoke runner uses Xvfb without a window manager.
    const maximized = once(browser, 'maximize');
    app.emit('activate');
    if (!browser.isMaximized()) await maximized;
    assert.equal(browser.isVisible() && browser.isMaximized(), true);
  }
  // Wayland compositors only provide a capturable surface once the window
  // has been mapped. Under Xvfb this also exercises painting a visible window.
  if (process.platform === 'linux') {
    browser.show();
    await waitFor(contents, 'document.visibilityState === "visible"');
  }
  // Exercise the real information dialog in the shared renderer with isolated
  // bridge responses. The portable C# regression separately exercises the actual HTTP workers.
  await contents.executeJavaScript(`closeSettings();
    window.__integrityCalls=[];window.__oldIntegrityVerify=window.bridge.verifyFileIntegrity;
    window.__oldIntegrityCancel=window.bridge.cancelFileIntegrity;
    window.bridge.verifyFileIntegrity=(...args)=>window.__integrityCalls.push(['verify',...args]);
    window.bridge.cancelFileIntegrity=id=>window.__integrityCalls.push(['cancel',id]);
    window.__integrityFile={metadataMessageId:'fixture',fileId:'fixture',threadId:'fixture',name:'Teste.bin',type:'file',path:'/',sizeBytes:7};
    openFileDetails(window.__integrityFile,false);
    window._onFileInformation(fileDetailsRequest,{entry:window.__integrityFile,integrityIdentity:'a'.repeat(64),chunkCount:2,storageBytes:147});`);
  assert.equal(await contents.executeJavaScript(`document.querySelector('#file-integrity-action').textContent===t('verifyIntegrity')`),true);
  await contents.executeJavaScript(`document.querySelector('#file-integrity-action').click();
    window.__integrityId=fileIntegrityRequest;
    window._onFileIntegrityProgress(fileIntegrityRequest,{percent:50,downloadedBytes:4,totalBytes:7,verifiedChunks:1,totalChunks:2,bytesPerSecond:50,waiting:false});`);
  assert.equal(await contents.executeJavaScript(`window.__integrityCalls[0][0]==='verify' && window.__integrityCalls[0][1]==='fixture' &&
    document.querySelector('#file-integrity-progress').value===50 && document.querySelector('#file-integrity-status').textContent.includes('1/2')`),true);
  await contents.executeJavaScript(`document.querySelector('#file-integrity-action').click();
    window._onFileIntegrityResult(fileIntegrityRequest,{status:'cancelled'});`);
  assert.equal(await contents.executeJavaScript(`window.__integrityCalls[1][0]==='cancel' && window.__integrityCalls[1][1]===window.__integrityId &&
    document.querySelector('#file-integrity-status').textContent===t('integrityCancelled')`),true);
  await contents.executeJavaScript(`document.querySelector('#file-integrity-action').click();
    window._onFileIntegrityResult(window.__integrityId,{status:'failed'});
    window._onFileIntegrityResult(fileIntegrityRequest,{status:'checksums',sha256:'a'.repeat(64)});`);
  assert.equal(await contents.executeJavaScript(`document.querySelector('#file-integrity-progress').value===100 &&
    document.querySelector('#file-integrity-status').dataset.result==='success' &&
    document.querySelector('#file-integrity-digest').textContent.includes('a'.repeat(64))`),true);
  await contents.executeJavaScript(`document.querySelector('#file-integrity-action').click();
    window._onFileIntegrityResult(fileIntegrityRequest,{status:'checksum',chunk:2});`);
  assert.equal(await contents.executeJavaScript(`document.querySelector('#file-integrity-status').textContent.includes('2:') &&
    document.querySelector('#file-integrity-status').textContent.includes(t('integrityChecksum'))`),true);
  await contents.executeJavaScript(`document.querySelector('#file-integrity-action').click();closeFileDetails();
    window.bridge.verifyFileIntegrity=window.__oldIntegrityVerify;window.bridge.cancelFileIntegrity=window.__oldIntegrityCancel; void 0;`);
  assert.equal(await contents.executeJavaScript(`window.__integrityCalls.at(-1)[0]==='cancel' && !fileIntegrityRequest`),true);
  console.log('OK: botão de integridade, progresso, cancelamento e resultado no diálogo de informações.');
  await verifyNativePdf(browser);
  const childClosed = once(backend, 'close');
  browser.close();
  const [status] = await childClosed;
  assert.equal(status, 0);
  clearTimeout(timer);
  console.log('OK: configuração, navegação, interface compartilhada, SQLite e encerramento Electron.');
}

smoke().catch(error => { console.error(error); process.exitCode = 1; app.exit(1); });
app.on('quit', () => {
  clearTimeout(timer);
  try { rmSync(base, { recursive: true, force: true }); } catch { /* The browser profile can still have open handles on Windows. */ }
});
