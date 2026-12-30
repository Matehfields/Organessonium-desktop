(function () {
    const electron = window.organessoniumHost;
    const send = (method, args) => {
        const payload = { method, args: Array.from(args || []) };
        if (electron) electron.post(payload);
        else window.chrome?.webview?.postMessage(payload);
    };

    let captionButtons;
    let captionDragRegions = [];
    function wireWindowsCaptionGestures() {
        let origin;
        const inCaption = event => {
            if (captionButtons.hidden || !event.isTrusted ||
                event.target.closest('button, input, select, textarea, a, [contenteditable]')) return false;
            const { clientX: x, clientY: y } = event;
            if (location.pathname === '/setup.html') {
                const bounds = captionButtons.getBoundingClientRect();
                return x >= 0 && x < bounds.left && y >= 0 && y < bounds.bottom;
            }
            return captionDragRegions.some(rect => x >= rect.x && y >= rect.y &&
                x < rect.x + rect.width && y < rect.y + rect.height);
        };
        const start = event => {
            origin = event.button === 0 && inCaption(event)
                ? { x: event.clientX, y: event.clientY, pointer: event.pointerId } : undefined;
        };
        const clear = () => { origin = undefined; };
        document.addEventListener('pointerdown', start);
        document.addEventListener('pointerup', clear);
        document.addEventListener('pointercancel', clear);
        window.addEventListener('blur', clear);
        document.addEventListener('pointermove', event => {
            if (!origin || origin.pointer !== event.pointerId || !event.isTrusted) return;
            if (!(event.buttons & 1)) { clear(); return; }
            if (Math.hypot(event.clientX - origin.x, event.clientY - origin.y) < 4) return;
            send('windowsCaptionCommand', ['drag', origin.x, origin.y]);
            clear();
        });
        document.addEventListener('dblclick', event => {
            if (event.button === 0 && inCaption(event))
                send('windowsCaptionCommand', ['maximize', event.clientX, event.clientY]);
        });
        document.addEventListener('contextmenu', event => {
            if (!inCaption(event)) return;
            event.preventDefault();
            send('windowsCaptionCommand', ['menu', event.clientX, event.clientY]);
        });
    }

    window._onWindowsCaptionButtons = (visible, maximized) => {
        if (visible && !captionButtons) {
            captionButtons = document.createElement('div');
            captionButtons.className = 'windows-caption-buttons';
            captionButtons.setAttribute('role', 'group');
            for (const command of ['minimize', 'maximize', 'close']) {
                const button = document.createElement('button');
                button.type = 'button';
                button.dataset.windowCommand = command;
                button.addEventListener('click', event => {
                    if (event.isTrusted) send('windowsCaptionCommand', [command]);
                });
                captionButtons.append(button);
            }
            document.body.append(captionButtons);
            wireWindowsCaptionGestures();
        }
        if (!captionButtons) return;
        captionButtons.hidden = !visible;
        const english = document.documentElement.lang.toLowerCase().startsWith('en');
        const labels = english
            ? ['Minimize', maximized ? 'Restore' : 'Maximize', 'Close']
            : ['Minimizar', maximized ? 'Restaurar' : 'Maximizar', 'Fechar'];
        const icons = ['\uE921', maximized ? '\uE923' : '\uE922', '\uE8BB'];
        captionButtons.setAttribute('aria-label', english ? 'Window controls' : 'Controles da janela');
        for (const [index, button] of Array.from(captionButtons.children).entries()) {
            button.textContent = icons[index];
            button.title = labels[index];
            button.setAttribute('aria-label', labels[index]);
        }
    };

    if (electron) {
        window.addEventListener('dragover', event => {
            if (!event.isTrusted || !event.dataTransfer?.types.includes('Files')) return;
            event.dataTransfer.dropEffect = 'copy';
            window._onDragOver?.();
        });
        window.addEventListener('dragleave', event => {
            if (event.isTrusted && !event.relatedTarget) window._onDragLeave?.();
        });
        window.addEventListener('drop', () => window._onDragLeave?.());
        if (location.pathname === '/setup.html') document.addEventListener('DOMContentLoaded', () => {
            const bar = document.createElement('div');
            bar.className = 'electron-setup-titlebar';
            bar.setAttribute('aria-hidden', 'true');
            document.body.prepend(bar);
        });
        electron.subscribe(message => {
            switch (message.kind) {
                case 'settings': window.__organessoniumSettings = message.settings; break;
                case 'preferences':
                    window.__organessoniumSystemPreferences = { theme: message.theme, accentColor: message.accentColor };
                    window._onSystemThemeChanged?.(message.theme);
                    window._onSystemAccentChanged?.(message.accentColor);
                    break;
                case 'ready': window.onBridgeReady?.(); window._onDiagnosticStatus?.(message.diagnostics); break;
                case 'thumbnail':
                    (window._thumbs ||= {})[message.threadId] = message.dataUrl;
                    window._onThumb?.(message.threadId);
                    break;
                case 'callback':
                    if (/^_[a-zA-Z\d]+$/.test(message.functionName) && Array.isArray(message.args) &&
                        typeof window[message.functionName] === 'function') window[message.functionName](...message.args);
                    break;
            }
        });
    }

    const updateSettingsCache = args => {
        const current = window.__organessoniumSettings || {};
        const currentProxy = current.proxy || {};
        const sentPassword = args[19];
        const passwordConfigured = sentPassword === null || sentPassword === undefined
            ? currentProxy.proxyPasswordConfigured === true
            : String(sentPassword).length > 0;
        window.__organessoniumSettings = {
            ...current,
            cardSize: args[0],
            downloadThreads: args[1],
            theme: args[2],
            downloadPath: args[3],
            previewEnabled: args[5],
            language: args[6],
            animationsEnabled: args[7],
            hardwareAcceleration: args[8],
            videoPreviewQuality: args[9] ?? current.videoPreviewQuality ?? 'original',
dataPath: args[10],
            uploadThreads: args[11],
            maxParallelUploads: args[12],
            previewThreads: args[20],
            videoPrefetchChunks: args[21],
            forceUploadParallelism: args[22] === true,
            accentColorMode: args[23] ?? current.accentColorMode,
            accentColor: args[24] ?? current.accentColor,
            generateVideoPreviews: args[25] ?? current.generateVideoPreviews ?? false,
            proxy: {
                proxyMode: args[13],
                proxyHost: args[14],
                proxyPort: args[15],
                proxyProtocol: args[16],
                proxyAuthenticationEnabled: args[17],
                proxyUsername: args[18],
                proxyPasswordConfigured: passwordConfigured
            }
        };
    };

    window.bridge = {
        connect: function () { send('connect', arguments); },
        logout: function () { send('logout', arguments); },
        openGuide: function () { send('openGuide', arguments); },
        loadApps: function () { send('loadApps', arguments); },
        searchLibrary: function () { send('searchLibrary', arguments); },
        loadFavorites: function () { send('loadFavorites', arguments); },
        loadSynchronizedDevices: function () { send('loadSynchronizedDevices', arguments); },
        loadSyncState: function () { send('loadSyncState', arguments); },
        discoverSyncFolders: function () { send('discoverSyncFolders', arguments); },
        chooseSyncFolder: function () { send('chooseSyncFolder', arguments); },
        openSyncFolder: function () { send('openSyncFolder', arguments); },
        addSyncFolder: function () { send('addSyncFolder', arguments); },
        updateSyncFolder: function () { send('updateSyncFolder', arguments); },
        removeSyncFolder: function () { send('removeSyncFolder', arguments); },
        syncNow: function () { send('syncNow', arguments); },
        pauseSync: function () { send('pauseSync', arguments); },
        resolveSyncConflict: function () { send('resolveSyncConflict', arguments); },
        setSyncPreferences: function () { send('setSyncPreferences', arguments); },
        setFavorite: function () { send('setFavorite', arguments); },
        refreshCurrentFolder: function () { send('refreshCurrentFolder', arguments); },
        refreshServerIndex: function () { send('refreshServerIndex', arguments); },
        runLibraryAudit: function () { send('runLibraryAudit', arguments); },
        loadVisibleThumbnails: function () { send('loadVisibleThumbnails', arguments); },
        loadVisibleFolderStatistics: function () { send('loadVisibleFolderStatistics', arguments); },
        requestPreview: function () { send('requestPreview', arguments); },
        requestVideoQuality: function () { send('requestVideoQuality', arguments); },
        closePreview: function () { send('closePreview', arguments); },
        videoPlayback: function () { send('videoPlayback', arguments); },
        videoPlayerStats: function () { send('videoPlayerStats', arguments); },
        saveVideoPreferences: function () { send('saveVideoPreferences', arguments); },
        prepareVideoFrameDownload: function () { send('prepareVideoFrameDownload', arguments); },
        openPreviewMedia: function () { send('openPreviewMedia', arguments); },
        setCurrentPath: function () { send('setCurrentPath', arguments); },
        setWorkspaceFileInput: function () { send('setWorkspaceFileInput', arguments); },
        pasteLocalFiles: function () { send('pasteLocalFiles', arguments); },
        pasteLibraryFiles: function () { send('pasteLibraryFiles', arguments); },
        beginClipboardFile: function () { send('beginClipboardFile', arguments); },
        appendClipboardFile: function () { send('appendClipboardFile', arguments); },
        finishClipboardFile: function () { send('finishClipboardFile', arguments); },
        cancelClipboardFile: function () { send('cancelClipboardFile', arguments); },
        resolveAppClose: function () { send('resolveAppClose', arguments); },
        createFolder: function () { send('createFolder', arguments); },
        moveItem: function () { send('moveItem', arguments); },
        moveItems: function () { send('moveItems', arguments); },
        updateFolderColor: function () { send('updateFolderColor', arguments); },
        renameItem: function () { send('renameItem', arguments); },
        requestFileInformation: function () { send('requestFileInformation', arguments); },
        verifyFileIntegrity: function () { send('verifyFileIntegrity', arguments); },
        cancelFileIntegrity: function () { send('cancelFileIntegrity', arguments); },
        copyFile: function () { send('copyFile', arguments); },
        downloadVersion: function () { send('downloadVersion', arguments); },
        startUpload: function () { send('startUpload', arguments); },
        startFolderUpload: function () { send('startFolderUpload', arguments); },
        startDownload: function () { send('startDownload', arguments); },
        cancelTransfers: function () { send('cancelTransfers', arguments); },
        cancelUploadFile: function () { send('cancelUploadFile', arguments); },
        toggleTransferPause: function () { send('toggleTransferPause', arguments); },
        resumeTransfers: function () { send('resumeTransfers', arguments); },
        failInterruptedTransfers: function () { send('failInterruptedTransfers', arguments); },
        discardFailedTransfer: function () { send('discardFailedTransfer', arguments); },
        deleteApp: function () { send('deleteApp', arguments); },
        deleteItems: function () { send('deleteItems', arguments); },
        emptyTrash: function () { send('emptyTrash', arguments); },
        restoreItems: function () { send('restoreItems', arguments); },
        restoreTrash: function () { send('restoreTrash', arguments); },
        saveMarkdown: function () { send('saveMarkdown', arguments); },
        uploadMarkdownImage: function () { send('uploadMarkdownImage', arguments); },
        uploadMarkdownImageData: function () { send('uploadMarkdownImageData', arguments); },
        resolveMarkdownImage: function () { send('resolveMarkdownImage', arguments); },
        resolveEncryptedMarkdownImage: function () { send('resolveEncryptedMarkdownImage', arguments); },
        resolveEncryptedDriveMarkdownImage: function () { send('resolveEncryptedDriveMarkdownImage', arguments); },
        configureCustomEncryption: function () { send('configureCustomEncryption', arguments); },
        openExternalLink: function () { send('openExternalLink', arguments); },
        setEncryptionMode: function () { send('setEncryptionMode', arguments); },
        exportCustomEncryptionKey: function () { send('exportCustomEncryptionKey', arguments); },
        importCustomEncryptionKey: function () { send('importCustomEncryptionKey', arguments); },
        provideRecoveryPassword: function () { send('provideRecoveryPassword', arguments); },
        setupEncryption: function () { send('setupEncryption', arguments); },
        chooseDownloadPath: function () { send('chooseDownloadPath', arguments); },
        chooseDataPath: function () { send('chooseDataPath', arguments); },
        clearPreviewCache: function () { send('clearPreviewCache', arguments); },
        getPreviewCacheSize: function () { send('getPreviewCacheSize', arguments); },
        resolveUploadConflict: function () { send('resolveUploadConflict', arguments); },
        applyWindowTheme: function () { send('applyWindowTheme', arguments); },
        setHostFullscreen: function () { send('setHostFullscreen', arguments); },
        setPreviewVisible: function () { send('setPreviewVisible', arguments); },
        setTitleBarDragRegion: function (...values) {
            captionDragRegions = [];
            for (let i = 0; i + 3 < values.length; i += 4) {
                const [x, y, width, height] = values.slice(i, i + 4);
                captionDragRegions.push({ x, y, width, height });
            }
            send('setTitleBarDragRegion', values);
        },
        testProxy: function () { send('testProxy', arguments); },
        saveSettings: function () {
            const args = Array.from(arguments);
            updateSettingsCache(args);
            send('saveSettings', args);
        },
        getSettings: function () {
            return JSON.stringify(window.__organessoniumSettings || {});
        },
        getSystemPreferences: function () {
            const language = String((navigator.languages && navigator.languages[0]) || navigator.language || '')
                .toLowerCase()
                .startsWith('pt') ? 'pt-BR' : 'en';
            const theme = window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark';
            return JSON.stringify({ theme, language, ...(window.__organessoniumSystemPreferences || {}) });
        }
    };
})();

