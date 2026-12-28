import { spawnSync } from 'node:child_process';
import { copyFileSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { build, Platform, Arch } from 'electron-builder';

const project = import.meta.dirname;
const root = path.resolve(project, '..');
const targets = { win32: [Platform.WINDOWS, 'win', 'nsis'], linux: [Platform.LINUX, 'linux', 'AppImage', 'deb', 'rpm', 'pacman', 'tar.gz'],
  darwin: [Platform.MAC, 'osx', 'dmg'] };
const [platform, identifier, ...formats] = targets[process.platform] ?? [];
if (!platform || !['arm64', 'x64'].includes(process.arch)) throw new Error('Sistema ou arquitetura sem pacote Electron.');
const rid = `${identifier}-${process.arch}`;
const settings = readFileSync(path.join(root, 'Version.props'), 'utf8');
const version = /<OrganessoniumVersion>(\d+\.\d+\.\d+)<\/OrganessoniumVersion>/.exec(settings)?.[1];
const buildNumber = /<OrganessoniumBuild>(\d+)<\/OrganessoniumBuild>/.exec(settings)?.[1];
if (!version || !buildNumber) throw new Error('Versão ausente em Version.props.');

const work = path.join(root, 'artifacts', 'electron', rid);
// Keep each build's output separate so a previous installer cannot enter a new artifact.
const output = path.join(work, `${version}-build.${buildNumber}`);
const backend = path.join(output, 'backend');
mkdirSync(backend, { recursive: true });
const dotnet = process.env.ORGANESSONIUM_DOTNET || 'dotnet';
const publish = spawnSync(dotnet, ['publish', 'Organessonium/Organessonium.ElectronBackend', '-c', 'Release', '-r', rid,
  '--self-contained', 'true', '-o', backend], { cwd: root, stdio: 'inherit' });
if (publish.status !== 0) throw publish.error ?? new Error(`dotnet publish falhou (${publish.status}).`);

if (process.platform === 'win32') {
  const host = path.join(project, 'windows-backend');
  const gyp = path.join(project, 'node_modules', 'node-gyp', 'bin', 'node-gyp.js');
  const native = spawnSync(process.execPath, [gyp, 'rebuild'], { cwd: host, stdio: 'inherit' });
  if (native.status !== 0) throw native.error ?? new Error(`Compilação do host .NET falhou (${native.status}).`);
  const addon = path.join(backend, 'backend_host.node');
  copyFileSync(path.join(host, 'build', 'Release', 'backend_host.node'), addon);
  copyFileSync(path.join(host, 'run.cjs'), path.join(backend, 'run.cjs'));
}

const directoryOnly = process.argv.includes('--dir');
const artifactBase = `Organessonium-Electron-${version}-build.${buildNumber}-${rid}`;
const config = {
  appId: 'com.matehfields.organessonium.electron', productName: 'Organessônium', executableName: 'organessonium',
  buildVersion: `${version}.${buildNumber}`, extraMetadata: { version },
  artifactName: `${artifactBase}.\${ext}`,
  directories: { output: path.join(output, 'dist') },
  npmRebuild: false,
  files: ['main.cjs', 'preload.cjs', 'native.cjs', 'protocol.cjs', 'package.json'],
  extraResources: [
    { from: backend, to: 'backend', filter: ['**/*', '!*.pdb'] },
    { from: path.join(root, 'Organessonium/Organessonium/web'), to: 'web' },
    { from: 'icon.png', to: 'icon.png' }
  ],
  win: { icon: 'icon.png' },
  nsis: { oneClick: false, allowToChangeInstallationDirectory: true, runAfterFinish: true,
    createDesktopShortcut: false, createStartMenuShortcut: false,
    include: path.join(project, 'installer.nsh'), shortcutName: 'Organessônium',
    artifactName: `${artifactBase}-setup.\${ext}` },
  linux: { icon: 'icon.png', syncDesktopName: true, category: 'Utility', synopsis: 'Biblioteca de arquivos do Organessônium',
    maintainer: 'Organessônium Desktop <noreply@github.com>' },
  deb: { fpm: ['--conflicts', 'organessonium-electron', '--replaces', 'organessonium-electron'],
    depends: ['libgtk-3-0', 'libnotify4', 'libnss3', 'libxss1', 'libxtst6', 'xdg-utils', 'libatspi2.0-0',
    'libuuid1', 'libsecret-1-0', 'ffmpeg', 'p7zip-full'] },
  rpm: { depends: ['(gtk3 or libgtk-3-0)', '(libnotify or libnotify4)', '(nss or mozilla-nss)',
    '(libXScrnSaver or libXss1)', '(libXtst or libXtst6)', 'xdg-utils', 'at-spi2-core',
    '(libuuid or libuuid1)', '(libsecret or libsecret-1-0)'] },
  pacman: { artifactName: `${artifactBase}.pkg.tar.xz`, compression: 'xz',
    depends: ['gtk3', 'nss', 'libxss', 'libxtst', 'xdg-utils', 'at-spi2-core', 'libnotify', 'libsecret',
      'util-linux-libs', 'alsa-lib', 'ffmpeg', '7zip'] },
  mac: { icon: 'icon.png', category: 'public.app-category.productivity', identity: '-', hardenedRuntime: false, notarize: false }
};

const artifacts = await build({ projectDir: project, config, publish: 'never',
  targets: platform.createTarget(directoryOnly ? ['dir'] : formats, Arch[process.arch]) });
if (!directoryOnly) {
  const suffixes = process.platform === 'linux' ? ['.AppImage', '.deb', '.rpm', '.pkg.tar.xz', '.tar.gz'] :
    process.platform === 'win32' ? ['-setup.exe'] : ['.dmg'];
  const names = new Set(artifacts.map(file => path.basename(file)));
  for (const suffix of suffixes) {
    if (!names.has(artifactBase + suffix)) throw new Error(`Pacote ausente: ${artifactBase}${suffix}`);
  }
}
writeFileSync(path.join(output, 'version.txt'), `${version}+build.${buildNumber}\n`);
