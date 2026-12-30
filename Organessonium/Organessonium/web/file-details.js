'use strict';

Object.assign(I18N['pt-BR'], {
    makeCopy:'Fazer cópia', viewInformation:'Ver informações', versions:'Versões', makeDownload:'Fazer o download',
    addStarred:'Adicionar à pasta "Com estrela"', removeStarred:'Remover da pasta "Com estrela"',
    fileInformation:'Informações do arquivo', folderInformation:'Informações da pasta', detailsFiles:'Quantidade de arquivos', detailsFolderSize:'Tamanho da pasta', detailsLoading:'Carregando informações...', detailsPending:'Carregando...',
    detailsType:'Tipo', detailsLocation:'Localização', detailsSize:'Tamanho do arquivo', detailsStorage:'Tamanho utilizado',
    detailsUploaded:'Data e hora de upload', detailsModified:'Última modificação', detailsChunks:'Quantidade de chunks',
    detailsCurrent:'Versão atual', detailsNoVersions:'Este arquivo não tem versões anteriores.',
    detailsUnknown:'Não informado', detailsFolder:'Pasta', detailsImage:'Imagem', detailsVideo:'Vídeo',
    detailsAudio:'Áudio', detailsPdf:'PDF', detailsArchive:'Compactado', detailsMarkdown:'Markdown',
    detailsDocument:'Documento', detailsSpreadsheet:'Planilha', detailsPresentation:'Apresentação',
    detailsCode:'Código', detailsGeneric:'Arquivo',
    verifyIntegrity:'Verificar integridade', cancelIntegrity:'Cancelar verificação', integrityPreparing:'Localizando chunks...',
    integrityCancelling:'Cancelando...', integrityWaiting:'Aguardando rede...',
    integrityVerified:'Integridade confirmada. Todos os hashes correspondem aos valores registrados.',
    integrityAuthenticated:'Todos os chunks foram autenticados. Este arquivo antigo não possui hashes SHA-256 registrados.',
    integrityReadable:'Todos os chunks foram lidos e o tamanho confere, mas não há hashes ou autenticação para confirmar a integridade.',
    integrityCancelled:'Verificação cancelada.', integrityBusy:'Aguarde o encerramento da verificação anterior.',
    integrityChanged:'O arquivo mudou desde a abertura das informações. Reabra a tela para verificar a versão atual.',
    integrityFailed:'Não foi possível concluir a verificação. Os dados não foram alterados.',
    integrityChecksum:'O SHA-256 não corresponde ao valor registrado.',
    integrityAuth:'Falha de autenticação. O conteúdo pode estar alterado ou a chave pode estar incorreta.',
    integrityChunkFailed:'Não foi possível ler ou validar este chunk.',
    integrityChunk:'Chunk', integrityVerifiedChunks:'chunks verificados', integrityDigest:'SHA-256 calculado'
});
Object.assign(I18N.en, {
    makeCopy:'Make a copy', viewInformation:'View information', versions:'Versions', makeDownload:'Download',
    addStarred:'Add to "Starred"', removeStarred:'Remove from "Starred"',
    fileInformation:'File information', folderInformation:'Folder information', detailsFiles:'File count', detailsFolderSize:'Folder size', detailsLoading:'Loading information...', detailsPending:'Loading...',
    detailsType:'Type', detailsLocation:'Location', detailsSize:'File size', detailsStorage:'Storage used',
    detailsUploaded:'Upload date and time', detailsModified:'Last modified', detailsChunks:'Chunk count',
    detailsCurrent:'Current version', detailsNoVersions:'This file has no previous versions.',
    detailsUnknown:'Not available', detailsFolder:'Folder', detailsImage:'Image', detailsVideo:'Video',
    detailsAudio:'Audio', detailsPdf:'PDF', detailsArchive:'Archive', detailsMarkdown:'Markdown',
    detailsDocument:'Document', detailsSpreadsheet:'Spreadsheet', detailsPresentation:'Presentation',
    detailsCode:'Code', detailsGeneric:'File',
    verifyIntegrity:'Verify integrity', cancelIntegrity:'Cancel verification', integrityPreparing:'Locating chunks...',
    integrityCancelling:'Cancelling...', integrityWaiting:'Waiting for network...',
    integrityVerified:'Integrity confirmed. All hashes match the recorded values.',
    integrityAuthenticated:'All chunks were authenticated. This older file has no recorded SHA-256 hashes.',
    integrityReadable:'All chunks were read and the size matches, but no hashes or authentication are available to confirm integrity.',
    integrityCancelled:'Verification cancelled.', integrityBusy:'Wait for the previous verification to finish.',
    integrityChanged:'The file changed since its information was opened. Reopen the dialog to verify the current version.',
    integrityFailed:'Verification could not be completed. No data was changed.',
    integrityChecksum:'The SHA-256 does not match the recorded value.',
    integrityAuth:'Authentication failed. The content may have changed or the key may be incorrect.',
    integrityChunkFailed:'This chunk could not be read or validated.',
    integrityChunk:'Chunk', integrityVerifiedChunks:'chunks checked', integrityDigest:'Calculated SHA-256'
});

const fileInformationRequests = new Map();
let fileInformationSequence = 0;
let fileDetailsRequest = '';
let fileDetailsFocus = null;
let fileIntegrityRequest = '';

function requestFileInformation(app, callback, onError = () => {}) {
    const id = 'file-info-' + (++fileInformationSequence);
    fileInformationRequests.set(id, { callback, onError });
    window.bridge.requestFileInformation(app.metadataMessageId, id);
    return id;
}

window._onFileInformation = (id, value) => {
    const request = fileInformationRequests.get(id);
    fileInformationRequests.delete(id);
    if (request) request.callback(typeof value === 'string' ? JSON.parse(value) : value);
};
window._onFileInformationError = (id, message) => {
    const request = fileInformationRequests.get(id);
    fileInformationRequests.delete(id);
    if (request) request.onError(message);
};
window._onFileVersionPublished = threadId => {
    if (window._thumbs) delete window._thumbs[threadId];
    allApps.concat(specialItems, deviceItems).filter(app => fileRequestId(app) === threadId).forEach(app => { app.versions = []; });
};

function ensureFileDetailsDialog() {
    if ($('file-details-overlay')) return;
    const overlay = document.createElement('div');
    overlay.id = 'file-details-overlay';
    overlay.className = 'modal-overlay hidden';
    overlay.innerHTML = `<section class="modal-box file-details-dialog" role="dialog" aria-modal="true" aria-labelledby="file-details-title">
        <header><h3 id="file-details-title"></h3><button id="file-details-close" class="btn-icon" type="button">${icon('close',20)}</button></header>
        <div id="file-details-name"></div><div id="file-details-status" class="file-details-status" role="status"></div>
        <div id="file-details-content" aria-live="polite"></div></section>`;
    document.body.appendChild(overlay);
    $('file-details-close').addEventListener('click', closeFileDetails);
    overlay.addEventListener('click', event => { if (event.target === overlay) closeFileDetails(); });
    overlay.addEventListener('keydown', event => {
        if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); closeFileDetails(); }
        if (event.key !== 'Tab') return;
        const buttons = [...overlay.querySelectorAll('button:not(:disabled)')];
        const first = buttons[0], last = buttons[buttons.length - 1];
        if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
        else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
    });
}

function openFileDetails(app, versions) {
    ensureFileDetailsDialog();
    abandonFileIntegrity();
    fileDetailsFocus = document.activeElement;
    $('file-details-title').textContent = t(versions ? 'versions' : isFolderApp(app) ? 'folderInformation' : 'fileInformation');
    $('file-details-name').textContent = app.name;
    $('file-details-close').setAttribute('aria-label', t('close'));
    if (versions) $('file-details-content').textContent = '';
    else renderFileInformation({entry:app}, true);
    setFileDetailsLoading(true);
    $('file-details-overlay').classList.remove('hidden');
    $('file-details-close').focus();
    fileDetailsRequest = requestFileInformation(app, info => {
        if (fileDetailsRequest !== id) return;
        setFileDetailsLoading(false);
        $('file-details-name').textContent = info.entry.name;
        if (versions) renderFileVersions(info.entry);
        else renderFileInformation(info);
    }, message => {
        if (fileDetailsRequest === id) {
            setFileDetailsLoading(false);
            $('file-details-content').textContent = message;
        }
    });
    const id = fileDetailsRequest;
}

function closeFileDetails() {
    const overlay = $('file-details-overlay');
    if (!overlay || overlay.classList.contains('hidden')) return false;
    abandonFileIntegrity();
    overlay.classList.add('hidden');
    setFileDetailsLoading(false);
    fileDetailsRequest = '';
    fileDetailsFocus?.focus();
    return true;
}

function fileInformationDate(value) {
    const date = new Date(value);
    return value && Number.isFinite(date.getTime()) ? date.toLocaleString(resolveLanguage()) : t('detailsUnknown');
}

function setFileDetailsLoading(loading) {
    $('file-details-content').setAttribute('aria-busy', String(loading));
    const status = $('file-details-status');
    status.classList.toggle('loading', loading);
    status.innerHTML = loading ? `<span class="file-details-spinner" aria-hidden="true"></span><span>${esc(t('detailsLoading'))}</span>` : '';
}

function renderFileInformation(info, loading = false) {
    const app = info.entry;
    const category = isFolderApp(app) ? 'folder' : fileType(app.name);
    const label = 'details' + category[0].toUpperCase() + category.slice(1);
    const mimeType = info.mimeType ?? app.mimeType;
    const rows = [
        [t('detailsType'), t(label) + (mimeType ? ' (' + mimeType + ')' : '')],
        [t('detailsLocation'), app.path || '/'],
        [t(isFolderApp(app) ? 'detailsFolderSize' : 'detailsSize'), fmtSize(info.sizeBytes ?? app.sizeBytes)],
        [t('detailsStorage'), fmtSize(info.storageBytes)],
        [t('detailsUploaded'), fileInformationDate(app.uploadedAt)],
        [t('detailsModified'), fileInformationDate(app.modifiedAt || app.uploadedAt)],
        ['threadId', app.threadId || t('detailsUnknown')],
        ['messageId', app.metadataMessageId || t('detailsUnknown')],
        [t(isFolderApp(app) ? 'detailsFiles' : 'detailsChunks'), String(isFolderApp(app) ? info.fileCount : info.chunkCount)]
    ];
    if (app.sha256) rows.push(['SHA-256', app.sha256]);
    $('file-details-content').innerHTML = '<dl class="file-information">' + rows.map(([key,value]) =>
        `<div><dt>${esc(key)}</dt><dd${loading ? ' class="file-details-pending"' : ''}>${esc(loading ? t('detailsPending') : value)}</dd></div>`).join('') + '</dl>';
    if (!loading && !isFolderApp(app) && info.integrityIdentity) {
        $('file-details-content').insertAdjacentHTML('beforeend', `<section class="file-integrity">
            <button id="file-integrity-action" class="btn-secondary" type="button">${esc(t('verifyIntegrity'))}</button>
            <progress id="file-integrity-progress" class="hidden" max="100" value="0" aria-label="${esc(t('verifyIntegrity'))}"></progress>
            <p id="file-integrity-status" role="status"></p>
            <p id="file-integrity-digest"></p></section>`);
        $('file-integrity-action').addEventListener('click', () => {
            if (fileIntegrityRequest) {
                $('file-integrity-action').disabled = true;
                $('file-integrity-status').textContent = t('integrityCancelling');
                window.bridge.cancelFileIntegrity(fileIntegrityRequest);
                return;
            }
            fileIntegrityRequest = crypto.randomUUID().replaceAll('-', '');
            $('file-integrity-action').textContent = t('cancelIntegrity');
            $('file-integrity-progress').value = 0;
            $('file-integrity-progress').classList.remove('hidden');
            $('file-integrity-status').textContent = t('integrityPreparing');
            $('file-integrity-status').removeAttribute('data-result');
            $('file-integrity-digest').textContent = '';
            window.bridge.verifyFileIntegrity(app.metadataMessageId, info.integrityIdentity, fileIntegrityRequest);
        });
    }

}

function abandonFileIntegrity() {
    if (!fileIntegrityRequest) return;
    const request = fileIntegrityRequest;
    fileIntegrityRequest = '';
    window.bridge.cancelFileIntegrity(request);
}

window._onFileIntegrityProgress = (id, progress) => {
    if (id !== fileIntegrityRequest || !$('file-integrity-action') || $('file-integrity-action').disabled) return;
    if (typeof progress === 'string') progress = JSON.parse(progress);
    $('file-integrity-progress').value = progress.percent;
    $('file-integrity-status').textContent =
        `${progress.percent}% · ${fmtSize(progress.downloadedBytes)} / ${fmtSize(progress.totalBytes)} · ${fmtSize(progress.bytesPerSecond)}/s` +
        ` · ${progress.verifiedChunks}/${progress.totalChunks} ${t('integrityVerifiedChunks')}` +
        (progress.waiting ? ' · ' + t('integrityWaiting') : '');
};

window._onFileIntegrityResult = (id, result) => {
    if (id !== fileIntegrityRequest || !$('file-integrity-action')) return;
    if (typeof result === 'string') result = JSON.parse(result);
    fileIntegrityRequest = '';
    const action = $('file-integrity-action');
    action.textContent = t('verifyIntegrity');
    action.disabled = false;
    const progress = $('file-integrity-progress');
    const status = $('file-integrity-status');
    const labels = {checksums:'integrityVerified', authenticated:'integrityAuthenticated', readable:'integrityReadable',
        cancelled:'integrityCancelled', busy:'integrityBusy', changed:'integrityChanged', checksum:'integrityChecksum',
        authentication:'integrityAuth', chunk:'integrityChunkFailed', failed:'integrityFailed'};
    const completed = ['checksums', 'authenticated', 'readable'].includes(result.status);
    progress.value = completed ? 100 : progress.value;
    if (!completed) progress.classList.add('hidden');
    status.dataset.result = result.status === 'checksums' ? 'success' : completed ? 'limited' : 'other';
    status.textContent = (Number.isInteger(result.chunk) ? t('integrityChunk') + ' ' + result.chunk + ': ' : '') +
        t(labels[result.status] || 'integrityFailed');
    if (completed && result.sha256) $('file-integrity-digest').textContent = t('integrityDigest') + ': ' + result.sha256;
};

function renderFileVersions(app) {
    const history = (app.versions || []).slice().reverse();
    const rows = [{ current:true, payload:app }, ...history];
    $('file-details-content').innerHTML = '<div class="file-version-list">' + rows.map((version,index) => {
        const payload = version.payload;
        return `<div class="file-version-row"><div><strong>${esc(version.current ? t('detailsCurrent') : payload.name)}</strong>
            <small>${esc(fileInformationDate(payload.versionUploadedAt || payload.uploadedAt))} · ${esc(fmtSize(payload.sizeBytes))}</small></div>
            <button class="btn-secondary" data-version-index="${index}" type="button">${icon('download',18)} ${esc(t('makeDownload'))}</button></div>`;
    }).join('') + '</div>' + (history.length ? '' : `<p>${esc(t('detailsNoVersions'))}</p>`);
    $('file-details-content').querySelectorAll('[data-version-index]').forEach(button => button.addEventListener('click', () => {
        const version = rows[Number(button.dataset.versionIndex)];
        if (version.current) window.bridge.startDownload(app.threadId, app.name);
        else window.bridge.downloadVersion(app.metadataMessageId, version.versionId);
    }));
}
