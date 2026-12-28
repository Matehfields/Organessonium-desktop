const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const test = require('node:test');
const { isAppPage, isPdfUrl, openAsset, isFrameBlob } = require('../protocol.cjs');
const { filtersFromWindows, startupCommand, registerAppImageLauncher } = require('../native.cjs');
const { desktopName } = require('../package.json');

test('the local protocol serves shared assets and blocks unrelated paths', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'organessonium-web-'));
  try {
    const root = await fs.realpath(directory);
    await fs.writeFile(path.join(root, 'app.js'), 'window.started=true;');
    const result = await openAsset(root, 'https://organessonium.local/app.js', 'GET');
    assert.equal(result.status, 200);
    assert.match(result.headers.get('Content-Type'), /^text\/javascript/);
    assert.equal(await result.text(), 'window.started=true;');
    for (const url of ['/a%2f..%2fapp.js', '/a%5c..%5capp.js', '/.hidden.js', '/device:secret.js'])
      assert.equal((await openAsset(root, 'https://organessonium.local' + url, 'GET')).status, 404);
    assert.equal((await openAsset(root, 'https://media.organessonium.local/app.js', 'GET')).status, 404);
    assert.equal((await openAsset(root, 'https://organessonium.local/app.js', 'POST')).status, 404);
  } finally { await fs.rm(directory, { recursive: true, force: true }); }
});

test('messages and saved frames belong to the application origin', () => {
  assert.equal(isAppPage('https://organessonium.local/setup.html'), true);
  for (const url of ['https://organessonium.local:8888/index.html', 'https://organessonium.local@app.invalid/index.html',
    'https://spoof@organessonium.local/index.html', 'https://organessonium.local/app.js']) assert.equal(isAppPage(url), false);
  const id = 'a6fab67d-630b-46e7-a5c1-401c6c7d9051';
  assert.equal(isFrameBlob(`blob:https://organessonium.local/${id}`), true);
  assert.equal(isFrameBlob(`blob:https://evil.invalid/${id}`), false);
  const pdf = `https://media.organessonium.local/pdf/${id.replaceAll('-', '')}`;
  assert.equal(isPdfUrl(pdf), true);
  for (const url of [pdf.replace('/pdf/', '/preview/'), pdf + '?query=1', pdf.replace('https:', 'http:'),
    pdf.replace('media.organessonium.local', 'spoof@media.organessonium.local')]) assert.equal(isPdfUrl(url), false);
});

test('native filters preserve allowed extensions and Linux launch paths keep spaces', () => {
  assert.deepEqual(filtersFromWindows('Imagem|*.jpg;*.png|Todos|*.*'), [
    { name: 'Imagem', extensions: ['jpg', 'png'] }, { name: 'Todos', extensions: ['*'] }
  ]);
  assert.deepEqual(filtersFromWindows('Chaves|*.orgkey;*.organessonium-key;*.organessonium-ke'), [
    { name: 'Chaves', extensions: ['orgkey', 'organessonium-key', 'organessonium-ke'] }
  ]);
  if (process.platform !== 'win32') {
    assert.equal(startupCommand('/home/user/Organessônium 20%.AppImage'), '"/home/user/Organessônium 20%%.AppImage" --background');
    assert.throws(() => startupCommand('/home/user/new\nentry'));
  }
});

test('the AppImage launcher publishes the window identity and icon without overwriting a custom entry', async () => {
  const root = await fs.mkdtemp(path.join(os.tmpdir(), 'organessonium-launcher-'));
  const savedData = process.env.XDG_DATA_HOME;
  const savedSystem = process.env.XDG_DATA_DIRS;
  process.env.XDG_DATA_HOME = root;
  process.env.XDG_DATA_DIRS = path.join(root, 'system');
  try {
    const icon = path.join(root, 'icon.png');
    const executable = path.join(root, 'Organessonium portable.AppImage');
    await fs.writeFile(icon, 'icon');
    await registerAppImageLauncher(desktopName, icon, executable, root);
    const launcher = path.join(root, 'applications', desktopName);
    const text = await fs.readFile(launcher, 'utf8');
    assert.ok(text.includes(`StartupWMClass=${desktopName.replace(/\.desktop$/, '')}\n`));
    assert.match(text, /Name=Organessônium\nExec="[^\n]+Organessonium portable\.AppImage" %U\n/);
    const copied = /^Icon=(.*)$/m.exec(text)?.[1].replace(/\\\\/g, '\\');
    assert.equal(await fs.readFile(copied, 'utf8'), 'icon');
    await fs.writeFile(launcher, '[Desktop Entry]\nName=Meu atalho\n');
    await registerAppImageLauncher(desktopName, icon, executable, root);
    assert.match(await fs.readFile(launcher, 'utf8'), /Meu atalho/);
  } finally {
    if (savedData === undefined) delete process.env.XDG_DATA_HOME; else process.env.XDG_DATA_HOME = savedData;
    if (savedSystem === undefined) delete process.env.XDG_DATA_DIRS; else process.env.XDG_DATA_DIRS = savedSystem;
    await fs.rm(root, { recursive: true, force: true });
  }
});
