const { spawn } = require('node:child_process');
const { mkdirSync, readFileSync } = require('node:fs');
const fs = require('node:fs/promises');
const path = require('node:path');
const readline = require('node:readline');
const { fileURLToPath } = require('node:url');
const { app, BrowserWindow, clipboard, dialog, ipcMain, Menu, nativeImage, nativeTheme, net, Notification, session,
  shell, systemPreferences, Tray } = require('electron');
const { origin, mediaOrigin, isAppPage, isPdfUrl, openAsset, proxyMedia } = require('./protocol.cjs');
const { dataKey, nativeActions, registerAppImageLauncher } = require('./native.cjs');
const { desktopName } = require('./package.json');

const product = 'Organessônium';
const splashUrl = `${origin}/splash.html`;
const backendName = 'Organessonium.ElectronBackend' + (process.platform === 'win32' ? '.exe' : '');
const source = path.resolve(__dirname, '../Organessonium/Organessonium');
const defaultBackend = path.resolve(__dirname, '../Organessonium/Organessonium.ElectronBackend/bin/Release/net10.0', backendName);
const maximumMessageBytes = 32 * 1024 * 1024;

function clipboardFilePaths() {
  for (const format of ['text/uri-list', 'x-special/gnome-copied-files', 'public.file-url']) {
    const data = clipboard.readBuffer(format);
    if (!data.length || data.length > 4 * 1024 * 1024) continue;
    const paths = new Set();
    for (const line of data.toString('utf8').replace(/\0+$/g, '').split(/\r?\n/)) {
      if (!line.startsWith('file:')) continue;
      try {
        const local = fileURLToPath(line);
        if (!path.isAbsolute(local)) continue;
        paths.add(local);
      } catch { /* An unsupported or malformed file URL is ignored. */ }
    }
    if (paths.size > 0 && paths.size <= 10000) return [...paths];
  }
  return [];
}

async function start({ isolatedData, background = process.argv.includes('--background') } = {}) {
  app.setName(product);
  app.setAppUserModelId('com.matehfields.organessonium.electron');
  if (process.platform === 'linux') app.setDesktopName(desktopName);
  const previousProfile = app.getPath('userData');
  let profile = previousProfile;
  if (process.platform === 'win32') {
    const dataDirectory = isolatedData || path.join(app.getPath('appData'), 'OrganessoniumData');
    profile = path.join(dataDirectory, 'WebView', 'Electron');
    mkdirSync(profile, { recursive: true });
    app.setPath('userData', profile);
    app.setPath('sessionData', profile);
  }
  const preferencesPath = path.join(profile, 'window-preferences.json');
  const preferenceSources = [preferencesPath];
  if (!isolatedData && profile !== previousProfile)
    preferenceSources.push(path.join(previousProfile, 'window-preferences.json'));
  for (const source of preferenceSources) {
    try {
      const { hardwareAcceleration } = JSON.parse(readFileSync(source, 'utf8'));
      if (typeof hardwareAcceleration !== 'boolean') continue;
      if (!hardwareAcceleration) app.disableHardwareAcceleration();
      break;
    } catch { /* Try the remaining preference source, if available. */ }
  }
  if (!app.requestSingleInstanceLock()) { app.quit(); return null; }

  await app.whenReady();
  const key = await dataKey(profile);
  const root = await fs.realpath(app.isPackaged ? path.join(process.resourcesPath, 'web') : path.join(source, 'web'));
  const icon = app.isPackaged ? path.join(process.resourcesPath, 'icon.png') : path.join(__dirname, 'icon.png');
  if (process.platform === 'linux' && app.isPackaged && process.env.APPIMAGE)
    await registerAppImageLauncher(desktopName, icon, process.env.APPIMAGE, app.getPath('home')).catch(() => {});
  const binary = app.isPackaged ? path.join(process.resourcesPath, 'backend', backendName) :
    process.env.ORGANESSONIUM_ELECTRON_BACKEND || defaultBackend;
  const windowsHost = process.platform === 'win32' && (app.isPackaged
    ? { script: path.join(process.resourcesPath, 'backend', 'run.cjs'), addon: path.join(process.resourcesPath, 'backend', 'backend_host.node') }
    : process.env.ORGANESSONIUM_TEST_BACKEND_HOST && { script: path.join(__dirname, 'windows-backend', 'run.cjs'),
      addon: process.env.ORGANESSONIUM_TEST_BACKEND_HOST });
  const pipes = { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] };
  const backend = windowsHost
    ? spawn(process.execPath, [windowsHost.script, binary, windowsHost.addon], {
        ...pipes, env: { ...process.env, ELECTRON_RUN_AS_NODE: '1' }
      })
    : spawn(binary, [], pipes);
  if (isolatedData) backend.stderr.pipe(process.stderr);
  else backend.stderr.resume(); // Production diagnostics are written by the backend without pipe payloads.
  backend.stdin.on('error', () => { /* An exited backend may close the pipe before the exit callback. */ });
  const send = message => {
    if (backend.stdin.writable) backend.stdin.write(JSON.stringify(message) + '\n');
  };
  const lines = readline.createInterface({ input: backend.stdout, crlfDelay: Infinity });
  const browserSession = session.fromPartition('persist:organessonium');
  let browser, tray, handlers, endpoint, exiting, secondary, readyPage;
  let previewVisible = false;
  let opening = !background;
  let trayState = { status: 'Tudo sincronizado', paused: false };
  let lastPrefs, preferenceSave = Promise.resolve();
  const notifications = new Map();
  let resolveBoot, rejectBoot;
  const boot = new Promise((resolve, reject) => { resolveBoot = resolve; rejectBoot = reject; });

  const updateSettings = settings => {
    nativeTheme.themeSource = ['light', 'dark'].includes(settings.theme) ? settings.theme : 'system';
    const hardwareAcceleration = settings.hardwareAcceleration !== false;
    if (hardwareAcceleration !== lastPrefs) {
      lastPrefs = hardwareAcceleration;
      preferenceSave = preferenceSave.then(async () => {
        const temporary = preferencesPath + '.tmp';
        await fs.writeFile(temporary, JSON.stringify({ hardwareAcceleration }), { mode: 0o600 });
        await fs.rename(temporary, preferencesPath);
      }).catch(() => { /* This setting will be applied again at the next successful startup. */ });
    }
  };

  const system = kind => {
    let accent = null;
    if (process.platform !== 'linux') {
      const value = systemPreferences.getAccentColor();
      if (/^[\da-f]{8}$/i.test(value)) accent = '#' + value.slice(0, 6);
    }
    return { kind, accent, theme: nativeTheme.shouldUseDarkColors ? 'dark' : 'light' };
  };

  function emit(payload) {
    if (browser && !browser.isDestroyed() && readyPage && isAppPage(browser.webContents.getURL()))
      browser.webContents.send('organessonium:event', payload);
  }

  function navigate(page) {
    if (!['index.html', 'setup.html', 'splash.html'].includes(page) || !browser || browser.isDestroyed()) return;
    readyPage = false;
    void browser.loadURL(`${origin}/${page}`).catch(error => {
      if (error.code !== 'ERR_ABORTED' && !exiting) dialog.showErrorBox(product, 'Não foi possível carregar a interface.');
    });
  }

  let firstShow = true;
  function show() {
    opening = true;
    if (!browser || browser.isDestroyed()) return;
    if (browser.isMinimized()) browser.restore();
    if (firstShow) {
      firstShow = false;
      browser.maximize();
    }
    browser.show();
    browser.focus();
    if (process.platform === 'darwin') app.dock?.show().catch(() => {});
    tray?.destroy();
    tray = null;
    if (endpoint && (readyPage || browser.webContents.getURL() === splashUrl)) send({ kind: 'activate' });
  }

  function requestClose(exit) {
    if (!exiting) send({ kind: 'close', exit });
  }

  function updateTray() {
    if (!tray) return;
    tray.setToolTip(`${product}: ${trayState.status}`);
    tray.setContextMenu(Menu.buildFromTemplate([
      { label: 'Abrir Organessônium', click: show },
      { label: 'Sincronizar agora', click: () => send({ kind: 'sync' }) },
      { label: trayState.paused ? 'Retomar sincronização' : 'Pausar sincronização',
        checked: trayState.paused, type: 'checkbox', click: item => send({ kind: 'pauseSync', paused: item.checked }) },
      { type: 'separator' }, { label: 'Sair', click: () => requestClose(true) }
    ]));
  }

  function hide() {
    opening = false;
    browser?.hide();
    if (process.platform === 'darwin') app.dock?.hide();
    if (!tray) {
      const image = nativeImage.createFromPath(icon).resize({ width: 20, height: 20 });
      tray = new Tray(image);
      tray.on('double-click', show);
    }
    updateTray();
  }

  function notify(message) {
    if (browser?.isVisible() || !Notification.isSupported()) return;
    const now = Date.now();
    if (now - (notifications.get(message) ?? 0) < 600000) return;
    if (notifications.size >= 128) notifications.clear();
    notifications.set(message, now);
    const notification = new Notification({ title: product, body: message, icon });
    notification.on('click', show);
    notification.show();
  }

  function authorize(event) {
    return readyPage && browser && !browser.isDestroyed() && event.sender === browser.webContents &&
      event.senderFrame === browser.webContents.mainFrame && isAppPage(event.senderFrame.url);
  }

  lines.on('line', async line => {
    try {
      const message = JSON.parse(line);
      switch (message.kind) {
        case 'boot': resolveBoot(message); return;
        case 'secondary': secondary = true; resolveBoot(null); return;
        case 'show': show(); return;
        case 'hide': hide(); return;
        case 'navigate': navigate(message.page); return;
        case 'previewVisibility': setPreviewVisible(message.visible); return;
        case 'tray': trayState = message; updateTray(); return;
        case 'notification': notify(message.message); return;
        case 'theme': nativeTheme.themeSource = ['dark', 'light'].includes(message.theme) ? message.theme : 'system'; return;
        case 'splash': emit(message); return;
        case 'settings': updateSettings(message.settings); emit(message); return;
        case 'native': {
          try {
            const value = await handlers(message.action, message.args);
            send({ kind: 'reply', id: message.id, ok: true, value });
          } catch (error) {
            send({ kind: 'reply', id: message.id, ok: false, error: error.message });
          }
          return;
        }
        default: emit(message);
      }
    } catch {
      if (!endpoint) rejectBoot(new Error('Resposta inválida do backend do Organessônium.'));
    }
  });
  backend.on('error', () => rejectBoot(new Error('Não foi possível iniciar o backend C# do Organessônium.')));
  backend.on('close', code => {
    rejectBoot(new Error(`Não foi possível inicializar os dados locais do Organessônium (${code ?? 'sinal'}).`));
    if (endpoint && code !== 0 && !secondary) dialog.showErrorBox(product, 'O backend do Organessônium foi encerrado.');
    exiting = true;
    app.quit();
  });
  app.on('second-instance', show);
  app.on('activate', show);
  app.on('before-quit', event => {
    if (!exiting && endpoint) { event.preventDefault(); requestClose(true); }
  });
  app.on('window-all-closed', () => {});
  send({ kind: 'init', key, downloads: app.getPath('downloads'), background, isolatedData,
    executable: app.isPackaged ? process.execPath : null });

  browserSession.protocol.handle('https', request => {
    const { origin: target } = new URL(request.url);
    if (target === origin) return openAsset(root, request.url, request.method);
    if (target === mediaOrigin) return endpoint ? proxyMedia(request, endpoint) : new Response(null, { status: 503 });
    return net.fetch(request, { bypassCustomProtocolHandlers: true });
  });
  const permit = (contents, permission, url, mainFrame) => contents === browser?.webContents && mainFrame === true &&
    isAppPage(url) && (permission === 'clipboard-sanitized-write' ||
      (permission === 'clipboard-read' && new URL(url).pathname === '/setup.html' && browser.isFocused()));
  browserSession.setPermissionRequestHandler((contents, permission, callback, details) =>
    callback(!!permit(contents, permission, details.requestingUrl, details.isMainFrame)));
  browserSession.setPermissionCheckHandler((contents, permission, _origin, details) =>
    !!permit(contents, permission, details.requestingUrl || details.embeddingOrigin, details.isMainFrame));

  const mac = process.platform === 'darwin';
  const overlay = () => ({ color: '#00000000',
    symbolColor: previewVisible || nativeTheme.shouldUseDarkColors ? '#e9e9e9' : '#191919', height: 48 });
  function updateOverlay() {
    if (!mac && browser && !browser.isDestroyed()) browser.setTitleBarOverlay(overlay());
  }
  function setPreviewVisible(visible) {
    if (previewVisible === visible) return;
    previewVisible = visible;
    updateOverlay();
  }
  browser = new BrowserWindow({ title: product, width: 1360, height: 900, minWidth: 760, minHeight: 540, show: false,
    icon, backgroundColor: nativeTheme.shouldUseDarkColors ? '#101010' : '#f8f8f8', titleBarStyle: 'hidden',
    ...(mac ? { trafficLightPosition: { x: 14, y: 18 } } : { titleBarOverlay: overlay() }), webPreferences: {
      preload: path.join(__dirname, 'preload.cjs'), session: browserSession, sandbox: true,
      contextIsolation: true, nodeIntegration: false, webviewTag: false, plugins: true, devTools: !app.isPackaged
    } });
  const contents = browser.webContents;
  handlers = nativeActions(browser, browserSession);
  browser.on('close', event => { if (!exiting) { event.preventDefault(); requestClose(false); } });
  browser.on('session-end', () => backend.stdin.end());
  contents.on('will-attach-webview', event => event.preventDefault());
  contents.on('will-frame-navigate', event => {
    if (event.isMainFrame && (isAppPage(event.url) || event.url === splashUrl)) return;
    if (!event.isMainFrame && isPdfUrl(event.url)) return;
    // Chromium's built-in viewer creates a private stream frame below its PDF extension.
    const pdfViewer = 'chrome-extension://mhjfbmdgcfjbbpaeojofohoefgiehjai/';
    const parent = event.frame?.parent;
    if (!event.isMainFrame && parent?.url === pdfViewer + 'index.html' && isPdfUrl(parent.parent?.url) &&
        event.url.startsWith(pdfViewer) && /^[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}$/i.test(event.url.slice(pdfViewer.length))) return;
    event.preventDefault();
    if (event.isMainFrame && /^https?:\/\//i.test(event.url) && !event.isSameDocument)
      void shell.openExternal(event.url).catch(() => {});
  });
  contents.on('did-start-navigation', event => {
    if (event.isMainFrame && !event.isSameDocument) {
      readyPage = false;
      setPreviewVisible(false);
    }
  });
  contents.setWindowOpenHandler(() => ({ action: 'deny' }));
  contents.on('did-finish-load', async () => {
    if (!isAppPage(contents.getURL())) return;
    await contents.insertCSS('html[data-integrated-titlebar="true"] #titlebar-drag-region, .electron-setup-titlebar { app-region: drag; }' +
      '.electron-setup-titlebar { position:fixed; inset:0 0 auto; height:48px; z-index:10; }');
    readyPage = true;
    emit({ kind: 'callback', functionName: '_onNativeTitleBarMetrics', args: [{ leftInset: mac ? 76 : 0, rightInset: mac ? 0 : 144, height: 48, enabled: true }] });
    send(system('page'));
    if (opening) send({ kind: 'activate' });
  });

  ipcMain.on('organessonium:message', (event, payload) => {
    if (!authorize(event) || !payload || typeof payload.method !== 'string' || !Array.isArray(payload.args)) return;
    if (payload.method === 'pasteLocalFiles' && process.platform !== 'win32') {
      const [requestId, destination] = payload.args;
      if (new URL(event.senderFrame.url).pathname !== '/index.html' || !browser.isFocused() ||
          typeof requestId !== 'string' || !/^[a-f0-9]{32}$/.test(requestId) ||
          typeof destination !== 'string' || destination.length > 32767) return;
      let paths = [];
      try { paths = clipboardFilePaths(); } catch { /* A browser File can still be pasted. */ }
      send({ kind: 'clipboardPaths', requestId, destination, paths });
      return;
    }
    if (Buffer.byteLength(JSON.stringify(payload)) <= maximumMessageBytes)
      send({ kind: 'message', source: event.senderFrame.url, payload });
  });
  ipcMain.on('organessonium:drop', (event, paths) => {
    if (authorize(event) && Array.isArray(paths) && paths.length <= 10000 &&
        paths.every(value => typeof value === 'string' && value.length <= 32767 && path.isAbsolute(value)))
      send({ kind: 'drop', paths });
  });

  nativeTheme.on('updated', () => {
    if (browser.isDestroyed()) return;
    updateOverlay();
    if (readyPage) send(system('preferences'));
  });
  if (process.platform === 'win32') systemPreferences.on('accent-color-changed', () => {
    if (readyPage) send(system('preferences'));
  });
  Menu.setApplicationMenu(mac ? Menu.buildFromTemplate([
    { role: 'appMenu' }, { role: 'editMenu' }, { role: 'windowMenu' }
  ]) : null);
  if (opening) browser.once('ready-to-show', show);
  else hide();
  navigate('splash.html');
  const timer = setTimeout(() => rejectBoot(new Error('O Organessônium demorou para abrir os dados locais.')), 45000);
  try { endpoint = await boot; }
  catch (error) { backend.stdin.end(); throw error; }
  finally { clearTimeout(timer); }
  if (!endpoint) return null;
  updateSettings(endpoint.settings);
  if (!endpoint.configured) navigate('setup.html');
  else if (opening) send({ kind: 'activate' });
  return { browser, backend };
}

if (require.main === module) {
  start().catch(error => {
    dialog.showErrorBox(product, error.message);
    app.exit(1);
  });
}

module.exports = { start };
