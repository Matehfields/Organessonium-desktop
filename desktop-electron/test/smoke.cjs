const assert = require('node:assert/strict');
const { mkdtempSync, mkdirSync, existsSync, rmSync, readFileSync } = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { once } = require('node:events');
const { app, nativeTheme } = require('electron');
const { start } = require('../main.cjs');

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
