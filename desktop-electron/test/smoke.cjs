const assert = require('node:assert/strict');
const { mkdtempSync, mkdirSync, existsSync, rmSync } = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { once } = require('node:events');
const { app, nativeTheme } = require('electron');
const { start } = require('../main.cjs');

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
  assert.ok(existsSync(path.join(isolatedData, 'organessonium.db')));
  await contents.executeJavaScript(`document.querySelector('#inp-token').value = 'test'; document.querySelector('#setup-next').click();`);
  await waitFor(contents, `!document.querySelector('#setup-security-step').classList.contains('hidden')`);

  // Load the shared library layout without supplying credentials or reaching Discord.
  await browser.loadURL('https://organessonium.local/index.html');
  await waitFor(contents, `window.__organessoniumSettings?.dataPath && document.querySelector('#sidebar-settings')`);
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
    const cssBackground = await contents.executeJavaScript('getComputedStyle(document.querySelector(".preview-topbar")).backgroundColor');
    const rgb = preview.color.slice(1).match(/../g).map(value => Number.parseInt(value, 16));
    assert.equal(cssBackground, `rgb(${rgb.join(', ')})`);
    changed = nextOverlay();
    await contents.executeJavaScript('window.bridge.setPreviewVisible(false);');
    assert.equal((await changed).color, nativeTheme.shouldUseDarkColors ? '#101010' : '#f6f6f6');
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
