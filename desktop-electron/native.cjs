const fs = require('node:fs/promises');
const path = require('node:path');
const { randomBytes } = require('node:crypto');
const { isFrameBlob, isAppPage, isPdfUrl } = require('./protocol.cjs');

async function dataKey(profile) {
  if (process.platform === 'win32') return null;
  const { safeStorage } = require('electron');
  if (!safeStorage.isEncryptionAvailable() || (process.platform === 'linux' &&
      !['gnome_libsecret', 'kwallet', 'kwallet5', 'kwallet6'].includes(safeStorage.getSelectedStorageBackend())))
    throw new Error('Desbloqueie o chaveiro do sistema (Secret Service ou KWallet) para abrir o Organessônium.');
  const file = path.join(profile, 'local-key');
  try { return safeStorage.decryptString(await fs.readFile(file)); }
  catch (error) {
    if (error.code !== 'ENOENT') throw new Error('Não foi possível desbloquear a chave local do Organessônium.');
    const bytes = randomBytes(32);
    try {
      const key = bytes.toString('base64');
      await fs.mkdir(profile, { recursive: true, mode: 0o700 });
      await fs.writeFile(file, safeStorage.encryptString(key), { mode: 0o600, flag: 'wx' });
      return key;
    } finally { bytes.fill(0); }
  }
}

function filtersFromWindows(filter) {
  const fields = (filter || '').split('|');
  const result = [];
  for (let index = 0; index + 1 < fields.length; index += 2) {
    const extensions = fields[index + 1].split(';').map(part => part.trim().replace(/^\*\./, ''))
      .filter(part => /^[\w-]+$/.test(part) || part === '*');
    if (extensions.length) result.push({ name: fields[index], extensions });
  }
  return result;
}

function desktopExecutable(executable) {
  // Desktop Entry string escaping is applied before Exec argument parsing.
  if (!path.isAbsolute(executable) || /[\r\n\0]/.test(executable)) throw new Error('Caminho de instalação inválido.');
  const argument = executable.replace(/[%]/g, '%%').replace(/["`$\\]/g, '\\$&').replace(/\\/g, '\\\\');
  return `"${argument}"`;
}

function startupCommand(executable) { return `${desktopExecutable(executable)} --background`; }

async function registerAppImageLauncher(desktopName, icon, executable, home) {
  const command = desktopExecutable(executable);
  const xdg = process.env.XDG_DATA_HOME;
  const data = xdg && path.isAbsolute(xdg) ? xdg : path.join(home, '.local', 'share');
  if (/[\r\n\0]/.test(data)) return;
  const applications = path.join(data, 'applications');
  const launcher = path.join(applications, desktopName);
  const marker = 'X-Organessonium-AppImage=true';
  let existing;
  try { existing = await fs.readFile(launcher, 'utf8'); }
  catch (error) { if (error.code !== 'ENOENT') throw error; }
  if (existing && !existing.split('\n').includes(marker)) return;

  const systemPaths = (process.env.XDG_DATA_DIRS || '/usr/local/share:/usr/share').split(':');
  for (const folder of systemPaths.filter(value => path.isAbsolute(value))) {
    try { await fs.access(path.join(folder, 'applications', desktopName)); return; }
    catch (error) { if (error.code !== 'ENOENT') throw error; }
  }
  const iconPath = path.join(applications, `${desktopName.slice(0, -8)}-appimage.png`);
  const wmClass = desktopName.slice(0, -8);
  const entry = `[Desktop Entry]\nType=Application\nName=Organessônium\nExec=${command} %U\n` +
    `Icon=${iconPath.replace(/\\/g, '\\\\')}\nStartupWMClass=${wmClass}\nTerminal=false\nCategories=Utility;\n${marker}\n`;
  if (existing === entry) {
    try { await fs.access(iconPath); return; }
    catch (error) { if (error.code !== 'ENOENT') throw error; }
  }
  await fs.mkdir(applications, { recursive: true });
  await fs.copyFile(icon, iconPath + '.tmp');
  await fs.rename(iconPath + '.tmp', iconPath);
  await fs.writeFile(launcher + '.tmp', entry, { mode: 0o644 });
  await fs.rename(launcher + '.tmp', launcher);
}

async function configureStartup(enabled) {
  const { app } = require('electron');
  if (!app.isPackaged) throw new Error('Instale o aplicativo para configurar a inicialização automática.');
  if (process.platform === 'darwin') {
    const label = 'com.matehfields.organessonium.electron';
    const folder = path.join(app.getPath('home'), 'Library', 'LaunchAgents');
    const file = path.join(folder, `${label}.plist`);
    if (!enabled) { await fs.rm(file, { force: true }); return; }
    const binary = process.execPath.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
    const plist = `<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
  <key>Label</key><string>${label}</string>
  <key>ProgramArguments</key><array><string>${binary}</string><string>--background</string></array>
  <key>RunAtLoad</key><true/>
  <key>LimitLoadToSessionType</key><string>Aqua</string>
</dict></plist>
`;
    await fs.mkdir(folder, { recursive: true });
    await fs.writeFile(file + '.tmp', plist, { mode: 0o600 });
    await fs.rename(file + '.tmp', file);
    return;
  }
  const xdg = process.env.XDG_CONFIG_HOME;
  const folder = path.join(xdg && path.isAbsolute(xdg) ? xdg : path.join(app.getPath('home'), '.config'), 'autostart');
  const file = path.join(folder, 'organessonium-electron.desktop');
  if (!enabled) { await fs.rm(file, { force: true }); return; }
  const command = startupCommand(process.env.APPIMAGE || process.execPath);
  await fs.mkdir(folder, { recursive: true });
  await fs.writeFile(file, `[Desktop Entry]\nType=Application\nName=Organessônium\nExec=${command}\nTerminal=false\n`, { mode: 0o600 });
}

function nativeActions(window, browserSession) {
  const { dialog, shell } = require('electron');
  let frame;
  const contents = window.webContents;
  browserSession.on('will-download', (event, item, source) => {
    if (source === contents && isPdfUrl(item.getURL()) && item.getMimeType() === 'application/pdf') {
      item.setSaveDialogOptions({ defaultPath: 'Documento.pdf', filters: [{ name: 'PDF', extensions: ['pdf'] }] });
      return;
    }
    if (source !== contents || !frame || frame.expires < Date.now() || item.getURL() !== frame.url ||
        item.getMimeType() !== 'image/png') { event.preventDefault(); return; }
    frame = null;
    item.setSaveDialogOptions({ defaultPath: 'Quadro.png', filters: [{ name: 'Imagem PNG', extensions: ['png'] }] });
  });

  return async (action, args) => {
    switch (action) {
      case 'pick': {
        const filters = filtersFromWindows(args.filter);
        if (args.mode === 'Save') {
          const result = await dialog.showSaveDialog(window, { title: args.title, filters, defaultPath: args.fileName || undefined });
          return result.canceled ? [] : [result.filePath];
        }
        const properties = args.mode === 'Folder' ? ['openDirectory'] : ['openFile'];
        if (args.mode === 'Files') properties.push('multiSelections');
        const result = await dialog.showOpenDialog(window, { title: args.title, filters, properties });
        return result.filePaths;
      }
      case 'confirm': {
        const result = await dialog.showMessageBox(window, { type: 'warning', message: args.message, detail: args.detail,
          buttons: ['Cancelar', args.action], defaultId: 0, cancelId: 0, noLink: true });
        return result.response === 1;
      }
      case 'open': {
        if (args.external) {
          const url = new URL(args.target);
          if (!['https:', 'http:'].includes(url.protocol)) throw new Error('Link externo inválido.');
          await shell.openExternal(url.href);
        } else {
          if (!path.isAbsolute(args.target)) throw new Error('Caminho local inválido.');
          const error = await shell.openPath(args.target);
          if (error) throw new Error('Não foi possível abrir o arquivo ou a pasta.');
        }
        return null;
      }
      case 'clearBrowserData':
        frame = null;
        await Promise.all([browserSession.clearStorageData(), browserSession.clearCache(), browserSession.clearAuthCache()]);
        return null;
      case 'startup': await configureStartup(args.enabled); return null;
      case 'fullscreen': window.setFullScreen(args.enabled); return null;
      case 'authorizeFrame':
        if (!isAppPage(contents.getURL()) || !isFrameBlob(args.url)) return false;
        frame = { url: args.url, expires: Date.now() + 10000 };
        return true;
      default: throw new Error('Operação do sistema indisponível.');
    }
  };
}

module.exports = { dataKey, filtersFromWindows, startupCommand, nativeActions, registerAppImageLauncher };
