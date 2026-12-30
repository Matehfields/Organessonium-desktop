const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');

class Element {
    constructor() {
        this.children = [];
        this.parent = null;
        this.className = "";
        this.dataset = {};
        this.attributes = new Map();
        this.classList = { add() {}, remove() {}, toggle() {}, contains() { return false; } };
        this.style = { setProperty() {} };
    }
    set innerHTML(value) { this.html = value; this.replaceChildren(); }
    get innerHTML() { return this.html || ''; }
    get firstElementChild() { return this.children[0] || null; }
    replaceChildren(...children) {
        for (const child of this.children) child.parent = null;
        this.children = [];
        for (const child of children) this.appendChild(child);
    }
    appendChild(child) { return this.insertBefore(child, null); }
    prepend(child) { this.insertBefore(child, this.firstElementChild); }
    insertBefore(child, reference) {
        if (child === reference) return child;
        child.remove();
        const index = reference === null ? this.children.length : this.children.indexOf(reference);
        if (index < 0) throw new Error('Reference is not a child');
        this.children.splice(index, 0, child);
        child.parent = this;
        return child;
    }
    remove() {
        if (!this.parent) return;
        this.parent.children.splice(this.parent.children.indexOf(this), 1);
        this.parent = null;
    }
    replaceWith(replacement) {
        if (!this.parent) return;
        this.parent.insertBefore(replacement, this);
        this.remove();
    }
    querySelector(selector) {
        if (selector.startsWith('.')) {
            const name = selector.slice(1);
            return this.children.find(child => child.className.split(' ').includes(name)) ||
                (this.innerHTML.includes(name) ? new Element() : null);
        }
        return new Element();
    }
    querySelectorAll() { return []; }
    addEventListener() {}
    toggleAttribute() {}
    getAttribute(name) { return this.attributes.get(name) ?? null; }
    setAttribute(name, value) { this.attributes.set(name, String(value)); }
    removeAttribute(name) { this.attributes.delete(name); }
}

test('favorites and devices stay out of Files while folder cards omit counts', () => {
    const elements = new Map();
    const document = {
        body: new Element(),
        getElementById(id) {
            if (!elements.has(id)) elements.set(id, new Element());
            return elements.get(id);
        },
        createElement() { return new Element(); },
        addEventListener() {},
        querySelectorAll() { return []; },
    };
    const bridgeCalls = [];
    const window = {
        bridge: {
            loadFavorites(force) { bridgeCalls.push(['favorites', force]); },
            loadSynchronizedDevices(force) { bridgeCalls.push(['devices', force]); },
            setCurrentPath() {},
        },
        matchMedia() { return { matches: false }; },
    };
    const context = vm.createContext({
        document, window, navigator: { language: 'pt-BR' },
        localStorage: { getItem() { return null; }, setItem() {} },
        setTimeout() { return 1; }, clearTimeout() {},
        console,
    });
    const source = fs.readFileSync(
        path.join(__dirname, '..', 'Organessonium', 'Organessonium', 'web', 'app.js'),
        'utf8',
    );
    vm.runInContext(source, context);
    context.syncSidebarSelection = () => {};
    context.animateWorkspaceContent = () => {};
    context.LibrarySearch = { clear() {} };
    vm.runInContext('icon = () => ""; activateWorkspaceTab = () => {}; scheduleCardPreviewSync = () => {}; scheduleVisibleFolderStatistics = () => {}; bindInternalItemDrag = () => {}; bindThumbnailPreview = () => {}', context);

    const folder = { type: 'folder', name: 'Fotos', path: '/', parentFolderId: 'root', folderId: 'photos' };
    const favorite = { type: 'file', name: 'favorite.jpg', path: '/Fotos', parentFolderId: 'photos', threadId: 'fav-thread', metadataMessageId: 'fav-meta' };
    const device = { type: 'folder', name: 'Telefone', path: '/@synchronized', parentFolderId: 'synchronized', folderId: 'phone' };
    context.rootItems = [folder];
    context.favoriteItems = [favorite];
    context.deviceItemsInput = [device];
    vm.runInContext('window._onAppsLoaded(rootItems)', context);
    const grid = elements.get('files-grid');
    assert.match(grid.children[0].children[0].innerHTML, /Fotos/);
    assert.doesNotMatch(grid.children[0].children[0].innerHTML, /folder-count/);

    vm.runInContext('showFavoritesWorkspace(); window._onSpecialItemsLoaded("favorites", favoriteItems)', context);
    assert.equal(bridgeCalls.filter(([view]) => view === 'favorites').length, 1);
    assert.match(grid.children[0].children[0].innerHTML, /favorite\.jpg/);
    assert.equal(vm.runInContext('allApps.length', context), 1);
    assert.equal(vm.runInContext('getSelectedApps().length', context), 0);
    assert.equal(vm.runInContext('selectedKeys.add(itemKey(favoriteItems[0])); getSelectedApps().length', context), 1);

    vm.runInContext('showFilesWorkspace()', context);
    assert.doesNotMatch(grid.children[0].children[0].innerHTML, /favorite\.jpg/);
    assert.doesNotMatch(grid.children[0].children[0].innerHTML, /folder-count/);

    vm.runInContext('showFavoritesWorkspace()', context);
    assert.equal(bridgeCalls.filter(([view]) => view === 'favorites').length, 1);
    assert.equal(vm.runInContext('specialItems.length', context), 1);
    assert.match(grid.children[0].children[0].innerHTML, /favorite\.jpg/);
    vm.runInContext('showFavoritesWorkspace(true)', context);
    assert.deepEqual(bridgeCalls.at(-1), ['favorites', true]);
    vm.runInContext('showDevicesWorkspace(); window._onSpecialItemsLoaded("devices", deviceItemsInput)', context);
    assert.match(grid.children[0].children[0].innerHTML, /Telefone/);
    vm.runInContext('showDevicesWorkspace()', context);
    assert.equal(bridgeCalls.filter(([view]) => view === 'devices').length, 1);
    assert.equal(vm.runInContext('allApps.length', context), 1);
    vm.runInContext('showFilesWorkspace()', context);
    assert.doesNotMatch(grid.children[0].children[0].innerHTML, /folder-count/);
});
