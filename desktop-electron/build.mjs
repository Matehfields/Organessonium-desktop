import { spawnSync } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { build, Platform, Arch } from 'electron-builder';

const project = import.meta.dirname;
const root = path.resolve(project, '..');
const targets = { win32: [Platform.WINDOWS, 'win', 'nsis'], linux: [Platform.LINUX, 'linux', 'AppImage', 'deb'],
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

const directoryOnly = process.argv.includes('--dir');
const config = {
  appId: 'com.matehfields.organessonium.electron', productName: 'Organessônium', executableName: 'Organessonium-Electron',
  buildVersion: `${version}.${buildNumber}`, extraMetadata: { version },
  artifactName: `Organessonium-Electron-${version}-build.${buildNumber}-${rid}.\${ext}`,
  directories: { output: path.join(output, 'dist') },
  npmRebuild: false,
  files: ['main.cjs', 'preload.cjs', 'native.cjs', 'protocol.cjs', 'package.json'],
  extraResources: [
    { from: backend, to: 'backend', filter: ['**/*', '!*.pdb'] },
    { from: path.join(root, 'Organessonium/Organessonium/web'), to: 'web' },
    { from: 'icon.png', to: 'icon.png' }
  ],
  win: { icon: 'icon.png' },
  nsis: { shortcutName: 'Organessônium Electron', artifactName: `Organessonium-Electron-${version}-build.${buildNumber}-${rid}-setup.\${ext}` },
  linux: { icon: 'icon.png', category: 'Utility', synopsis: 'Biblioteca de arquivos do Organessônium',
    maintainer: 'Organessônium Desktop <noreply@github.com>' },
  deb: { depends: ['libgtk-3-0', 'libnotify4', 'libnss3', 'libxss1', 'libxtst6', 'xdg-utils', 'libatspi2.0-0',
    'libuuid1', 'libsecret-1-0', 'ffmpeg', 'p7zip-full'] },
  mac: { icon: 'icon.png', category: 'public.app-category.productivity', identity: '-', hardenedRuntime: false, notarize: false }
};

const artifacts = await build({ projectDir: project, config, publish: 'never',
  targets: platform.createTarget(directoryOnly ? ['dir'] : formats, Arch[process.arch]) });
if (!directoryOnly && !artifacts.some(file => /\.(exe|dmg|AppImage|deb)$/.test(file)))
  throw new Error('Nenhum instalador foi gerado.');
writeFileSync(path.join(output, 'version.txt'), `${version}+build.${buildNumber}\n`);
