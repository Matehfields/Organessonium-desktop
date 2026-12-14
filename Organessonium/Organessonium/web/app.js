'use strict';

// ─── Estado ───────────────────────────────────────────────────────────────────
let allApps = [], viewMode = 'grid', sortMode = 'name-asc';
let currentPath = '/', typeFilter = 'all', dateFilter = 'all';
let currentFolderIds = ['root'];
let libraryReconciliationPending = false;
let uploadPublicationRenderTimer = 0;
let workspaceFileInputAllowed = null;
const clipboardBlockBytes = 1024 * 1024;
const libraryClipboardFormat = 'application/x-organessonium-files';
let libraryClipboard = null;
let copyFromMenu = null;
let nativePaste = null;
let stagingClipboardFiles = false;
const clipboardPathReplies = new Map();
const clipboardFileReplies = new Map();
let activeLibraryView = 'files', specialItems = [], deviceItems = [];
let favoritesLoaded = false, devicesLoaded = false, trashLoaded = false;
let trashParentSource = null, trashFolderParents = new Map();
let serialReadPhase = null, serialReadSubtotal = null, libraryAuditProgress = null;
let trashEmptying = false;
let ctxTarget = null;
let customFolderColorTarget = null;
let ctxMode = 'item', ctxTabTarget = null;
let historyBack = [], historyForward = [];
let confirmCb = null, confirmCancelCb = null;
let recoveryPasswordMode = '', recoveryPasswordRequestId = '';
const nonfatalMessages = [];
let uploadConflictState = null;
let settings = {
    accentColorMode:'system', accentColor:'#0078D4',
    cardSize:'medium', downloadThreads:4, uploadThreads:4, forceUploadParallelism:false, previewThreads:4, maxParallelUploads:3, theme:'system', downloadPath:'', dataPath:'',
    previewEnabled:true, generateVideoPreviews:true, videoPreviewQuality:'low', videoPrefetchChunks:1, language:'system',
    animationsEnabled:true, hardwareAcceleration:true, encryptionMode:'standard', customKeyAvailable:false,
    proxy:{ proxyMode:'automatic', proxyHost:'', proxyPort:0, proxyProtocol:'auto', proxyAuthenticationEnabled:false, proxyUsername:'', proxyPassword:'' }
};
let systemPreferences = { theme:detectBrowserTheme(), language:getInitialLanguage() };

let previewFiles  = [], previewIndex = 0, previewAppRef = null;
let moveTarget    = null, moveSelectedPath = '/';
let selectedKeys = new Set();
let dragMoveKeys = [];
let itemDragState = null, dragSuppressClickUntil = 0;
let workspaceTabs = null, editorArea = null, activeWorkspaceTab = 'files';
let markdownTabs = new Map(), pendingMarkdownEditorApp = null;
let editorLinkState = null, editorImageState = null, editorTableState = null;
let markdownImageViewSequence = 0;
let pendingPastedMarkdownImages = new Map();
let renameTarget = null;
let filesNeedRefresh = false;
let marqueeState = null, marqueeEl = null;
let settingsSaveTimer = 0;
let settingsProxyPasswordDirty = false;
let smoothScrollFrame = 0, smoothScrollVelocity = 0;
let cardPreviewFrame = 0;
let thumbnailRequestTimer = 0;
let thumbnailObserver = null;
let thumbnailPrefetchBelow = 180;
let visibleThumbnailIds = new Set();
const thumbnailCacheLimit = 128;
const thumbnailCacheOrder = new Map();
let folderLoadingPath = '';
let folderStatisticsTimer = 0;
let folderFileCounts = new Map();
let libraryFileCount = null;
let libraryFolderCount = null;
let libraryTotalBytes = null;
let sidebarCollapsed = false;
let nativeTitleBarMetrics = { enabled:false, leftInset:0, rightInset:0, height:48 };
let nativeTitleBarDragTimer = 0;
let requestedFolderStatistics = new Map();
let activeImgWrap = null; // referência ao wrap do zoom atual
let activeVideoPlayer = null;
let autoPlayNextVideoId = null;
let pdfPreviewState = null;
let pdfJsModulePromise = null;
const pdfJsSelectableLayers = new Map();
let pdfJsSelectionEventsBound = false;
let pdfJsSelectionPointerDown = false;
let pdfJsPreviousSelectionRange = null;
let pendingVideoQualitySwitch = null;
const transferRateStates = new Map();
const uploadBatches = new Map();
const uploadTerminalStates = new Set(['done','error','cancelled']);
const uploadFileStates = new Set(['queued','active','processing','finalizing','waiting','paused','done','error','cancelled']);
const uploadRowHeight = 54;
const uploadRowOverscan = 3;
let uploadRowsFrame = 0;

const PDF_DEFAULT_BATCH_SIZE = 10;

const CARD_SIZES = { small:'180px', medium:'240px', large:'320px' };
const DEFAULT_FOLDER_COLOR = '#C4C7C5';
const FOLDER_COLORS = [DEFAULT_FOLDER_COLOR,'#F28B82','#FDD663','#81C995','#C58AF9','#FFB74D'];
const SORT_LABEL_KEYS = { 'name-asc':'sortName','name-desc':'sortName','size-desc':'sortSize','size-asc':'sortSize','date-desc':'sortDate','date-asc':'sortDate' };
const TYPE_COLOR  = {
    folder:DEFAULT_FOLDER_COLOR, image:'#E25B53', video:'#9C5CCF', audio:'#3F9B63',
    pdf:'#E35D6A', document:'#1F9FCB', spreadsheet:'#2E9D4D',
    presentation:'#D98224', archive:'#8D6E63', code:'#1E88E5', generic:'#6F7479'
};

const I18N = {
    'pt-BR': {
        appTitle:'Organessônium',
        searchPlaceholder:'Pesquisar em Organessônium...', searchLoading:'Buscando na biblioteca…',
        searchEmpty:'Nenhum arquivo ou pasta encontrado.', searchClear:'Limpar busca', searchResults:'Resultados da busca',
        back:'Voltar', forward:'Avançar', gridView:'Grade', listView:'Lista', refresh:'Atualizar', newFolder:'Nova pasta', newMarkdown:'Novo arquivo Markdown', newMarkdownDefault:'Novo documento.md',
        uploadFolder:'Enviar pasta', upload:'Enviar', settings:'Configurações',
        sidebarNew:'Novo', sidebarFiles:'Arquivos', sidebarFavorites:'Favoritos', sidebarDevices:'Dispositivos', sidebarTransfers:'Transferências', sidebarStorage:'Armazenamento no servidor',
        serialReadLocal:'Lendo seriais locais', serialReadRemote:'Conferindo seriais remotos',
        libraryAuditTitle:'Verificação de metadados', libraryAuditDescription:'Compara os índices do servidor com os seriais e atualiza as diferenças confirmadas.',
        libraryAuditStart:'Verificar agora', libraryAuditAgain:'Verificar novamente',
        libraryAuditIdle:'Aguardando verificação', libraryAuditReading:'Lendo metadados do servidor',
        libraryAuditRepairing:'Conferindo e atualizando seriais', libraryAuditDone:'Verificação concluída',
        libraryAuditError:'A verificação foi interrompida',
        libraryAuditCount:v => v.items + ' itens encontrados · ' + v.folders + ' pastas verificadas',
        libraryAuditResult:v => v.repaired + ' seriais atualizados · ' + v.pending + ' pastas pendentes',
        serialRefreshDone:'Seriais atualizados.',
        sidebarNewFolder:'Pasta', sidebarNewMarkdown:'Arquivo de texto (.md)', sidebarUploadFiles:'Upload de arquivos', sidebarUploadFolders:'Upload de pastas',
        sidebarItems:'Itens no servidor', sidebarItemSuffix:'itens', sidebarFolders:'Pastas', sidebarCollapse:'Recolher barra lateral', sidebarExpand:'Expandir barra lateral',
        sortName:'Nome', sortSize:'Tamanho', sortDate:'Data',
        filterType:'Tipo', filterModified:'Modificado', filterAll:'Todos', filterFolders:'Pastas', filterImages:'Imagens', filterVideos:'Vídeos', filterAudio:'Áudio', filterDocuments:'Documentos', filterArchives:'Arquivos compactados', filterOther:'Outros',
        filterAnyDate:'Qualquer data', filterToday:'Hoje', filterLast7Days:'Últimos 7 dias', filterLast30Days:'Últimos 30 dias',
        sortNameAsc:'Nome A-Z', sortNameDesc:'Nome Z-A', sortSizeDesc:'Maior tamanho',
        sortSizeAsc:'Menor tamanho', sortDateDesc:'Mais recente', sortDateAsc:'Mais antigo',
        loading:'Carregando...', validatingServer:'Verificando alterações no servidor...', backgroundInProgress:'Em andamento...', creatingFolder:'Criando pasta...', waiting:'Aguardando...', transfers:'Transferências',
        filesFound:v => v.count + ' arquivo(s) encontrado(s)...',
        uploadProgress:'Enviando', downloadProgress:'Baixando', deleteProgress:'Apagando', moveProgress:'Movendo', cleanupProgress:'Limpando',
        renameProgress:'Renomeando', trashProgress:'Enviando à lixeira', restoreProgress:'Restaurando', releaseStorageProgress:'Liberando armazenamento',
        libraryQueued:'Aguardando na fila', libraryPreparing:'Conferindo itens', libraryIndex:'Sincronizando índices',
        libraryMetadata:'Publicando metadados', libraryMoved:'Itens movidos', libraryDeleted:'Arquivos excluídos',
        libraryFoldersDeleted:'Pastas excluídas', libraryReleased:'Arquivos com anexos liberados',
        libraryCleanupWaiting:'Aguardando liberação segura dos anexos', libraryRetry:'Aguardando nova tentativa', libraryNetwork:'Aguardando rede…', libraryDone:'Concluído',
        cancelTransfersTitle:'Cancelar transferência?',
        closeAppTitle:'Fechar o Organessônium?',
        closeAppTransfers:'Há transferências em andamento. Fechar agora interrompe essas transferências.',
        closeAppBackground:'Há transferências em andamento. A janela será fechada e as transferências continuarão em segundo plano.',
        cancelTransfersMessage:v => v.count === 1
            ? 'A transferência em andamento será cancelada.'
            : v.count + ' transferências em andamento serão canceladas.',
        cancelTransfers:'Cancelar transferência',
        pauseTransfer:'Pausar transferência', resumeTransfer:'Retomar transferência', pausedTransfer:'Pausado',
        transfersCancelled:'Cancelando transferência...',
        interruptedTransfersTitle:'Transferências interrompidas',
        interruptedTransfersMessage:v => 'Há ' + v.count + ' transferência(s) interrompida(s). Deseja retomar agora?',
        resumeTransfers:'Retomar',
        removeFailedTransfer:'Remover transferência', removeFailedTransferTitle:'Remover transferência com erro?',
        removeFailedTransferText:'O registro desta falha será removido da lista.',
        failedTransfers:v => 'Transferências com erro (' + v.count + ')',
        creatingUploadFolders:'Criando pastas', readingUploadFolders:'Contando pastas…',
        createdUploadFolders:v => v.done + '/' + v.total + ' pastas preparadas',
        readingSavedDownload:v => 'Partes salvas no disco · ' + v.read + ' / ' + v.total + ' lidos',
        verifyingDownload:'Verificando integridade do arquivo…',
        verifiedDownloadBytes:v => v.read + ' / ' + v.total + ' verificados',
        simultaneousTransferRates:v => '↑ ' + v.upload + '  ·  ↓ ' + v.download,
        errorPrefix:'Erro: ',
        selectedCount:v => v.count + (v.count === 1 ? ' selecionado' : ' selecionados'),
        download:'Baixar', downloadFolderAction:'Baixar pasta', move:'Mover', delete:'Apagar', clearSelection:'Limpar seleção',
        open:'Abrir', preview:'Prévia', uploadFiles:'Enviar arquivos', closeTab:'Fechar guia', closeOtherTabs:'Fechar outras guias',
        switchToGrid:'Ver em grade', switchToList:'Ver em lista',
        uploadConflictTitle:'Arquivo já existe',
        uploadConflictMessage:v => '"' + v.name + '" já existe em ' + v.path + '.',
        uploadConflictDetails:v => {
            const total = (v.existing || 0) + (v.batch || 0);
            if (v.batch > 0 && v.existing > 0) return 'Já existe no app e também nesta seleção de upload.';
            if (v.batch > 0) return 'Outro arquivo desta seleção tem o mesmo nome e destino.';
            return total > 1 ? total + ' arquivos existentes usam esse nome.' : 'Já existe um arquivo com esse nome.';
        },
        uploadConflictOverwrite:'Gravar por cima',
        uploadConflictKeepBoth:'Manter os dois',
        uploadConflictSkip:'Pular',
        uploadConflictCancel:'Cancelar',
        previewDownloadQueued:v => 'Download na fila: ' + v.name,
        uploadConflictApplyAll:'Fazer isso para todos os conflitos deste upload',
        rename:'Renomear', addFavorite:'Adicionar aos favoritos', removeFavorite:'Remover dos favoritos',
        sidebarTrash:'Lixeira', moveToTrash:'Mover para a lixeira', restore:'Restaurar', permanentDelete:'Apagar permanentemente',
        trashConfirmTitle:'Mover para a lixeira?', trashConfirmMessage:v => v.count + ' item(ns) poderão ser restaurados pela Lixeira.',
        alreadyTrashed:'O item já está na lixeira. Use Shift+Delete para apagar permanentemente.',
        trashEmptyTitle:'A lixeira está vazia', trashEmptyHelp:'Os itens enviados à lixeira aparecerão aqui.',
        restoreTrash:'Restaurar tudo',
        emptyTrash:'Esvaziar lixeira', emptyTrashTitle:'Esvaziar a lixeira?', emptyTrashMessage:'Todos os arquivos, pastas e versões da lixeira serão apagados permanentemente. Esta ação não pode ser desfeita.',
        deleteFilesTitle:'Apagar arquivos?', deleteFilesMessage:v => v.count + ' item(ns) serão removidos permanentemente.',
        deleteFolderTitle:'Apagar pasta?', deleteFolderMessage:v => '"' + v.name + '" e todos os arquivos dentro dela serão removidos permanentemente.',
        deleting:'Apagando...', options:'Opções', openFolder:v => 'Abrir pasta ' + v.name,
        openPreview:v => 'Selecionar arquivo ' + v.name,
        settingsTitle:'Configurações', appearance:'Aparência', language:'Idioma',
        theme:'Tema', system:'Sistema', dark:'Escuro', light:'Claro', cardSize:'Tamanho dos cards',
        small:'Pequeno', medium:'Médio', large:'Grande', previews:'Miniaturas',
        videoPreviewQuality:'Qualidade do vídeo', videoPreviewLow:'480p', videoPreviewOriginal:'Original',
        videoPreviewQualityHelp:'Usa a prévia 480p para carregar vídeos mais rápido.',
        generateVideoPreviews:'Gerar prévias 480p dos vídeos',
        generateVideoPreviewsHelp:'Desative para enviar vídeos mais rápido. Miniaturas e reprodução progressiva continuam disponíveis.',
        cancelFileUpload:'Cancelar upload deste arquivo', cancellingFileUpload:'Cancelando...',
        videoPrefetch:'Chunks antecipados de vídeo', videoPrefetchHelp:'Buffer somente em RAM. Zero desativa a antecipação; não limita downloads completos.',
        cache:'Cache', clearCache:'Limpar cache', clearCacheHelp:'Limpa miniaturas e prévias salvas neste dispositivo.',
        cacheSize:v => 'Uso atual: ' + v.size,
        cacheCleared:'Cache limpo.',
        performance:'Desempenho', enableAnimations:'Ativar animações',
        hardwareAcceleration:'Aceleração por hardware', requiresRestart:'Reinicie o app para aplicar.',
        encryption:'Proteção dos arquivos', encryptionMode:'Modo de proteção', encryptionStandard:'Padrão', encryptionCustom:'Chave personalizada',
        encryptionStandardHelp:'Gerenciada automaticamente pelo Organessônium.', encryptionPassphrase:'Senha da chave personalizada',
        encryptionWarning:'Arquivos protegidos com uma chave personalizada só poderão ser recuperados com essa chave. Guarde o arquivo de recuperação em local seguro.',
        encryptionConfirm:'Entendo que perder a chave impede a recuperação dos arquivos.', encryptionActivate:'Ativar chave personalizada',
        encryptionExport:'Exportar chave de recuperação', encryptionImport:'Importar chave', encryptionReady:'Chave personalizada disponível neste dispositivo.',
        encryptionNotReady:'Configure ou importe uma chave personalizada.', encryptionExportTitle:'Exportar chave de recuperação?',
        encryptionExportWarning:'Qualquer pessoa que possuir este arquivo poderá acessar os arquivos protegidos por esta chave.',
        encryptionImportTitle:'Importar chave de recuperação?', encryptionImportWarning:'Importe somente um arquivo de recuperação confiável.',
        encryptionUpdated:'Proteção dos novos arquivos atualizada.', encryptionProceed:'Continuar',
        encryptionExported:'Chave de recuperação exportada.', encryptionImported:'Chave de recuperação importada.',
        encryptionImportedLegacy:'Chave de recuperação antiga importada. Exporte um novo arquivo protegido por senha.',
        recoveryPasswordExportTitle:'Proteger a chave de recuperação', recoveryPasswordExportMessage:'Defina uma senha com pelo menos 8 caracteres e guarde-a separadamente do arquivo. Este formato ainda não é compatível com o Organessônium Android.',
        recoveryPasswordImportTitle:'Senha do arquivo de recuperação', recoveryPasswordImportMessage:'Digite a senha usada quando este arquivo foi exportado.',
        recoveryPasswordLabel:'Senha', recoveryPasswordConfirmLabel:'Confirmar senha',
        recoveryPasswordRequired:'Informe a senha.', recoveryPasswordTooShort:'Use pelo menos 8 caracteres.',
        recoveryPasswordMismatch:'As senhas não coincidem.', recoveryPasswordAction:'Continuar',
        enablePreviews:'Ativar miniaturas', simultaneousPreviews:'Miniaturas simultâneas', uploads:'Uploads', simultaneousUploadFiles:'Arquivos simultâneos', simultaneousUploadParts:'Partes simultâneas',
        forceUploadParallelism:'Forçar 16 workers (RAM até 1 GiB)', forceUploadParallelismHelp:'Aplica aos uploads em andamento e desativa o ajuste dinâmico de workers. O limite compartilhado entre uploads e downloads passa de 512 MiB para 1 GiB. Os limites do Discord continuam valendo.',
        forceDownloadParallelism:'Forçar 16 partes simultâneas',
        forceDownloadParallelismHelp:'Aplica aos downloads em andamento e eleva o limite compartilhado de 512 MiB para 1 GiB. Ao desativar, as partes em execução terminam normalmente.',
        uploadingItems:v => v.count === 1 ? 'Enviando 1 item' : 'Enviando ' + v.count + ' itens', startingUploads:'Iniciando uploads...', queuedUpload:'Aguardando upload', cancelUpload:'Cancelar',
        uploadsFinalizing:v => 'Finalizando uploads ' + v.done + '/' + v.total,
        uploadsComplete:v => 'Uploads concluídos ' + v.done + '/' + v.total,
        uploadCompletedCount:v => v.done + '/' + v.total + ' concluídos',
        sendingProgress:v => 'Enviando ' + v.done + '/' + v.total + ' (' + v.speed + ')',
        downloadingProgress:v => 'Baixando ' + v.done + '/' + v.total + ' (' + v.speed + ')',
        transferEta:v => 'Tempo restante estimado: ' + v.eta,
        downloads:'Downloads', downloadFolder:'Pasta de downloads',
        defaultDownloadFolder:'Padrão: Downloads do Windows', dataFolder:'Pasta de dados', dataFolderHelp:'Usada na próxima inicialização. Os dados atuais são copiados sem apagar nada.', choose:'Escolher', connection:'Conexão',
        network:'Rede e proxy', proxyMode:'Modo de conexão', proxyModeAuto:'Automático (usar configuração do sistema)',
        proxyModeDisabled:'Desativado (conexão direta)', proxyModeManual:'Manual',
        proxyModeHelp:'O proxy é usado para falar com o Discord. Mude aqui se estiver atrás de um firewall ou rede corporativa.',
        proxyHost:'Endereço do proxy', proxyPort:'Porta', proxyProtocol:'Protocolo',
        proxyProtocolAuto:'Detectar automaticamente', proxyProtocolHttp:'HTTP', proxyProtocolHttps:'HTTPS (CONNECT)',
        proxyProtocolSocks5:'SOCKS5', proxyProtocolSocks4a:'SOCKS4a', proxyProtocolSocks4:'SOCKS4',
        proxyAuth:'Requer autenticação', proxyUser:'Usuário', proxyPass:'Senha',
        proxyPasswordSaved:'Senha salva. Deixe em branco para manter.',
        proxyTest:'Testar conexão com o proxy', proxyTesting:'Testando conexão com o proxy...',
        proxyTestSuccess:'Conectado com sucesso.',
        proxyTestDetected:'Conectado com sucesso (protocolo detectado: {protocol}).',
        proxyTestFail:'Falha: {message}',
        reconnect:'Reconfigurar bot', saveSettings:'Salvar configurações',
        logout:'Sair', logoutLabel:'Sair do bot', logoutHelp:'Remove o token, os IDs e os dados locais.',
        logoutTitle:'Sair do Organessônium?', logoutMessage:'O token, os IDs e os dados locais serão removidos deste computador. O WebView2 e os logs serão mantidos.',
        settingsSaved:'Configurações salvas.',
        folderTitle:'Nova pasta', folderName:'Nome da pasta', cancel:'Cancelar', create:'Criar',
        customFolderColor:'Cor personalizada', colorHex:'Hexadecimal', colorRgb:'RGB', colorApply:'Aplicar',
        moveTo:'Mover para...', moveHere:'Mover aqui',
        renameTitle:'Renomear', renameName:'Nome',
        noMatches:'Nenhum resultado encontrado', filterHint:'Ajuste os filtros para ver outros itens.', resetFilters:'Limpar filtros',
        creatingFolder:'Criando pasta', folderPending:'Aguardando confirmação do servidor', folderReady:'Pasta sincronizada',
        emptyTitle:'Nenhum arquivo aqui', emptyHelp:'Arraste ou cole arquivos, ou clique em Novo.',
        clipboardFileFailed:'Não foi possível preparar o arquivo da área de transferência.',
        copyToClipboard:'Copiar', pasteFromClipboard:'Colar',
        loaded:v => 'OK ' + v.count + ' arquivo(s).', storageUsed:v => v.size + ' utilizados',
        zoomOut:'Diminuir zoom', zoomIn:'Aumentar zoom', fitToScreen:'Ajustar a tela', close:'Fechar',
        previewErrorTitle:'Não foi possível carregar a prévia',
        previewUnavailable:'Prévia não disponível', unsupportedType:'Este arquivo não tem uma prévia disponível.',
        mediaSafeTitle:'Reproduzir mídia',
        mediaSafeMessage:'Se o formato não for compatível com o WebView2, abra no player do sistema.',
        mediaLoadError:'Não foi possível reproduzir este formato dentro do app.',
        openExternal:'Abrir externamente',
        quality:'Qualidade', preview480:'480p', fullQuality:'Completa', previewDownloading:'Baixando prévia...',
        videoMemoryFallback:'Liberando memória para tentar a prévia 480p...',
        videoMemoryTitle:'Reprodução interrompida para proteger o aplicativo',
        videoMemoryStopped:'A reprodução foi interrompida para evitar que o aplicativo fechasse por falta de memória. Use o download ou tente outro vídeo.',
        previewCache:'Carregando do cache',
        previewLocating:'Localizando partes da prévia...', previewDownloadGeneric:'Baixando arquivo para a prévia',
        previewDownload480:'Baixando prévia 480p', previewDownloadFull:'Baixando qualidade completa',
        pdfLoading:'Carregando páginas...', pdfProgress:v => 'Carregando página ' + v.current + ' de ' + v.total,
        pdfLoaded:v => 'Carregadas ' + v.current + ' de ' + v.total + ' páginas',
        filesTab:'Arquivos', markdownEditor:'Editor Markdown', markdownPreview:'Prévia Markdown', markdownSeeMore:'Ver mais no editor',
        editorBold:'Negrito', editorItalic:'Itálico', editorHeading:'Título',
        editorList:'Lista', editorOrderedList:'Lista numerada', editorQuote:'Citação',
        editorCode:'Código', editorLink:'Link', editorImage:'Imagem', editorReady:'Editando Markdown',
        editorDocument:'Documento', editorFormat:'Formatar', editorInsert:'Inserir',
        editorView:'Visualizar', editorRaw:'Markdown puro', editorRich:'Editor visual',
        editorZoom:'Zoom', editorZoomReset:'Redefinir zoom',
        editorTable:'Tabela', editorInsertTable:'Inserir tabela',
        editorTableRows:'Linhas (incluindo cabeçalho)', editorTableColumns:'Colunas',
        editorFind:'Buscar', editorFindPlaceholder:'Buscar no documento...', editorFindNoResults:'Sem resultados',
        editorReplace:'Buscar e substituir', editorReplacePlaceholder:'Substituir por...',
        editorReplaceCurrent:'Substituir', editorReplaceAll:'Substituir tudo',
        editorAutosave:'Salvamento automático', editorSaving:'Salvando...', editorSaved:'Salvo agora',
        editorUnsaved:'Alterações pendentes', editorSaveError:'Falha ao salvar',
        editorInsertLink:'Inserir link', editorLinkText:'Texto', editorLinkUrl:'URL', editorInsert:'Inserir',
        editorLinkInvalid:'Use apenas links http, https ou mailto.', editorImageInvalid:'Use apenas imagens http ou https.',
        editorInsertImage:'Inserir imagem', editorImageLocal:'PC', editorImageDrive:'Drive', editorImageUrl:'URL',
        editorImageLocalHelp:'Escolha uma imagem local para anexar ao mesmo post do Markdown.',
        editorImageDriveHelp:'Escolha uma imagem já salva no app.', editorImageUrlLabel:'URL da imagem',
        editorImageAlt:'Texto alternativo', editorChooseImage:'Escolher imagem',
        editorNoImages:'Nenhuma imagem salva no app.', editorUploadingImage:'Enviando imagem...',
        editorPasteImage:'Colando imagem...',
        archiveTitle:'Arquivo compactado', archiveTooLarge:v => 'Arquivo grande demais para listar aqui (' + v.size + ').',
        archiveUnsupported:'Este formato compactado não pode ser listado nesta prévia.',
        archiveEmpty:'Nenhum item encontrado no arquivo.',
        archiveItems:v => v.count + ' item(ns)',
        archiveShowing:v => 'Mostrando ' + v.shown + ' de ' + v.total + ' item(ns).'
    },
    en: {
        appTitle:'Organessônium',
        searchPlaceholder:'Search in Organessônium...', searchLoading:'Searching the library…',
        searchEmpty:'No files or folders found.', searchClear:'Clear search', searchResults:'Search results',
        back:'Back', forward:'Forward', gridView:'Grid view', listView:'List view', refresh:'Refresh', newFolder:'New folder', newMarkdown:'New Markdown file', newMarkdownDefault:'Untitled document.md',
        uploadFolder:'Upload folder', upload:'Upload', settings:'Settings',
        sidebarNew:'New', sidebarFiles:'Files', sidebarFavorites:'Favorites', sidebarDevices:'Devices', sidebarTransfers:'Transfers', sidebarStorage:'Server storage',
        serialReadLocal:'Reading local indexes', serialReadRemote:'Checking remote indexes',
        libraryAuditTitle:'Metadata verification', libraryAuditDescription:'Compares server metadata with the folder indexes and updates confirmed differences.',
        libraryAuditStart:'Verify now', libraryAuditAgain:'Verify again',
        libraryAuditIdle:'Waiting for verification', libraryAuditReading:'Reading server metadata',
        libraryAuditRepairing:'Checking and updating indexes', libraryAuditDone:'Verification complete',
        libraryAuditError:'Verification was interrupted',
        libraryAuditCount:v => v.items + ' items found · ' + v.folders + ' folders checked',
        libraryAuditResult:v => v.repaired + ' indexes updated · ' + v.pending + ' folders pending',
        serialRefreshDone:'Indexes updated.',
        sidebarNewFolder:'Folder', sidebarNewMarkdown:'Text file (.md)', sidebarUploadFiles:'Upload files', sidebarUploadFolders:'Upload folders',
        sidebarItems:'Items on server', sidebarItemSuffix:'items', sidebarFolders:'Folders', sidebarCollapse:'Collapse sidebar', sidebarExpand:'Expand sidebar',
        sortName:'Name', sortSize:'Size', sortDate:'Date',
        filterType:'Type', filterModified:'Modified', filterAll:'All', filterFolders:'Folders', filterImages:'Images', filterVideos:'Videos', filterAudio:'Audio', filterDocuments:'Documents', filterArchives:'Archives', filterOther:'Other',
        filterAnyDate:'Any time', filterToday:'Today', filterLast7Days:'Last 7 days', filterLast30Days:'Last 30 days',
        sortNameAsc:'Name A-Z', sortNameDesc:'Name Z-A', sortSizeDesc:'Largest',
        sortSizeAsc:'Smallest', sortDateDesc:'Newest', sortDateAsc:'Oldest',
        loading:'Loading...', validatingServer:'Checking for server changes...', backgroundInProgress:'In progress...', creatingFolder:'Creating folder...', waiting:'Waiting...', transfers:'Transfers',
        filesFound:v => v.count + ' file(s) found...',
        uploadProgress:'Uploading', downloadProgress:'Downloading', deleteProgress:'Deleting', moveProgress:'Moving', cleanupProgress:'Cleaning',
        renameProgress:'Renaming', trashProgress:'Moving to trash', restoreProgress:'Restoring', releaseStorageProgress:'Releasing storage',
        libraryQueued:'Queued', libraryPreparing:'Checking items', libraryIndex:'Synchronizing indexes',
        libraryMetadata:'Publishing metadata', libraryMoved:'Items moved', libraryDeleted:'Files deleted',
        libraryFoldersDeleted:'Folders deleted', libraryReleased:'Files with attachments removed',
        libraryCleanupWaiting:'Waiting to safely remove attachments', libraryRetry:'Waiting to retry', libraryNetwork:'Waiting for network…', libraryDone:'Completed',
        cancelTransfersTitle:'Cancel transfer?',
        closeAppTitle:'Close Organessônium?',
        closeAppTransfers:'Transfers are in progress. Closing now interrupts these transfers.',
        closeAppBackground:'Transfers are in progress. The window will close and transfers will continue in the background.',
        cancelTransfersMessage:v => v.count === 1
            ? 'The running transfer will be canceled.'
            : v.count + ' running transfers will be canceled.',
        cancelTransfers:'Cancel transfer',
        pauseTransfer:'Pause transfer', resumeTransfer:'Resume transfer', pausedTransfer:'Paused',
        transfersCancelled:'Canceling transfer...',
        interruptedTransfersTitle:'Interrupted transfers',
        interruptedTransfersMessage:v => 'There are ' + v.count + ' interrupted transfer(s). Resume now?',
        resumeTransfers:'Resume',
        removeFailedTransfer:'Remove transfer', removeFailedTransferTitle:'Remove failed transfer?',
        removeFailedTransferText:'This failure will be removed from the list.',
        failedTransfers:v => 'Failed transfers (' + v.count + ')',
        creatingUploadFolders:'Creating folders', readingUploadFolders:'Counting folders…',
        createdUploadFolders:v => v.done + '/' + v.total + ' folders ready',
        readingSavedDownload:v => 'Saved parts on disk · ' + v.read + ' / ' + v.total + ' read',
        verifyingDownload:'Verifying file integrity…',
        verifiedDownloadBytes:v => v.read + ' / ' + v.total + ' verified',
        simultaneousTransferRates:v => '↑ ' + v.upload + '  ·  ↓ ' + v.download,
        errorPrefix:'Error: ',
        selectedCount:v => v.count + (v.count === 1 ? ' selected' : ' selected'),
        download:'Download', downloadFolderAction:'Download folder', move:'Move', delete:'Delete', clearSelection:'Clear selection',
        open:'Open', preview:'Preview', uploadFiles:'Upload files', closeTab:'Close tab', closeOtherTabs:'Close other tabs',
        switchToGrid:'View as grid', switchToList:'View as list',
        uploadConflictTitle:'File already exists',
        uploadConflictMessage:v => '"' + v.name + '" already exists in ' + v.path + '.',
        uploadConflictDetails:v => {
            const total = (v.existing || 0) + (v.batch || 0);
            if (v.batch > 0 && v.existing > 0) return 'It already exists in the app and also in this upload selection.';
            if (v.batch > 0) return 'Another file in this upload selection has the same name and destination.';
            return total > 1 ? total + ' existing files use this name.' : 'A file with this name already exists.';
        },
        uploadConflictOverwrite:'Overwrite',
        uploadConflictKeepBoth:'Keep both',
        uploadConflictSkip:'Skip',
        uploadConflictCancel:'Cancel',
        previewDownloadQueued:v => 'Download queued: ' + v.name,
        uploadConflictApplyAll:'Do this for every conflict in this upload',
        rename:'Rename', addFavorite:'Add to favorites', removeFavorite:'Remove from favorites',
        sidebarTrash:'Trash', moveToTrash:'Move to trash', restore:'Restore', permanentDelete:'Delete permanently',
        trashConfirmTitle:'Move to trash?', trashConfirmMessage:v => v.count + ' item(s) can be restored from Trash.',
        alreadyTrashed:'This item is already in Trash. Use Shift+Delete to delete permanently.',
        trashEmptyTitle:'Trash is empty', trashEmptyHelp:'Items moved to Trash will appear here.',
        restoreTrash:'Restore all',
        emptyTrash:'Empty trash', emptyTrashTitle:'Empty the trash?', emptyTrashMessage:'All files, folders and versions in Trash will be permanently deleted. This action cannot be undone.',
        deleteFilesTitle:'Delete files?', deleteFilesMessage:v => v.count + ' item(s) will be permanently removed.',
        deleteFolderTitle:'Delete folder?', deleteFolderMessage:v => '"' + v.name + '" and every file inside it will be permanently removed.',
        deleting:'Deleting...', options:'Options', openFolder:v => 'Open folder ' + v.name,
        openPreview:v => 'Select file ' + v.name,
        settingsTitle:'Settings', appearance:'Appearance', language:'Language',
        theme:'Theme', system:'System', dark:'Dark', light:'Light', cardSize:'Card size',
        small:'Small', medium:'Medium', large:'Large', previews:'Thumbnails',
        videoPreviewQuality:'Video quality', videoPreviewLow:'480p', videoPreviewOriginal:'Original',
        videoPreviewQualityHelp:'Uses the 480p preview to load videos faster.',
        generateVideoPreviews:'Generate 480p video previews',
        generateVideoPreviewsHelp:'Disable to upload videos faster. Thumbnails and progressive playback remain available.',
        cancelFileUpload:'Cancel this file upload', cancellingFileUpload:'Cancelling...',
        videoPrefetch:'Video chunks to prefetch', videoPrefetchHelp:'RAM-only buffer. Zero disables prefetch; full downloads are not limited.',
        cache:'Cache', clearCache:'Clear cache', clearCacheHelp:'Clears thumbnails and previews saved on this device.',
        cacheSize:v => 'Current usage: ' + v.size,
        cacheCleared:'Cache cleared.',
        performance:'Performance', enableAnimations:'Enable animations',
        hardwareAcceleration:'Hardware acceleration', requiresRestart:'Restart the app to apply.',
        encryption:'File protection', encryptionMode:'Protection mode', encryptionStandard:'Standard', encryptionCustom:'Custom key',
        encryptionStandardHelp:'Managed automatically by Organessônium.', encryptionPassphrase:'Custom key passphrase',
        encryptionWarning:'Files protected with a custom key can only be recovered with that key. Store the recovery file safely.',
        encryptionConfirm:'I understand that losing the key prevents file recovery.', encryptionActivate:'Activate custom key',
        encryptionExport:'Export recovery key', encryptionImport:'Import key', encryptionReady:'A custom key is available on this device.',
        encryptionNotReady:'Configure or import a custom key.', encryptionExportTitle:'Export recovery key?',
        encryptionExportWarning:'Anyone with this file can access files protected by this key.',
        encryptionImportTitle:'Import recovery key?', encryptionImportWarning:'Import only a trusted recovery file.',
        encryptionUpdated:'New file protection updated.', encryptionProceed:'Continue',
        encryptionExported:'Recovery key exported.', encryptionImported:'Recovery key imported.',
        encryptionImportedLegacy:'Legacy recovery key imported. Export a new password-protected file.',
        recoveryPasswordExportTitle:'Protect the recovery key', recoveryPasswordExportMessage:'Choose a password with at least 8 characters and keep it separate from the file. This format is not yet compatible with Organessônium for Android.',
        recoveryPasswordImportTitle:'Recovery file password', recoveryPasswordImportMessage:'Enter the password used when this file was exported.',
        recoveryPasswordLabel:'Password', recoveryPasswordConfirmLabel:'Confirm password',
        recoveryPasswordRequired:'Enter the password.', recoveryPasswordTooShort:'Use at least 8 characters.',
        recoveryPasswordMismatch:'Passwords do not match.', recoveryPasswordAction:'Continue',
        enablePreviews:'Enable thumbnails', simultaneousPreviews:'Simultaneous thumbnails', uploads:'Uploads', simultaneousUploadFiles:'Simultaneous files', simultaneousUploadParts:'Simultaneous parts',
        forceUploadParallelism:'Force 16 workers (RAM up to 1 GiB)', forceUploadParallelismHelp:'Applies to running uploads and disables dynamic worker adjustment. The shared upload and download limit rises from 512 MiB to 1 GiB. Discord limits still apply.',
        forceDownloadParallelism:'Force 16 simultaneous parts',
        forceDownloadParallelismHelp:'Applies to running downloads and raises the shared limit from 512 MiB to 1 GiB. In-flight parts finish normally when disabled.',
        uploadingItems:v => v.count === 1 ? 'Uploading 1 item' : 'Uploading ' + v.count + ' items', startingUploads:'Starting uploads...', queuedUpload:'Waiting to upload', cancelUpload:'Cancel',
        uploadsFinalizing:v => 'Finalizing uploads ' + v.done + '/' + v.total,
        uploadsComplete:v => 'Uploads complete ' + v.done + '/' + v.total,
        uploadCompletedCount:v => v.done + '/' + v.total + ' complete',
        sendingProgress:v => 'Uploading ' + v.done + '/' + v.total + ' (' + v.speed + ')',
        downloadingProgress:v => 'Downloading ' + v.done + '/' + v.total + ' (' + v.speed + ')',
        transferEta:v => 'Estimated time remaining: ' + v.eta,
        downloads:'Downloads', downloadFolder:'Downloads folder',
        defaultDownloadFolder:'Default: Windows Downloads', dataFolder:'Data folder', dataFolderHelp:'Used on the next startup. Current data is copied without deleting anything.', choose:'Choose', connection:'Connection',
        network:'Network and proxy', proxyMode:'Connection mode', proxyModeAuto:'Automatic (use system settings)',
        proxyModeDisabled:'Disabled (direct connection)', proxyModeManual:'Manual',
        proxyModeHelp:'The proxy is used to talk to Discord. Change this if you are behind a firewall or corporate network.',
        proxyHost:'Proxy address', proxyPort:'Port', proxyProtocol:'Protocol',
        proxyProtocolAuto:'Detect automatically', proxyProtocolHttp:'HTTP', proxyProtocolHttps:'HTTPS (CONNECT)',
        proxyProtocolSocks5:'SOCKS5', proxyProtocolSocks4a:'SOCKS4a', proxyProtocolSocks4:'SOCKS4',
        proxyAuth:'Requires authentication', proxyUser:'Username', proxyPass:'Password',
        proxyPasswordSaved:'Password saved. Leave blank to keep it.',
        proxyTest:'Test proxy connection', proxyTesting:'Testing proxy connection...',
        proxyTestSuccess:'Connected successfully.',
        proxyTestDetected:'Connected successfully (detected protocol: {protocol}).',
        proxyTestFail:'Failed: {message}',
        reconnect:'Reconnect bot', saveSettings:'Save settings',
        logout:'Sign out', logoutLabel:'Sign out of the bot', logoutHelp:'Removes the token, IDs, and local app data.',
        logoutTitle:'Sign out of Organessônium?', logoutMessage:'The token, IDs, and local app data will be removed from this computer. WebView2 and logs will be kept.',
        settingsSaved:'Settings saved.',
        folderTitle:'New folder', folderName:'Folder name', cancel:'Cancel', create:'Create',
        customFolderColor:'Custom color', colorHex:'Hexadecimal', colorRgb:'RGB', colorApply:'Apply',
        moveTo:'Move to...', moveHere:'Move here',
        renameTitle:'Rename', renameName:'Name',
        noMatches:'No results found', filterHint:'Adjust the filters to see other items.', resetFilters:'Clear filters',
        creatingFolder:'Creating folder', folderPending:'Waiting for server confirmation', folderReady:'Folder synchronized',
        emptyTitle:'No files here', emptyHelp:'Drop or paste files, or click New.',
        clipboardFileFailed:'Could not prepare the file from the clipboard.',
        copyToClipboard:'Copy', pasteFromClipboard:'Paste',
        loaded:v => 'OK ' + v.count + ' file(s).', storageUsed:v => v.size + ' used',
        zoomOut:'Zoom out', zoomIn:'Zoom in', fitToScreen:'Fit to screen', close:'Close',
        previewErrorTitle:'Could not load preview',
        previewUnavailable:'Preview unavailable', unsupportedType:'This file does not have an available preview.',
        mediaSafeTitle:'Play media',
        mediaSafeMessage:'If the format is not supported by WebView2, open it in the system player.',
        mediaLoadError:'This format could not be played inside the app.',
        openExternal:'Open externally',
        quality:'Quality', preview480:'480p', fullQuality:'Full', previewDownloading:'Downloading preview...',
        videoMemoryFallback:'Releasing memory to try the 480p preview...',
        videoMemoryTitle:'Playback stopped to protect the application',
        videoMemoryStopped:'Playback was stopped to prevent the application from closing due to insufficient memory. Download the file or try another video.',
        previewCache:'Loading from cache',
        previewLocating:'Locating preview parts...', previewDownloadGeneric:'Downloading file for preview',
        previewDownload480:'Downloading 480p preview', previewDownloadFull:'Downloading full quality',
        pdfLoading:'Loading pages...', pdfProgress:v => 'Loading page ' + v.current + ' of ' + v.total,
        pdfLoaded:v => 'Loaded ' + v.current + ' of ' + v.total + ' pages',
        filesTab:'Files', markdownEditor:'Markdown editor', markdownPreview:'Markdown preview', markdownSeeMore:'View more in editor',
        editorBold:'Bold', editorItalic:'Italic', editorHeading:'Heading',
        editorList:'List', editorOrderedList:'Numbered list', editorQuote:'Quote',
        editorCode:'Code', editorLink:'Link', editorImage:'Image', editorReady:'Editing Markdown',
        editorDocument:'Document', editorFormat:'Format', editorInsert:'Insert',
        editorView:'View', editorRaw:'Raw Markdown', editorRich:'Visual editor',
        editorZoom:'Zoom', editorZoomReset:'Reset zoom',
        editorTable:'Table', editorInsertTable:'Insert table',
        editorTableRows:'Rows (including header)', editorTableColumns:'Columns',
        editorFind:'Find', editorFindPlaceholder:'Find in document...', editorFindNoResults:'No results',
        editorReplace:'Find and replace', editorReplacePlaceholder:'Replace with...',
        editorReplaceCurrent:'Replace', editorReplaceAll:'Replace all',
        editorAutosave:'Autosave', editorSaving:'Saving...', editorSaved:'Saved now',
        editorUnsaved:'Unsaved changes', editorSaveError:'Save failed',
        editorInsertLink:'Insert link', editorLinkText:'Text', editorLinkUrl:'URL', editorInsert:'Insert',
        editorLinkInvalid:'Use only http, https or mailto links.', editorImageInvalid:'Use only http or https images.',
        editorInsertImage:'Insert image', editorImageLocal:'PC', editorImageDrive:'Drive', editorImageUrl:'URL',
        editorImageLocalHelp:'Choose a local image to attach to the same Markdown post.',
        editorImageDriveHelp:'Choose an image already saved in the app.', editorImageUrlLabel:'Image URL',
        editorImageAlt:'Alt text', editorChooseImage:'Choose image',
        editorNoImages:'No images saved in the app.', editorUploadingImage:'Uploading image...',
        editorPasteImage:'Pasting image...',
        archiveTitle:'Compressed file', archiveTooLarge:v => 'File is too large to list here (' + v.size + ').',
        archiveUnsupported:'This compressed format cannot be listed in the preview.',
        archiveEmpty:'No items found in this file.',
        archiveItems:v => v.count + ' item(s)',
        archiveShowing:v => 'Showing ' + v.shown + ' of ' + v.total + ' item(s).'
    }
};

Object.assign(I18N['pt-BR'], {
    "settingsIntro": "Personalize a interface e escolha como seus arquivos são enviados, baixados e protegidos.",
    "settingsCategories": "Categorias de configurações",
    "settingsApplication": "Aplicativo",
    "settingsAbout": "Sobre",
    "aboutVersion": v => 'Versão ' + v.version,
    "aboutPrivacy": "Política de privacidade",
    "aboutRepository": "Projeto no GitHub",
    "aboutProfile": "Perfil de Matehfields no GitHub",
    "settingsStorage": "Armazenamento local",
    "settingsStartup": "Inicialização e segundo plano",
    "settingsDiagnostics": "Diagnóstico",
    "encryptionTab": "Proteção",
    "account": "Conta",
    "simultaneousDownloadParts": "Partes simultâneas",
    "encryptionCurrent": "Proteção atual",
    "encryptionStandardActive": "Proteção padrão ativa",
    "encryptionCustomActive": "Chave personalizada ativa",
    "encryptionMissingKey": "Chave personalizada não disponível",
    "encryptionStandardDetail": "Os próximos uploads são criptografados automaticamente pelo app.",
    "encryptionCustomDetail": "Os próximos uploads usam a chave personalizada deste dispositivo.",
    "encryptionMissingDetail": "Importe ou configure a chave para continuar usando este modo.",
    "encryptionCustomDescription": "Você guarda a chave de acesso aos arquivos.",
    "encryptionNewUploads": "A escolha vale para os próximos uploads. Os arquivos existentes mantêm sua proteção.",
    "encryptionInUse": "Em uso",
    "encryptionActive": "Ativa",
    "encryptionNeedsSetup": "Configuração necessária",
    "encryptionKeySetup": "Sua chave personalizada",
    "encryptionKeySaved": "Chave salva neste dispositivo",
    "encryptionKeyAbsent": "Nenhuma chave configurada",
    "encryptionKeyUse": "Usar chave salva",
    "encryptionKeyIsActive": "Chave em uso",
    "encryptionKeyApply": "Aplicar chave personalizada",
    "settingEnabled": "Ativado",
    "settingDisabled": "Desativado",
    "settingsDescAppearance": "Idioma, tema, cores e tamanho dos cards.",
    "settingsDescPreview": "Miniaturas dos arquivos, visualização de imagens e vídeos e cache local.",
    "settingsDescPerformance": "Animações e uso do hardware na interface.",
    "settingsDescUploads": "Prévia de vídeo e quantidade de arquivos e partes enviados ao mesmo tempo.",
    "settingsDescEncryption": "Escolha quem gerencia a chave usada nos próximos uploads.",
    "settingsDescDownloads": "Paralelismo e destino dos arquivos baixados.",
    "settingsDescNetwork": "Configure a conexão do app com o Discord.",
    "settingsDescStartup": "Escolha como o app inicia e se comporta ao fechar.",
    "settingsDescStorage": "Local usado para configurações, índices e caches do aplicativo.",
    "settingsDescDiagnostics": "Informações técnicas para investigar falhas e tempos de resposta.",
    "settingsDescAccount": "Gerencie a sessão conectada neste dispositivo."
});
Object.assign(I18N.en, {
    "settingsIntro": "Personalize the interface and choose how your files are uploaded, downloaded and protected.",
    "settingsCategories": "Settings categories",
    "settingsApplication": "Application",
    "settingsAbout": "About",
    "aboutVersion": v => 'Version ' + v.version,
    "aboutPrivacy": "Privacy policy",
    "aboutRepository": "Project on GitHub",
    "aboutProfile": "Matehfields on GitHub",
    "settingsStorage": "Local storage",
    "settingsStartup": "Startup and background",
    "settingsDiagnostics": "Diagnostics",
    "encryptionTab": "Protection",
    "account": "Account",
    "simultaneousDownloadParts": "Simultaneous parts",
    "encryptionCurrent": "Current protection",
    "encryptionStandardActive": "Standard protection active",
    "encryptionCustomActive": "Custom key active",
    "encryptionMissingKey": "Custom key unavailable",
    "encryptionStandardDetail": "New uploads are encrypted automatically by the app.",
    "encryptionCustomDetail": "New uploads use the custom key on this device.",
    "encryptionMissingDetail": "Import or configure the key to continue using this mode.",
    "encryptionCustomDescription": "You keep the key that grants access to your files.",
    "encryptionNewUploads": "This choice applies to new uploads. Existing files keep their protection.",
    "encryptionInUse": "In use",
    "encryptionActive": "Active",
    "encryptionNeedsSetup": "Setup required",
    "encryptionKeySetup": "Your custom key",
    "encryptionKeySaved": "Key saved on this device",
    "encryptionKeyAbsent": "No key configured",
    "encryptionKeyUse": "Use saved key",
    "encryptionKeyIsActive": "Key in use",
    "encryptionKeyApply": "Apply custom key",
    "settingEnabled": "On",
    "settingDisabled": "Off",
    "settingsDescAppearance": "Language, theme, colors and card size.",
    "settingsDescPreview": "File thumbnails, image and video viewing, and local cache.",
    "settingsDescPerformance": "Animations and hardware usage in the interface.",
    "settingsDescUploads": "Video previews and simultaneous files and parts.",
    "settingsDescEncryption": "Choose who manages the key for new uploads.",
    "settingsDescDownloads": "Parallel downloads and destination folder.",
    "settingsDescNetwork": "Configure how the app connects to Discord.",
    "settingsDescStartup": "Choose how the app starts and behaves when closed.",
    "settingsDescStorage": "Storage location for settings, indexes and app caches.",
    "settingsDescDiagnostics": "Technical information for investigating failures and response times.",
    "settingsDescAccount": "Manage the session connected on this device."
});

const $ = id => document.getElementById(id);
const libraryPageSize = 100;
let libraryPageKey = '', libraryVisibleLimit = libraryPageSize, libraryItemCount = 0;
let libraryRenderSignature = '', libraryPagingFrame = 0;
let activeSettingsCategory = 'appearance', encryptionSelection = null;
const filesGrid   = $('files-grid'),   filesList      = $('files-list'),
    emptyState  = $('empty-state'),  statusText     = $('status-text'),
    statusLoader= $('status-loader'),storageDisp    = $('storage-display'),
    serverItemCount = $('server-item-count'),
    opsPanel    = $('ops-panel'),    opsList        = $('ops-list'),
    sortMenu    = $('sort-menu'),    typeFilterMenu = $('type-filter-menu'), dateFilterMenu = $('date-filter-menu'), ctxMenu = $('ctx-menu'),
    dragOverlay = $('drag-overlay'),
    settingsPanel=$('settings-panel'),
    folderOverlay=$('folder-overlay'), folderInput   =$('folder-name-input'),
    confirmOverlay=$('confirm-overlay'), uploadConflictOverlay=$('upload-conflict-overlay'),
    moveOverlay = $('move-overlay'), moveTree       = $('move-tree'),
    pathCrumbs  = $('path-crumbs'), currentFolderTitle = $('current-folder-title'), currentFolderName = $('current-folder-name'),
    btnBack     = $('btn-back'),     btnForward     = $('btn-forward'),
    previewOverlay=$('preview-overlay'), previewDownloadNotice=$('preview-download-notice');

function getInitialLanguage() {
    const lang = String((navigator.languages && navigator.languages[0]) || navigator.language || '').toLowerCase();
    return lang.startsWith('pt') ? 'pt-BR' : 'en';
}

function detectBrowserTheme() {
    try {
        return window.matchMedia && window.matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark';
    } catch (_) {
        return 'dark';
    }
}

try {
    const colorSchemeQuery = window.matchMedia && window.matchMedia('(prefers-color-scheme: light)');
    if (colorSchemeQuery) {
        const onColorSchemeChange = () => {
            systemPreferences.theme = detectBrowserTheme();
            if (settings.theme === 'system') applyTheme('system');
        };
        if (colorSchemeQuery.addEventListener) colorSchemeQuery.addEventListener('change', onColorSchemeChange);
        else if (colorSchemeQuery.addListener) colorSchemeQuery.addListener(onColorSchemeChange);
    }
} catch (_) {}

function resolveLanguage(value = settings.language) {
    if (value === 'system') return systemPreferences.language === 'pt-BR' ? 'pt-BR' : 'en';
    return value === 'pt-BR' ? 'pt-BR' : 'en';
}

function resolveTheme(value = settings.theme) {
    if (value === 'system') return systemPreferences.theme === 'light' ? 'light' : 'dark';
    return value === 'light' ? 'light' : 'dark';
}

function languageDisplay(value = settings.language) {
    const resolved = resolveLanguage(value);
    const name = resolved === 'pt-BR' ? 'Português' : 'English';
    return value === 'system' ? t('system') + ' (' + name + ')' : name;
}

function t(key, vars = {}) {
    const lang = resolveLanguage();
    const value = (I18N[lang] && I18N[lang][key]) || I18N['pt-BR'][key] || key;
    const text = typeof value === 'function' ? value(vars) : value;
    return String(text).replace(/\{(\w+)}/g, (_, k) => vars[k] == null ? '' : vars[k]);
}

function sortLabel(mode) {
    return t(SORT_LABEL_KEYS[mode] || 'sortName');
}

const TYPE_FILTER_LABEL_KEYS = {
    all:'filterAll', folders:'filterFolders', images:'filterImages', videos:'filterVideos', audio:'filterAudio',
    documents:'filterDocuments', archives:'filterArchives', other:'filterOther'
};
const DATE_FILTER_LABEL_KEYS = { all:'filterAnyDate', today:'filterToday', '7':'filterLast7Days', '30':'filterLast30Days' };

$('reset-empty-filters').addEventListener('click', () => {
    typeFilter = dateFilter = 'all';
    updateFilterLabels();
    render();
});

function updateFilterLabels() {
    const typeLabel = $('type-filter-label');
    if (typeLabel) typeLabel.textContent = t(typeFilter === 'all' ? 'filterType' : (TYPE_FILTER_LABEL_KEYS[typeFilter] || 'filterType'));
    const dateLabel = $('date-filter-label');
    if (dateLabel) dateLabel.textContent = t(dateFilter === 'all' ? 'filterModified' : (DATE_FILTER_LABEL_KEYS[dateFilter] || 'filterModified'));
    document.querySelectorAll('#type-filter-menu [data-type-filter]').forEach(btn => {
        const key = TYPE_FILTER_LABEL_KEYS[btn.dataset.typeFilter];
        if (key) btn.textContent = t(key);
        btn.classList.toggle('active', btn.dataset.typeFilter === typeFilter);
    });
    document.querySelectorAll('#date-filter-menu [data-date-filter]').forEach(btn => {
        const key = DATE_FILTER_LABEL_KEYS[btn.dataset.dateFilter];
        if (key) btn.textContent = t(key);
        btn.classList.toggle('active', btn.dataset.dateFilter === dateFilter);
    });
}

function setText(id, key) {
    const el = $(id);
    if (el) el.textContent = t(key);
}

function setA11y(id, key) {
    const el = $(id);
    if (!el) return;
    const label = t(key);
    el.setAttribute('aria-label', label);
    if (!el.textContent.trim()) el.title = label;
}

function applyI18n() {
    document.documentElement.lang = resolveLanguage();
    document.title = t('appTitle');
    const langSelect = $('setting-language');
    if (langSelect) langSelect.value = settings.language;
    if ($('language-current')) $('language-current').textContent = languageDisplay();
    document.querySelectorAll('#language-menu [data-language]').forEach(btn => {
        btn.setAttribute('aria-selected', btn.dataset.language === settings.language ? 'true' : 'false');
        if (btn.dataset.language === 'system') btn.textContent = t('system');
    });
    const search = $('search-input');
    if (search) {
        search.placeholder = t('searchPlaceholder');
        search.setAttribute('aria-label', search.placeholder);
        $('library-search-clear').setAttribute('aria-label', t('searchClear'));
        $('library-search-clear').title = t('searchClear');
        $('library-search-results').setAttribute('aria-label', t('searchResults'));
    }

    setA11y('btn-back', 'back');
    setA11y('btn-forward', 'forward');
    setA11y('btn-grid', 'gridView');
    setA11y('btn-list', 'listView');
    setA11y('btn-refresh', 'refresh');
    setA11y('btn-settings', 'settings');
    setA11y('background-activity-close', 'close');
    setText('sidebar-new-text', 'sidebarNew');
    setA11y('btn-sidebar-new', 'sidebarNew');
    setText('sidebar-new-folder-text', 'sidebarNewFolder');
    setText('sidebar-new-markdown-text', 'sidebarNewMarkdown');
    setText('sidebar-upload-files-text', 'sidebarUploadFiles');
    setText('sidebar-upload-folder-text', 'sidebarUploadFolders');
    setText('sidebar-files-text', 'sidebarFiles');
    setA11y('sidebar-files', 'sidebarFiles');
    setText('sidebar-favorites-text', 'sidebarFavorites');
    setA11y('sidebar-favorites', 'sidebarFavorites');
    setText('sidebar-devices-text', 'sidebarDevices');
    setA11y('sidebar-devices', 'sidebarDevices');
    setText('sidebar-trash-text', 'sidebarTrash');
    setText('empty-trash-label', 'emptyTrash');
    setText('restore-trash-label', 'restoreTrash');
    setA11y('sidebar-trash', 'sidebarTrash');
    setText('sel-restore-text', 'restore');
    setText('ctx-restore-text', 'restore');
    setText('server-items-label', 'sidebarItemSuffix');
    setText('sidebar-settings-text', 'settings');
    setA11y('sidebar-settings', 'settings');
    updateFilterLabels();
    $('sort-label').textContent = sortLabel(sortMode);
    setA11y('preview-zoom-out', 'zoomOut');
    setA11y('preview-zoom-in', 'zoomIn');
    setA11y('preview-zoom-reset', 'fitToScreen');
    setA11y('preview-more', 'options');
    setA11y('preview-dl', 'download');
    setA11y('preview-close', 'close');

    document.querySelectorAll('#sort-menu [data-sort]').forEach(btn => {
        const key = {
            'name-asc':'sortNameAsc', 'name-desc':'sortNameDesc',
            'size-desc':'sortSizeDesc', 'size-asc':'sortSizeAsc',
            'date-desc':'sortDateDesc', 'date-asc':'sortDateAsc'
        }[btn.dataset.sort];
        btn.textContent = t(key);
    });

    setText('sel-download-text', 'download');
    setText('sel-move-text', 'move');
    setText('sel-delete-text', 'delete');
    setText('ctx-copy-text', 'makeCopy');
    setText('ctx-copy-clipboard-text', 'copyToClipboard');
    setText('ctx-paste-clipboard-text', 'pasteFromClipboard');
    setText('ctx-info-text', 'viewInformation');
    setText('ctx-versions-text', 'versions');
    setText('ctx-move-text', 'move');
    setText('ctx-rename-text', 'rename');
    setText('ctx-delete-text', 'delete');
    setText('ctx-new-folder-text', 'newFolder');
    setText('ctx-upload-text', 'uploadFiles');
    setText('ctx-upload-folder-text', 'uploadFolder');
    setText('ctx-refresh-text', 'refresh');
    setText('ctx-grid-text', 'switchToGrid');
    setText('ctx-list-text', 'switchToList');
    setText('ctx-clear-text', 'clearSelection');
    setText('ctx-settings-text', 'settings');
    setText('ctx-close-tab-text', 'closeTab');
    setText('ctx-close-others-text', 'closeOtherTabs');
    setA11y('sel-clear', 'clearSelection');
    setText('empty-title', 'emptyTitle');
    setText('empty-help', 'emptyHelp');
    setText('settings-title', 'settingsTitle');
    setText('settings-appearance-title', 'appearance');
    setText('setting-language-label', 'language');
    setText('setting-theme-label', 'theme');
    setText('theme-system-text', 'system');
    setText('theme-dark-text', 'dark');
    setText('theme-light-text', 'light');
    setText('setting-card-size-label', 'cardSize');
    setText('card-size-small-text', 'small');
    setText('card-size-medium-text', 'medium');
    setText('card-size-large-text', 'large');
    setText('settings-preview-title', 'previews');
    setText('setting-preview-label', 'enablePreviews');
    setText('setting-preview-threads-label', 'simultaneousPreviews');
    setText('setting-video-preview-quality-label', 'videoPreviewQuality');
    setText('video-preview-low-text', 'videoPreviewLow');
    setText('video-preview-original-text', 'videoPreviewOriginal');
    setText('setting-video-preview-quality-help', 'videoPreviewQualityHelp');
    setText('setting-generate-video-previews-label', 'generateVideoPreviews');
    setText('setting-generate-video-previews-help', 'generateVideoPreviewsHelp');
    setText('setting-video-prefetch-label', 'videoPrefetch');
    setText('setting-video-prefetch-help', 'videoPrefetchHelp');
    setText('setting-cache-label', 'cache');
    setText('setting-cache-help', 'clearCacheHelp');
    setText('btn-clear-cache', 'clearCache');
    setText('settings-performance-title', 'performance');
    setText('setting-animations-label', 'enableAnimations');
    setText('setting-hardware-label', 'hardwareAcceleration');
    setText('setting-hardware-help', 'requiresRestart');
    setText('settings-encryption-title', 'encryption');
    setText('setting-encryption-mode-label', 'encryptionMode');
    setText('encryption-standard-name', 'encryptionStandard');
    setText('encryption-custom-name', 'encryptionCustom');
    setText('setting-encryption-standard-help', 'encryptionStandardHelp');
    setText('setting-custom-passphrase-label', 'encryptionPassphrase');
    setText('setting-custom-key-warning', 'encryptionWarning');
    setText('btn-configure-custom-key', 'encryptionActivate');
    setText('btn-export-custom-key', 'encryptionExport');
    setText('btn-import-custom-key', 'encryptionImport');
    setText('settings-uploads-title', 'uploads');
    setText('setting-upload-files-label', 'simultaneousUploadFiles');
    setText('setting-upload-threads-label', 'simultaneousUploadParts');
    setText('setting-force-upload', 'forceUploadParallelism');
    setText('setting-force-upload-help', 'forceUploadParallelismHelp');
    setText('setting-force-download', 'forceDownloadParallelism');
    setText('setting-force-download-help', 'forceDownloadParallelismHelp');
    setText('settings-downloads-title', 'downloads');
    setText('setting-dlpath-label', 'downloadFolder');
    const windows = (window.organessoniumHost?.platform ?? 'win32') === 'win32';
    $('setting-dlpath').placeholder = windows ? t('defaultDownloadFolder') :
        (document.documentElement.lang === 'en' ? 'Default: Downloads' : 'Padrão: Downloads');
    setText('setting-datapath-label', 'dataFolder');
    setText('setting-datapath-help', 'dataFolderHelp');
    setText('btn-choose-dl', 'choose');
    setText('btn-choose-tmp', 'choose');
    setText('btn-choose-data', 'choose');
    setText('settings-connection-title', 'account');
    setText('settings-network-title', 'network');
    setText('setting-proxy-mode-label', 'proxyMode');
    setText('setting-proxy-mode-help', 'proxyModeHelp');
    setText('setting-proxy-host-label', 'proxyHost');
    setText('setting-proxy-port-label', 'proxyPort');
    setText('setting-proxy-protocol-label', 'proxyProtocol');
    setText('setting-proxy-auth-label', 'proxyAuth');
    setText('setting-proxy-user-label', 'proxyUser');
    setText('setting-proxy-pass-label', 'proxyPass');
    setText('btn-test-proxy', 'proxyTest');
    const proxyModeOptions = document.querySelectorAll('#setting-proxy-mode option');
    proxyModeOptions[0].textContent = t('proxyModeAuto');
    proxyModeOptions[1].textContent = t('proxyModeDisabled');
    proxyModeOptions[2].textContent = t('proxyModeManual');
    const proxyProtocolOptions = document.querySelectorAll('#setting-proxy-protocol option');
    proxyProtocolOptions[0].textContent = t('proxyProtocolAuto');
    proxyProtocolOptions[1].textContent = t('proxyProtocolHttp');
    proxyProtocolOptions[2].textContent = t('proxyProtocolHttps');
    proxyProtocolOptions[3].textContent = t('proxyProtocolSocks5');
    proxyProtocolOptions[4].textContent = t('proxyProtocolSocks4a');
    proxyProtocolOptions[5].textContent = t('proxyProtocolSocks4');
    setText('btn-reconnect', 'reconnect');
    setText('setting-logout-label', 'logoutLabel');
    setText('setting-logout-help', 'logoutHelp');
    setText('btn-logout', 'logout');
    setText('btn-save-settings', 'saveSettings');
    setText('folder-modal-title', 'folderTitle');
    setText('folder-cancel', 'cancel');
    setText('folder-confirm', 'create');
    setText('folder-color-title', 'customFolderColor');
    setText('folder-color-hex-label', 'colorHex');
    setText('folder-color-rgb-label', 'colorRgb');
    setText('folder-color-cancel', 'cancel');
    setText('folder-color-apply', 'colorApply');
    setText('move-modal-title', 'moveTo');
    setText('move-cancel', 'cancel');
    setText('move-confirm', 'moveHere');
    setText('rename-modal-title', 'renameTitle');
    setText('rename-cancel', 'cancel');
    setText('rename-confirm', 'rename');
    setText('confirm-cancel', 'cancel');
    setText('confirm-ok', 'delete');
    setText('upload-conflict-title', 'uploadConflictTitle');
    setText('upload-conflict-skip', 'uploadConflictSkip');
    setText('upload-conflict-keep', 'uploadConflictKeepBoth');
    setText('upload-conflict-overwrite', 'uploadConflictOverwrite');
    setText('upload-conflict-apply-text', 'uploadConflictApplyAll');
    setText('editor-link-title', 'editorInsertLink');
    setText('editor-table-title', 'editorInsertTable');
    setText('editor-table-rows-label', 'editorTableRows');
    setText('editor-table-columns-label', 'editorTableColumns');
    setText('editor-table-cancel', 'cancel');
    setText('editor-table-confirm', 'editorInsert');
    setText('editor-link-text-label', 'editorLinkText');
    setText('editor-link-url-label', 'editorLinkUrl');
    setText('editor-link-cancel', 'cancel');
    setText('editor-link-confirm', 'editorInsert');
    setText('editor-image-title', 'editorInsertImage');
    setText('editor-image-tab-local', 'editorImageLocal');
    setText('editor-image-tab-drive', 'editorImageDrive');
    setText('editor-image-tab-url', 'editorImageUrl');
    setText('editor-image-local-help', 'editorImageLocalHelp');
    setText('editor-image-drive-help', 'editorImageDriveHelp');
    setText('editor-image-url-label', 'editorImageUrlLabel');
    setText('editor-image-alt-label', 'editorImageAlt');
    setText('editor-image-local-choose-text', 'editorChooseImage');
    setText('editor-image-cancel', 'cancel');
    setText('editor-image-confirm', 'editorInsert');
    if ($('folder-name-input')) $('folder-name-input').placeholder = t('folderName');
    if ($('rename-name-input')) $('rename-name-input').placeholder = t('renameName');
    updateSelectionUI();
    refreshOpsTitle();
    syncSidebarChrome();
    refreshSidebarSummary();
    renderLibraryAudit();
    refreshOpenEditorsI18n();
    syncSettingsPageLanguage();
}

function syncMotionPreference() {
    document.documentElement.setAttribute('data-motion', settings.animationsEnabled === false ? 'reduced' : 'full');
}

function motionMs(ms) {
    return settings.animationsEnabled === false ? 0 : ms;
}

function setLanguage(value) {
    settings.language = value === 'system' || value === 'pt-BR' ? value : 'en';
    const select = $('setting-language');
    if (select) select.value = settings.language;
    try { localStorage.setItem('organessonium.lang', settings.language); } catch (_) {}
    applyI18n();
    syncAccentControls();
    render();
    queueSettingsSave();
}

function closeLanguageMenu() {
    const menu = $('language-menu');
    const box = $('language-select');
    if (menu) menu.classList.add('hidden');
    if (box) box.setAttribute('aria-expanded', 'false');
}

function toggleLanguageMenu() {
    const menu = $('language-menu');
    const box = $('language-select');
    if (!menu || !box) return;
    const open = menu.classList.toggle('hidden') === false;
    box.setAttribute('aria-expanded', open ? 'true' : 'false');
}

function formatServerCount(value) {
    const count = Number(value);
    if (!Number.isFinite(count) || count < 0) return '0';
    return new Intl.NumberFormat(resolveLanguage() === 'pt-BR' ? 'pt-BR' : 'en-US').format(Math.floor(count));
}

function refreshSidebarSummary() {
    const phase = serialReadPhase;
    const itemCount = Number.isFinite(libraryFileCount) && Number.isFinite(libraryFolderCount)
        ? libraryFileCount + libraryFolderCount : null;
    const hasSnapshot = Number.isFinite(libraryTotalBytes) && itemCount !== null;
    const useSubtotal = phase === 'local' || (phase === 'remote' && !hasSnapshot);
    const bytes = useSubtotal ? serialReadSubtotal?.bytes : libraryTotalBytes;
    const items = useSubtotal ? serialReadSubtotal?.items : itemCount;
    const hasBytes = Number.isFinite(bytes);
    if (storageDisp) {
        storageDisp.textContent = hasBytes ? fmtSize(bytes) : '…';
        storageDisp.classList.toggle('summary-placeholder', !hasBytes);
    }
    if (serverItemCount) {
        serverItemCount.textContent = Number.isFinite(items) ? formatServerCount(items) : '…';
    }
    $('sidebar-storage-title').textContent = t(phase === 'local' ? 'serialReadLocal' : 'sidebarStorage');
    $('server-read-status').classList.toggle('hidden', phase !== 'local');
}

function renderLibraryAudit() {
    const progress = libraryAuditProgress;
    const phase = progress?.phase || 'idle';
    const active = phase === 'reading' || phase === 'repairing';
    const label = {
        idle:'libraryAuditIdle', reading:'libraryAuditReading', repairing:'libraryAuditRepairing',
        done:'libraryAuditDone', error:'libraryAuditError'
    }[phase] || 'libraryAuditIdle';
    $('library-audit-status').textContent = t(label);
    const button = $('btn-library-audit');
    button.disabled = active;
    button.textContent = t(progress && !active ? 'libraryAuditAgain' : 'libraryAuditStart');
    const bar = $('library-audit-bar');
    bar.classList.toggle('hidden', !active);
    if (phase === 'reading' && progress.totalFolders > 0) {
        bar.max = progress.totalFolders;
        bar.value = progress.foldersRead;
    } else bar.removeAttribute('value');
    const count = $('library-audit-count');
    const result = $('library-audit-result');
    count.classList.toggle('hidden', !progress);
    result.classList.toggle('hidden', !progress || phase === 'reading');
    if (progress) {
        count.textContent = t('libraryAuditCount', {
            items:formatServerCount(progress.itemsFound),
            folders:formatServerCount(progress.foldersRead) + '/' + formatServerCount(progress.totalFolders)
        });
        result.textContent = t('libraryAuditResult', {
            repaired:formatServerCount(progress.repaired), pending:formatServerCount(progress.pending)
        });
    }
}

function syncSidebarChrome() {
    document.body.classList.toggle('sidebar-collapsed', sidebarCollapsed);
    const button = $('btn-sidebar-toggle');
    if (!button) return;
    const label = t(sidebarCollapsed ? 'sidebarExpand' : 'sidebarCollapse');
    button.innerHTML = icon(sidebarCollapsed ? 'left_panel_open' : 'left_panel_close', 18);
    button.title = label;
    button.setAttribute('aria-label', label);
    button.setAttribute('aria-expanded', sidebarCollapsed ? 'false' : 'true');
    if (typeof syncSidebarSelection === 'function') syncSidebarSelection();
    scheduleNativeTitleBarDragRegion();
}

function titleBarMetric(value, fallback) {
    const number = Number(value);
    return Number.isFinite(number) && number >= 0 ? Math.round(number) : fallback;
}

function scheduleNativeTitleBarDragRegion(delay = 200) {
    if (!nativeTitleBarMetrics.enabled) return;
    if (nativeTitleBarDragTimer) window.clearTimeout(nativeTitleBarDragTimer);
    nativeTitleBarDragTimer = window.setTimeout(() => {
        nativeTitleBarDragTimer = 0;
        if (!window.bridge || typeof window.bridge.setTitleBarDragRegion !== 'function') return;
        const rectangles = [];
        const addHeaderGap = (header, actions, leadingButton) => {
            const headerRect = header?.getBoundingClientRect();
            const actionsRect = actions?.getBoundingClientRect();
            const left = leadingButton?.getBoundingClientRect().right ?? headerRect?.left;
            if (!headerRect || !actionsRect || headerRect.height <= 0 || actionsRect.left <= left) return;
            rectangles.push(
                Math.ceil(left),
                Math.round(headerRect.top),
                Math.max(0, Math.floor(actionsRect.left) - Math.ceil(left)),
                Math.round(headerRect.height));
        };

        if (!previewOverlay.classList.contains('hidden')) {
            addHeaderGap(document.querySelector('.preview-topbar'), document.querySelector('.preview-topbar-actions'), $('preview-close'));
            window.bridge.setTitleBarDragRegion(...rectangles);
            return;
        }
        const region = $('titlebar-drag-region');
        if (!region) return;
        const rect = region.getBoundingClientRect();
        const topbar = region.closest('.topbar');
        const topbarRect = topbar?.getBoundingClientRect();
        if (rect.width > 0 && topbarRect && topbarRect.height > 0) {
            rectangles.push(
                Math.round(rect.left),
                Math.round(topbarRect.top),
                Math.round(rect.width),
                Math.round(topbarRect.height));
        }

        const sidebarBrand = $('sidebar-brand');
        const sidebarRect = sidebarBrand?.getBoundingClientRect();
        if (!sidebarCollapsed && sidebarRect && sidebarRect.width > 0 && topbarRect && topbarRect.height > 0) {
            rectangles.push(
                Math.round(sidebarRect.left),
                Math.round(topbarRect.top),
                Math.round(sidebarRect.width),
                Math.round(topbarRect.height));
        }

        if (rectangles.length > 0) window.bridge.setTitleBarDragRegion(...rectangles);
    }, delay);
}

window._onNativeTitleBarMetrics = metrics => {
    const value = metrics || {};
    nativeTitleBarMetrics = {
        enabled: value.enabled === true,
        leftInset: titleBarMetric(value.leftInset, 0),
        rightInset: titleBarMetric(value.rightInset, 0),
        height: titleBarMetric(value.height, 48) || 48
    };
    document.documentElement.dataset.integratedTitlebar = nativeTitleBarMetrics.enabled ? 'true' : 'false';
    document.documentElement.style.setProperty('--native-titlebar-left-inset', nativeTitleBarMetrics.leftInset + 'px');
    document.documentElement.style.setProperty('--native-titlebar-right-inset', nativeTitleBarMetrics.rightInset + 'px');
    document.documentElement.style.setProperty('--native-titlebar-height', nativeTitleBarMetrics.height + 'px');
    scheduleNativeTitleBarDragRegion();
};

function toggleSidebar() {
    sidebarCollapsed = !sidebarCollapsed;
    try { localStorage.setItem('organessonium.sidebarCollapsed', sidebarCollapsed ? 'true' : 'false'); } catch (_) {}
    syncSidebarChrome();
}

function restoreSidebarState() {
    try { sidebarCollapsed = localStorage.getItem('organessonium.sidebarCollapsed') === 'true'; } catch (_) {}
    syncSidebarChrome();
}

function showTransfers() {
    opsPanel.classList.remove('hidden');
    $('sidebar-files')?.classList.remove('active');
    $('sidebar-files')?.removeAttribute('aria-current');
}

function showFilesWorkspace() {
    activateWorkspaceTab('files');
    setActiveLibraryView('files');
    if (currentPath !== '/') navigate('/');
    else render();
}

function setActiveLibraryView(view) {
    const changed = activeLibraryView !== view;
    if (changed) resetWorkspaceSelection();
    activeLibraryView = view;
    const createButton = $('btn-sidebar-new');
    if (createButton) {
        createButton.disabled = view !== 'files';
        createButton.setAttribute('aria-disabled', createButton.disabled ? 'true' : 'false');
    }
    if (view !== 'files') closeSidebarNewMenu();
    ['files','favorites','devices','trash'].forEach(name => {
        const item = $('sidebar-' + name);
        item?.classList.toggle('active', name === view);
        if (name === view) item?.setAttribute('aria-current', 'page');
        else item?.removeAttribute('aria-current');
    });
    syncSidebarSelection();
    if (changed) animateWorkspaceContent($('main-area'));
    syncWorkspaceFileInput();
}

function showFavoritesWorkspace(force = false) {
    activateWorkspaceTab('files');
    setActiveLibraryView('favorites');
    if (!favoritesLoaded) folderLoadingPath = '/@favorites';
    render();
    if (force || !favoritesLoaded) window.bridge.loadFavorites(force);
}

function showTrashWorkspace() {
    activateWorkspaceTab('files');
    navigate('/@trash');
}

function showDevicesWorkspace(force = false) {
    activateWorkspaceTab('files');
    setActiveLibraryView('devices');
    currentPath = '/@synchronized';
    if (!devicesLoaded) folderLoadingPath = currentPath;
    historyBack = [];
    historyForward = [];
    render();
    if (force || !devicesLoaded) window.bridge.loadSynchronizedDevices(force);
}

// ─── Java → JS ────────────────────────────────────────────────────────────────
window.onBridgeReady = () => {
    loadSettings();
    syncWorkspaceFileInput();
    setStatus(t('loading'), true);
    window.bridge.loadApps();
};

function appIdentityKey(app) {
    if (app && app.type !== 'folder' && app.fileId) return 'file:' + app.fileId;
    if (app && app.threadId) return 'thread:' + app.threadId;
    if (app && app.fileId) return 'file:' + app.fileId;
    if (app && app.folderId) return 'folder:' + app.folderId;
    return 'metadata:' + ((app && app.metadataMessageId) || '');
}

let confirmedApps = new Map(), confirmedFavorites = [], confirmedDevices = [];
let pendingLibraryChanges = [];
let selectionEntries = null;

function replaceConfirmedApps(apps) {
    confirmedApps = new Map(apps.map(app => [appIdentityKey(app), app]));
}

function projectLibraryChanges() {
    if (uploadPublicationRenderTimer) clearTimeout(uploadPublicationRenderTimer);
    uploadPublicationRenderTimer = 0;
    selectionEntries = null;
    if (!pendingLibraryChanges.length) {
        allApps = [...confirmedApps.values()];
        specialItems = confirmedFavorites;
        deviceItems = confirmedDevices;
        return;
    }
    const libraryKeys = new Set(confirmedApps.keys());
    const favoriteKeys = new Set(confirmedFavorites.map(appIdentityKey));
    const deviceKeys = new Set(confirmedDevices.map(appIdentityKey));
    const byId = new Map([...confirmedFavorites, ...confirmedDevices].map(app => [appIdentityKey(app), app]));
    for (const [key, app] of confirmedApps) byId.set(key, app);
    const folderParents = new Map([...byId.values()].filter(app => app.type === 'folder').map(app => [app.folderId, app.parentFolderId]));
    for (const { source, destination, creatingFolder } of pendingLibraryChanges) {
        const key = appIdentityKey(source);
        if (creatingFolder) {
            const existing = [...byId.values()].find(app => app.type === 'folder' &&
                app.parentFolderId === destination.parentFolderId && app.name.toLowerCase() === destination.name.toLowerCase());
            if (existing) {
                if (existing.folderId !== destination.folderId)
                    currentFolderIds = currentFolderIds.map(id => id === destination.folderId ? existing.folderId : id);
            } else {
                byId.set(key, { ...destination, pendingCreation:true });
                libraryKeys.add(key);
                folderParents.set(destination.folderId, destination.parentFolderId);
            }
            continue;
        }
        const current = byId.get(key) || source;
        if (source.type === 'folder') {
            const previousPath = (source.path === '/' ? '' : source.path) + '/' + source.name;
            const nextPath = destination && (destination.path === '/' ? '' : destination.path) + '/' + destination.name;
            for (const [id, app] of byId) {
                let parent = app.parentFolderId;
                const seen = new Set();
                while (parent && parent !== source.folderId && !seen.has(parent)) {
                    seen.add(parent);
                    parent = folderParents.get(parent);
                }
                if (parent !== source.folderId) continue;
                const path = app.path || '/';
                if (!nextPath) byId.delete(id);
                else if (path === previousPath || path.startsWith(previousPath + '/'))
                    byId.set(id, { ...app, path:nextPath + path.slice(previousPath.length) });
            }
            folderParents.set(source.folderId, destination?.parentFolderId);
        }
        if (!destination) { byId.delete(key); continue; }
        byId.set(key, { ...current, parentFolderId:destination.parentFolderId, path:destination.path, trash:destination.trash,
            modifiedAt:destination.modifiedAt });
        libraryKeys.add(key);
        if (current.favorite) favoriteKeys.add(key);
        if (destination.parentFolderId === 'synchronized') deviceKeys.add(key);
        else deviceKeys.delete(key);
    }
    allApps = [...byId].filter(([key]) => libraryKeys.has(key)).map(([, app]) => app);
    specialItems = [...byId].filter(([key, app]) => favoriteKeys.has(key) && !isTrashApp(app)).map(([, app]) => app);
    deviceItems = [...byId].filter(([key, app]) => deviceKeys.has(key) && !isTrashApp(app)).map(([, app]) => app);
}

window._onPendingLibraryChanges = changes => {
    pendingLibraryChanges = Array.isArray(changes) ? changes : [];
    projectLibraryChanges();
    syncOpenMarkdownApps();
    if (isSettingsOpen() || activeWorkspaceTab !== 'files') { libraryReconciliationPending = true; return; }
    render();
    scheduleVisibleThumbnails();
};

function fileRequestId(app) {
    return app?.requestId || app?.threadId || app?.metadataMessageId || app?.fileId || '';
}

let registryValidationUsesCache = false;

window._onRegistryLoadStarted = hasCache => {
    registryValidationUsesCache = Boolean(hasCache);
    if (!registryValidationUsesCache) folderLoadingPath = '/';
    if (!registryValidationUsesCache) { confirmedApps.clear(); projectLibraryChanges(); }
    setStatus(registryValidationUsesCache ? t('validatingServer') : t('loading'), true);
    render();
};

window._onCachedAppsLoaded = apps => {
    if (!Array.isArray(apps)) return;
    replaceConfirmedApps(apps);
    projectLibraryChanges();
    syncOpenMarkdownApps();
    render();
    refreshSidebarSummary();
    setStatus(t('validatingServer'), true);
    scheduleVisibleThumbnails();
};

window._onRegistryLoadProgress = count => {
    const progress = t('filesFound', { count:Number(count) || 0 });
    setStatus(registryValidationUsesCache ? t('validatingServer') + ' ' + progress : progress, true);
};

window._onLibraryFileCount = count => {
    const total = Number(count);
    if (!Number.isFinite(total) || total < 0) return;
    libraryFileCount = Math.floor(total);
    refreshSidebarSummary();
    if (currentPath === '/' && !registryValidationUsesCache) {
        setStatus(t('loaded', { count:libraryFileCount }), false);
    }
};

window._onLibraryStatistics = statistics => {
    const value = statistics || {};
    const fileCount = Number(value.fileCount);
    const folderCount = Number(value.folderCount);
    const totalBytes = Number(value.totalBytes);
    libraryFileCount = Number.isFinite(fileCount) && fileCount >= 0 ? Math.floor(fileCount) : null;
    libraryFolderCount = Number.isFinite(folderCount) && folderCount >= 0 ? Math.floor(folderCount) : null;
    libraryTotalBytes = Number.isFinite(totalBytes) && totalBytes >= 0 ? Math.floor(totalBytes) : null;
    refreshSidebarSummary();
};

window._onAppsBatch = apps => {
    if (!Array.isArray(apps) || !apps.length) return;
    for (const app of apps) confirmedApps.set(appIdentityKey(app), app);
    if (uploadPublicationRenderTimer) return;
    uploadPublicationRenderTimer = setTimeout(() => {
        if (isSettingsOpen() || activeWorkspaceTab !== 'files') {
            flushUploadPublications();
            libraryReconciliationPending = true;
            return;
        }
        render();
        scheduleVisibleThumbnails();
        refreshSidebarSummary();
    }, 100);
};

function flushUploadPublications() {
    if (!uploadPublicationRenderTimer) return;
    projectLibraryChanges();
    syncOpenMarkdownApps();
}

window._onAppsRemoved = apps => {
    if (!Array.isArray(apps) || !apps.length) return;
    const removed = new Set(apps.map(appIdentityKey));
    for (const key of removed) confirmedApps.delete(key);
    confirmedFavorites = confirmedFavorites.filter(app => !removed.has(appIdentityKey(app)));
    confirmedDevices = confirmedDevices.filter(app => !removed.has(appIdentityKey(app)));
    projectLibraryChanges();
    syncOpenMarkdownApps();
    render();
    refreshSidebarSummary();
};

window._onAppsLoaded = apps => {
    if (folderLoadingPath === '/') folderLoadingPath = '';
    if (currentPath === '/@trash') { trashLoaded = true; folderLoadingPath = ''; }
    replaceConfirmedApps(apps);
    projectLibraryChanges();
    syncOpenMarkdownApps();
    render();
    refreshSidebarSummary();
    setStatus(t('loaded', { count:libraryFileCount ?? apps.length }), false);
    registryValidationUsesCache = false;
    scheduleVisibleThumbnails();
};
window._onTrashEmptying = active => {
    trashEmptying = active === true;
    $('btn-empty-trash').disabled = trashEmptying;
};
window._onFolderIndexReconciled = (folderId, entries) => {
    if (!Array.isArray(entries)) return;
    const id = String(folderId || 'root').toLowerCase();
    for (const [key, entry] of confirmedApps)
        if (String(entry.parentFolderId || 'root').toLowerCase() === id) confirmedApps.delete(key);
    for (const entry of entries) confirmedApps.set(appIdentityKey(entry), entry);
    projectLibraryChanges();
    syncOpenMarkdownApps();
    if (!['files','trash'].includes(activeLibraryView) || !currentFolderIds.some(folder => String(folder).toLowerCase() === id)) return;
    if (isSettingsOpen() || activeWorkspaceTab !== 'files') { libraryReconciliationPending = true; return; }
    render();
    refreshSidebarSummary();
    scheduleVisibleThumbnails();
};
window._onLocalAppsChanged = apps => {
    if (!Array.isArray(apps)) return;
    folderFileCounts.clear();
    requestedFolderStatistics.clear();
    replaceConfirmedApps(apps);
    projectLibraryChanges();
    syncOpenMarkdownApps();
    render();
    refreshSidebarSummary();
    scheduleVisibleThumbnails();
};
window._onFolderLoadState = (path, loading) => {
    if (path !== currentPath) return;
    folderLoadingPath = loading ? path : '';
    render();
};
window._onLibrarySerialProgress = value => {
    serialReadPhase = value?.phase ?? null;
    if (!value || value.phase === 'local') serialReadSubtotal = value?.items > 0 ? value : null;
    else if (value.items > (serialReadSubtotal?.items ?? 0)) serialReadSubtotal = value;
    refreshSidebarSummary();
};
window._onLibraryAuditProgress = value => {
    libraryAuditProgress = value;
    renderLibraryAudit();
};
window._onSpecialItemsLoaded = (view, items) => {
    if (!Array.isArray(items)) return;
    if (view === 'favorites') {
        confirmedFavorites = items;
        favoritesLoaded = true;
    } else if (view === 'devices') {
        confirmedDevices = items;
        devicesLoaded = true;
    }
    projectLibraryChanges();
    if (activeLibraryView === view) {
        folderLoadingPath = '';
        render();
        scheduleVisibleThumbnails();
    }
};
window._onServerIndexRefreshed = () => {
    setStatus(t('serialRefreshDone'), false);
    scheduleVisibleThumbnails();
};
window._onFavoriteChanged = entry => {
    if (!entry) return;
    const key = appIdentityKey(entry);
    const confirmed = confirmedApps.get(key);
    if (confirmed) Object.assign(confirmed, entry);
    confirmedFavorites = confirmedFavorites.filter(app => appIdentityKey(app) !== key);
    if (entry.favorite) confirmedFavorites.push(entry);
    projectLibraryChanges();
    render();
};
window._onFolderStatistics = (path, statistics) => {
    if (!Array.isArray(statistics)) return;
    statistics.forEach(statistic => {
        if (!statistic || !statistic.folderId || !Number.isFinite(Number(statistic.fileCount))) return;
        folderFileCounts.set(statistic.folderId, Number(statistic.fileCount));
        requestedFolderStatistics.delete(statistic.folderId);
    });
    if (path === currentPath && activeLibraryView !== 'favorites') render();
};
window._onBackgroundActivity = (message, active) => {
    const activity = $('background-activity');
    if (!activity) return;
    const text = $('background-activity-text');
    if (active) {
        if (text) text.textContent = message || t('backgroundInProgress');
        activity.classList.remove('hidden');
    } else {
        activity.classList.add('hidden');
    }
};
window._onLoggedOut = () => {
    try {
        localStorage.removeItem('organessonium.lang');
        localStorage.removeItem('organessonium.sidebarCollapsed');
    } catch (_) {}
    window.location.href = 'setup.html';
};
window._onLogoutFailed = message => {
    const button = $('btn-logout');
    if (button) button.disabled = false;
    const help = $('setting-logout-help');
    if (help) help.textContent = message;
};

window._onSystemThemeChanged = theme => {
    systemPreferences.theme = theme === 'light' ? 'light' : 'dark';
    if (settings.theme === 'system') applyTheme('system');
};

window._onProxyTestResult = (success, message, protocol) => {
    const el = $('proxy-test-result');
    if (!el) return;
    if (success === true) {
        el.textContent = (protocol && protocol !== ''
            ? t('proxyTestDetected', { protocol })
            : t('proxyTestSuccess'));
        el.className = 'proxy-test-result ok';
    } else {
        el.textContent = t('proxyTestFail', { message: message || '' });
        el.className = 'proxy-test-result fail';
    }
    el.classList.remove('hidden');
};

function syncOpenMarkdownApps() {
    markdownTabs.forEach(entry => {
        if (!entry || !entry.app) return;
        const fresh = allApps.find(app =>
            (fileRequestId(entry.app) && fileRequestId(app) === fileRequestId(entry.app)) ||
            (entry.app.metadataMessageId && app.metadataMessageId === entry.app.metadataMessageId));
        if (!fresh) return;
        entry.app = Object.assign(entry.app, fresh);
        const label = entry.tab && entry.tab.querySelector('[data-tab-label]');
        if (label) label.textContent = truncate(entry.app.name || '', 24);
        const title = entry.panel && entry.panel.querySelector('.editor-doc-copy strong');
        if (title) {
            title.textContent = truncate(entry.app.name || '', 42);
            title.title = entry.app.name || '';
        }
    });
}

window._onThumb = tid => {
    const url = window._thumbs && window._thumbs[tid];
    if (!url) return;
    touchThumbnailCache(tid);
    if (visibleThumbnailIds.has(tid))
        document.querySelectorAll('[data-thumb="' + tid + '"]').forEach(el => applyThumbnailElement(el, url));
};

function touchThumbnailCache(tid) {
    thumbnailCacheOrder.delete(tid);
    thumbnailCacheOrder.set(tid, true);
    trimThumbnailCache();
}

function trimThumbnailCache() {
    for (const tid of thumbnailCacheOrder.keys()) {
        if (thumbnailCacheOrder.size <= thumbnailCacheLimit) break;
        if (visibleThumbnailIds.has(tid)) continue;
        thumbnailCacheOrder.delete(tid);
        if (window._thumbs) delete window._thumbs[tid];
    }
}

function ensureThumbnailObserver() {
    if (thumbnailObserver) return thumbnailObserver;
    thumbnailObserver = new IntersectionObserver(entries => {
        entries.forEach(entry => {
            const el = entry.target;
            const tid = el && el.dataset ? el.dataset.thumb : '';
            if (!tid) return;
            if (entry.isIntersecting) {
                visibleThumbnailIds.add(tid);
                const cached = window._thumbs && window._thumbs[tid];
                if (cached) { touchThumbnailCache(tid); applyThumbnailElement(el, cached); }
                else if (!el.querySelector('img')) scheduleVisibleThumbnails();
            } else {
                visibleThumbnailIds.delete(tid);
                if (el.querySelector('img')) resetThumbnailElement(el);
            }
        });
        trimThumbnailCache();
    }, { root:$('main-area'), rootMargin:`180px 0px ${thumbnailPrefetchBelow}px 0px`, threshold:.01 });
    return thumbnailObserver;
}

function resetThumbnailViewport() {
    if (thumbnailObserver) thumbnailObserver.disconnect();
    visibleThumbnailIds.clear();
}

function bindThumbnailPreview(card, app, type, color) {
    const el = card && card.querySelector ? card.querySelector('[data-thumb]') : null;
    if (!el || !app || !app.threadId) return;
    el.dataset.thumbType = type || 'generic';
    el.dataset.thumbColor = color || TYPE_COLOR.generic;
    ensureThumbnailObserver().observe(el);
}

function applyThumbnailElement(el, url) {
    if (!el || !url) return;
    if (el.querySelector('img')?.getAttribute('src') === url) return;
    const img = document.createElement('img');
    img.className = 'card-preview-img';
    img.alt = '';
    img.draggable = false;
    img.decoding = 'async';
    img.loading = 'lazy';
    img.addEventListener('error', () => {
        if (img.parentNode === el) resetThumbnailElement(el);
    }, { once:true });
    el.innerHTML = '';
    el.appendChild(img);
    img.src = url;
}

function resetThumbnailElement(el) {
    if (!el) return;
    el.querySelectorAll('img').forEach(img => img.removeAttribute('src'));
    const type = el.dataset.thumbType || 'generic';
    const color = el.dataset.thumbColor || TYPE_COLOR.generic;
    el.innerHTML = icon(fileIcon(type), 48, color);
}

function requestVisibleThumbnails() {
    if (!settings.previewEnabled) return;
    if (!window.bridge || typeof window.bridge.loadVisibleThumbnails !== 'function') return;
    const ids = Array.from(visibleThumbnailIds)
        .filter(id => id && !window._thumbs?.[id]);
    if (!ids.length) return;
    window.bridge.loadVisibleThumbnails(JSON.stringify(ids), activeLibraryView);
}

function scheduleVisibleThumbnails() {
    if (!settings.previewEnabled || thumbnailRequestTimer) return;
    thumbnailRequestTimer = setTimeout(() => {
        thumbnailRequestTimer = 0;
        requestVisibleThumbnails();
    }, 60);
}

window._onPreviewLoading = () => {
    stopVideoPlayback();
    disposeActiveImage();
    resetPdfPreviewState();
    $('preview-zoom-controls').classList.add('hidden');
    pendingVideoQualitySwitch = null;
    if (fileType(previewAppRef?.name || '') === 'video') {
        $('preview-body').innerHTML = '<div class="vp-initial-spinner" role="status" aria-label="Abrindo vídeo"></div>';
        return;
    }
    $('preview-body').innerHTML = `<div class="preview-load-state">
        <div class="preview-progress-ring" role="progressbar" aria-valuemin="0" aria-valuemax="100" aria-valuenow="0"></div>
    </div>`;
};

window._onPreviewProgress = percent => {
    const value = Math.max(0, Math.min(100, Number(percent) || 0));
    const state = $('preview-body').querySelector('.preview-load-state');
    if (!state) return;
    const ring = state.querySelector('.preview-progress-ring');
    if (!ring) return;
    ring.style.setProperty('--preview-progress', value + '%');
    ring.setAttribute('aria-valuenow', String(Math.round(value)));
};

window._onPreviewReady = (type, name, data, requestId) => {
    if (requestId && (!previewAppRef || fileRequestId(previewAppRef) !== requestId)) return;
    if (type === 'markdown' && finishMarkdownEditor(name, data)) return;
    disposeActiveImage();
    resetPdfPreviewState();
    const body = $('preview-body');
    body.innerHTML = '';
    $('preview-zoom-controls').classList.toggle('hidden', type !== 'image');

    if (type === 'image') {
        const wrap = document.createElement('div');
        wrap.className = 'preview-img-wrap';
        const img = document.createElement('img');
        img.className = 'preview-img';
        img.alt = name; img.draggable = false; img.decoding = 'async';
        img.addEventListener('error', () => {
            if (img.parentNode !== wrap || !wrap.isConnected) return;
            activeImgWrap = null;
            $('preview-zoom-controls').classList.add('hidden');
            body.innerHTML = `<div class="preview-unsupported">${icon('error',48,'#595959')}<p>${esc(t('previewErrorTitle'))}</p></div>`;
        }, { once:true });
        wrap.appendChild(img);
        body.appendChild(wrap);
        img.src = data;
        activeImgWrap = wrap;
        setupImageZoom(wrap, img);

    } else if (type === 'video') {
        const info = safeParseJson(data, null) || {};
        const shell = document.createElement('div');
        shell.className = 'preview-media-player-shell video';
        const player = document.createElement('video');
        player.className = 'preview-media-player video';
        player.preload = 'metadata';
        player.playsInline = true;
        player.crossOrigin = 'anonymous';
        player.dataset.quality = info.quality || 'full';
        player.dataset.qualities = JSON.stringify(info.qualities || []);
        const id = fileRequestId(previewAppRef) || requestId;
        const app = previewAppRef;
        const seekQuality = (quality, persist = false) => {
            if (pendingVideoQualitySwitch || quality === player.dataset.quality) return;
            pendingVideoQualitySwitch = {
                threadId: id, requested: quality, time: player.currentTime || 0, playing: !player.paused
            };
            activeVideoPlayer?.waiting('Trocando qualidade');
            if (persist) {
                settings.videoPreviewQuality = quality === '480p' ? 'low' : 'original';
                queueSettingsSave();
            }
            window.bridge.requestVideoQuality(id, name, quality);
        };
        bindVideoPlayback(player, info);
        activeVideoPlayer = window.VideoPlayer.mount(player, { ...info, name }, {
            bytes: fmtSize,
            save: preferences => window.bridge.saveVideoPreferences(JSON.stringify(preferences)),
            stats: quality => window.bridge.videoPlayerStats(id, quality),
            capture: url => window.bridge.prepareVideoFrameDownload(id, url),
            quality: quality => seekQuality(quality, true),
            fullscreen: enabled => window.bridge.setHostFullscreen?.(enabled),
            mini: enabled => {
                previewOverlay.classList.toggle('video-docked', enabled);
                window.bridge.setPreviewVisible?.(!enabled);
                scheduleNativeTitleBarDragRegion(0);
            },
            next: () => {
                const next = previewFiles[previewIndex + 1];
                if (next && fileType(next.name) === 'video') {
                    autoPlayNextVideoId = fileRequestId(next);
                    previewNext();
                }
            },
            retry: () => { if (app) loadPreviewApp(app, true); },
            external: () => window.bridge.openPreviewMedia(id),
            download: () => window.bridge.startDownload(id, name),
            blocksShortcuts: () => isSettingsOpen() || !confirmOverlay.classList.contains('hidden') ||
                !uploadConflictOverlay.classList.contains('hidden')
        });
        shell.appendChild(activeVideoPlayer.host);
        body.appendChild(shell);
        activeVideoPlayer.focus();
        const playNext = autoPlayNextVideoId === id;
        autoPlayNextVideoId = null;
        if (playNext) {
            player.addEventListener('canplay', () => player.play().catch(() => {}), { once: true });
        }
        player.addEventListener('error', () => {
            if (!player.isConnected || player.dataset.memoryRecovery === 'true') return;
            if (player.error?.code === 4 && player.dataset.quality === 'full' && info.qualities?.includes('480p') &&
                player.dataset.codecFallback !== 'true') {
                player.dataset.codecFallback = 'true';
                seekQuality('480p');
                return;
            }
            const messages = {
                2: 'O vídeo perdeu a conexão. Tente novamente.',
                3: 'O Windows não conseguiu decodificar o vídeo. Tente outra qualidade, se disponível.',
                4: 'O formato não pode ser aberto neste dispositivo ou o arquivo está indisponível.'
            };
            activeVideoPlayer?.onError(messages[player.error?.code] || 'Não foi possível iniciar a reprodução.');
        });
        if (info.src) setMediaElementSource(player, info.src, info.mime);
        else activeVideoPlayer.onError('O arquivo está indisponível.');

    } else if (type === 'audio') {
        const info = safeParseJson(data, null) || {};
        const shell = document.createElement('div');
        shell.className = 'preview-media-player-shell audio';
        const player = document.createElement('audio');
        player.className = 'preview-media-player audio';
        player.controls = true;
        player.preload = 'metadata';
        const fallback = document.createElement('div');
        fallback.className = 'preview-media-fallback hidden';
        fallback.textContent = t('mediaLoadError');
        const actions = document.createElement('div');
        actions.className = 'preview-media-actions';
        actions.innerHTML = '<button class="btn-secondary" data-audio-external>' + icon('open_in_new',17) +
            '<span>' + esc(t('openExternal')) + '</span></button><button class="btn-secondary" data-audio-download>' +
            icon('download',17) + '<span>' + esc(t('download')) + '</span></button>';
        actions.querySelector('[data-audio-external]').onclick = () => window.bridge.openPreviewMedia(fileRequestId(previewAppRef));
        actions.querySelector('[data-audio-download]').onclick = () => window.bridge.startDownload(fileRequestId(previewAppRef), name);
        player.addEventListener('error', () => { player.hidden = true; fallback.classList.remove('hidden'); });
        shell.append(player, fallback, actions);
        body.appendChild(shell);
        if (info.src) setMediaElementSource(player, info.src, info.mime);
        else player.dispatchEvent(new Event('error'));

    } else if (type === 'pdf') {
        const pdf = document.createElement('div');
        pdf.className = 'preview-pdf-doc';
        const meta = safeParseJson(data, {});
        const threadId = meta.threadId || fileRequestId(previewAppRef);
        if (!previewAppRef || (threadId && fileRequestId(previewAppRef) !== threadId)) return;
        if (meta.directUrl) {
            renderPdfJsPreview(pdf, meta, name, threadId);
            body.appendChild(pdf);
            return;
        }
        pdf.dataset.threadId = threadId;
        const pages = document.createElement('div');
        pages.className = 'pdf-pages';
        const progress = document.createElement('div');
        progress.className = 'pdf-progress';
        progress.textContent = meta.totalPages ? t('pdfLoaded', { current:0, total:meta.totalPages }) : t('pdfLoading');
        pdf.appendChild(pages);
        pdf.appendChild(progress);
        body.appendChild(pdf);
        setupPdfScroll(pdf);
        pdfPreviewState = {
            threadId,
            total: Number(meta.totalPages) || 0,
            batchSize: Number(meta.batchSize) || PDF_DEFAULT_BATCH_SIZE,
            nextPage: 1,
            loaded: 0,
            loading: false,
            done: false
        };
        pdf.addEventListener('scroll', maybeLoadMorePdfPages, { passive:true });
        requestNextPdfBatch();

    } else if (type === 'archive') {
        body.appendChild(renderArchivePreview(data, name));

    } else if (type === 'markdown') {
        body.appendChild(renderMarkdownPreview(data));

    } else if (type === 'document') {
        body.appendChild(renderDocumentPreview(data));

    } else if (type === 'text') {
        const pre = document.createElement('div');
        pre.className = 'preview-text'; pre.textContent = data;
        body.appendChild(pre);
    }
};

window._onPreviewError = msg => {
    $('preview-body').innerHTML = `<div class="preview-unsupported">${icon('error',48,'#595959')}<p>${esc(t('previewErrorTitle'))}</p><small>${esc(msg)}</small></div>`;
};

window._onVideoQualityReady = (id, quality, src, mime, cacheUrl, streamBytes) => {
    if (!previewAppRef || fileRequestId(previewAppRef) !== id || !activeVideoPlayer || !src) return;
    const player = $('preview-body').querySelector('video');
    const saved = pendingVideoQualitySwitch;
    if (!player || !saved || saved.threadId !== id || saved.requested !== quality) return;
    pendingVideoQualitySwitch = null;
    activeVideoPlayer.qualityFinished({ cacheUrl, streamBytes });
    activeVideoPlayer.clearError();
    player.dataset.quality = quality;
    delete player.dataset.memoryRecovery;
    player.addEventListener('loadedmetadata', () => {
        if (saved.time > 0 && Number.isFinite(player.duration)) player.currentTime = Math.min(saved.time, player.duration);
        if (saved.playing) player.play().catch(() => {});
    }, { once:true });
    setMediaElementSource(player, src, mime);
};
window._onVideoQualityError = (id, message) => {
    if (fileRequestId(previewAppRef) !== id || !activeVideoPlayer) return;
    activeVideoPlayer.qualityFinished();
    pendingVideoQualitySwitch = null;
    if ($('preview-body').querySelector('video')?.dataset.memoryRecovery === 'true') {
        activeVideoPlayer.onError(t('videoMemoryStopped'), t('videoMemoryTitle'));
        return;
    }
    setStatus(t('errorPrefix') + (message || t('previewErrorTitle')), false);
};
window._onVideoPlayerStats = (id, quality, values) => {
    if (fileRequestId(previewAppRef) === id && $('preview-body').querySelector('video')?.dataset.quality === quality)
        activeVideoPlayer?.statsReady(values);
};
window._onVideoFrameDownloadReady = (id, url) => {
    if (fileRequestId(previewAppRef) === id) activeVideoPlayer?.captureReady(url);
};
window._onHostFullscreenEnded = () => activeVideoPlayer?.exitFullscreen();

function setMediaElementSource(player, src, mime) {
    player.pause();
    player.removeAttribute('src');
    player.querySelectorAll('source').forEach(source => source.remove());
    if (player.tagName === 'VIDEO') {
        // Let Chromium sniff formats such as MOV without a declared unsupported MIME.
        player.src = src;
    } else {
        const source = document.createElement('source');
        source.src = src;
        if (mime && player.canPlayType(mime)) source.type = mime;
        player.prepend(source);
    }
    player.load();
}

function reportVideoPlayback(player, force = false, seeking = false) {
    if (!player?.dataset.fileId || !window.bridge?.videoPlayback || player.readyState < 1) return;
    window.bridge.videoPlayback(player.dataset.threadId, player.dataset.fileId,
        Number.isFinite(player.currentTime) ? player.currentTime : 0,
        Number.isFinite(player.duration) ? player.duration : 0, !player.paused, force, seeking);
}

function bindVideoPlayback(player, info) {
    player.dataset.fileId = info.fileId || previewAppRef?.fileId || '';
    player.dataset.threadId = fileRequestId(previewAppRef);
    let lastReport = 0;
    player.addEventListener('loadedmetadata', () => {
        const savedDuration = Number(info.savedDuration) || 0;
        const compatible = info.preferences?.resume !== false && (!savedDuration || Math.abs(player.duration - savedDuration) <= Math.max(5, savedDuration * 0.01));
        if (compatible && Number(info.resumeSeconds) > 0 && Number(info.resumeSeconds) < player.duration * 0.95)
            player.currentTime = Number(info.resumeSeconds);
    }, { once:true });
    player.addEventListener('timeupdate', () => {
        if (player.seeking || Date.now() - lastReport < 1000) return;
        lastReport = Date.now();
        reportVideoPlayback(player);
    });
    ['play', 'playing', 'pause', 'ended'].forEach(event => player.addEventListener(event, () =>
        reportVideoPlayback(player, event === 'pause' || event === 'ended', player.seeking)));
    player.addEventListener('seeking', () => reportVideoPlayback(player, true, true));
    player.addEventListener('seeked', () => reportVideoPlayback(player, true));
}

function stopVideoPlayback(dispose = true) {
    const player = $('preview-body')?.querySelector('video');
    if (!player) return;
    reportVideoPlayback(player, true);
    if (dispose && activeVideoPlayer) { activeVideoPlayer.dispose(); activeVideoPlayer = null; }
    player.pause();
    player.removeAttribute('src');
    if (dispose) player.replaceChildren();
    player.load();
}

let pendingVideoMemoryRecovery = null;
window._onVideoMemoryPressure = id => {
    if (fileRequestId(previewAppRef) !== id || !activeVideoPlayer) return;
    const player = $('preview-body').querySelector('video');
    if (!player) return;
    const fallback = player.dataset.quality !== '480p' && player.dataset.memoryFallbackAttempted !== 'true' &&
        !!safeParseJson(player.dataset.qualities, []).includes('480p');
    if (fallback) player.dataset.memoryFallbackAttempted = 'true';
    player.dataset.memoryRecovery = 'true';
    pendingVideoMemoryRecovery = fallback ? {
        threadId: id, requested: '480p', time: Number.isFinite(player.currentTime) ? player.currentTime : 0, playing: !player.paused
    } : null;
    stopVideoPlayback(false);
    if (fallback) activeVideoPlayer.waiting(t('videoMemoryFallback'));
    else activeVideoPlayer.onError(t('videoMemoryStopped'), t('videoMemoryTitle'));
};
window._onVideoMemoryReleased = id => {
    if (fileRequestId(previewAppRef) !== id || pendingVideoMemoryRecovery?.threadId !== id) return;
    pendingVideoQualitySwitch = pendingVideoMemoryRecovery;
    pendingVideoMemoryRecovery = null;
    window.bridge.requestVideoQuality(id, previewAppRef.name, '480p');
};
window._onVideoStreamError = (id, message, title) => {
    if (fileRequestId(previewAppRef) === id) activeVideoPlayer?.onError(message, title);
};

window.addEventListener?.('pagehide', () => reportVideoPlayback($('preview-body')?.querySelector('video'), true));

function formatMediaTime(seconds) {
    seconds = Math.max(0, Math.floor(Number(seconds) || 0));
    const h = Math.floor(seconds / 3600);
    const m = Math.floor((seconds % 3600) / 60);
    const s = seconds % 60;
    return h > 0
        ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`
        : `${m}:${String(s).padStart(2, '0')}`;
}

window._onPreviewNotSupported = () => {
    $('preview-zoom-controls').classList.add('hidden');
    const body = $('preview-body');
    body.innerHTML = `<div class="preview-unsupported">${icon('insert_drive_file',64,'#333')}<p>${esc(t('previewUnavailable'))}</p><small>${esc(t('unsupportedType'))}</small><div class="preview-media-actions"><button class="btn-secondary" id="preview-unsupported-download">${icon('download',17)}<span>${esc(t('download'))}</span></button></div></div>`;
    $('preview-unsupported-download')?.addEventListener('click', e => {
        e.stopPropagation();
        if (previewAppRef) window.bridge.startDownload(fileRequestId(previewAppRef), previewAppRef.name);
    });
};

window._onPdfPage = (threadId, page, total, src, textLayer = []) => {
    if (!pdfPreviewState || pdfPreviewState.threadId !== threadId) return;
    const pdf = getActivePdfDoc(threadId);
    if (!pdf) return;
    const pages = pdf.querySelector('.pdf-pages');
    if (!pages || pages.querySelector('[data-page="' + page + '"]')) return;
    const section = document.createElement('section');
    section.className = 'pdf-page';
    section.dataset.page = page;
    const img = document.createElement('img');
    img.className = 'pdf-page-img';
    img.alt = 'PDF page ' + page;
    img.draggable = false;
    img.onload = () => {
        layoutPdfTextLayer(section);
        maybeLoadMorePdfPages();
    };
    img.src = src;
    section.appendChild(img);
    section.appendChild(renderPdfTextLayer(textLayer));
    const next = Array.from(pages.children).find(el => Number(el.dataset.page) > page);
    pages.insertBefore(section, next || null);
    pdfPreviewState.loaded = Math.max(pdfPreviewState.loaded, page);
    updatePdfProgress();
    layoutPdfTextLayer(section);
};

window._onPdfBatchDone = (threadId, startPage, endPage, total) => {
    if (!pdfPreviewState || pdfPreviewState.threadId !== threadId) return;
    pdfPreviewState.total = Number(total) || pdfPreviewState.total;
    pdfPreviewState.loading = false;
    pdfPreviewState.nextPage = Math.max(pdfPreviewState.nextPage, Number(endPage) + 1);
    pdfPreviewState.done = pdfPreviewState.total > 0 && pdfPreviewState.nextPage > pdfPreviewState.total;
    updatePdfProgress();
    maybeLoadMorePdfPages();
};

window._onPdfBatchError = (threadId, msg) => {
    if (!pdfPreviewState || pdfPreviewState.threadId !== threadId) return;
    pdfPreviewState.loading = false;
    const progress = getActivePdfDoc(threadId)?.querySelector('.pdf-progress');
    if (progress) progress.textContent = msg || t('previewErrorTitle');
};

function resetPdfPreviewState() {
    if (pdfPreviewState && pdfPreviewState.mode === 'pdfjs') {
        unregisterPdfJsSelectableLayers(pdfPreviewState.pdf);
        try { pdfPreviewState.observer?.disconnect(); } catch (_) {}
        try { pdfPreviewState.thumbObserver?.disconnect(); } catch (_) {}
        try { pdfPreviewState.loadingTask?.destroy(); } catch (_) {}
        if (pdfPreviewState.scrollFrame) cancelAnimationFrame(pdfPreviewState.scrollFrame);
    }
    pdfPreviewState = null;
}

function getActivePdfDoc(threadId = null) {
    const pdf = $('preview-body').querySelector('.preview-pdf-doc');
    if (!pdf) return null;
    if (threadId && pdf.dataset.threadId !== threadId) return null;
    return pdf;
}

function setupPdfScroll(pdf) {
    // Keep native Chromium/WebView2 wheel behavior; loading more pages uses the scroll event below.
}

async function ensurePdfJs() {
    if (!pdfJsModulePromise) {
        const baseUrl = getAppScriptBaseUrl();
        pdfJsModulePromise = import(new URL('vendor/pdfjs/pdf.min.mjs', baseUrl).href).then(pdfjs => {
            pdfjs.GlobalWorkerOptions.workerSrc = new URL('vendor/pdfjs/pdf.worker.min.mjs', baseUrl).href;
            return pdfjs;
        });
    }
    return pdfJsModulePromise;
}

function getAppScriptBaseUrl() {
    const scripts = Array.from(document.scripts || []);
    const appScript = scripts.find(script => /(^|\/)app\.js(?:[?#].*)?$/i.test(script.src || ''));
    const source = appScript && appScript.src ? appScript.src : window.location.href;
    return new URL('.', source).href;
}

function renderPdfJsPreview(pdf, meta, name, threadId) {
    pdf.classList.add('preview-pdf-custom');
    pdf.dataset.threadId = threadId;
    pdf.innerHTML = `<aside class="pdf-sidebar" data-pdf-sidebar>
        <div class="pdf-sidebar-head">
            <span>${icon('view_list',16)}<strong>Páginas</strong></span>
            <button data-pdf-sidebar-close title="${esc(t('close'))}">${icon('close',14)}</button>
        </div>
        <div class="pdf-thumbs" data-pdf-thumbs></div>
    </aside>
    <section class="pdf-main">
        <div class="pdf-toolbar">
            <button data-pdf-toggle-sidebar title="Páginas">${icon('view_list',16)}</button>
            <div class="pdf-toolbar-divider"></div>
            <button data-pdf-zoom-out title="${esc(t('zoomOut'))}">${icon('remove',16)}</button>
            <button data-pdf-zoom-in title="${esc(t('zoomIn'))}">${icon('add',16)}</button>
            <button data-pdf-fit title="${esc(t('fitToScreen'))}">${icon('fit_screen',16)}</button>
            <span class="pdf-zoom-value" data-pdf-zoom>100%</span>
            <div class="pdf-toolbar-divider"></div>
            <label class="pdf-page-jump"><input data-pdf-page-input type="number" min="1" value="1"><span data-pdf-total>de 0</span></label>
            <button data-pdf-rotate title="Girar">${icon('refresh',16)}</button>
        </div>
        <div class="pdf-viewer-scroll" data-pdf-scroll>
            <div class="pdf-pages" data-pdf-pages></div>
            <div class="pdf-progress" data-pdf-progress>${esc(t('pdfLoading'))}</div>
        </div>
    </section>`;

    const state = {
        mode:'pdfjs',
        threadId,
        name,
        url:meta.directUrl,
        pdf,
        doc:null,
        loadingTask:null,
        total:0,
        zoom:1,
        rotation:0,
        currentPage:1,
        renderEpoch:0,
        rendering:new Set(),
        rendered:new Set(),
        thumbRendering:new Set(),
        thumbRendered:new Set(),
        observer:null,
        thumbObserver:null,
        scrollFrame:0,
        pagesEl:pdf.querySelector('[data-pdf-pages]'),
        thumbsEl:pdf.querySelector('[data-pdf-thumbs]'),
        scrollEl:pdf.querySelector('[data-pdf-scroll]'),
        progressEl:pdf.querySelector('[data-pdf-progress]'),
        pageInput:pdf.querySelector('[data-pdf-page-input]'),
        totalEl:pdf.querySelector('[data-pdf-total]'),
        zoomEl:pdf.querySelector('[data-pdf-zoom]')
    };
    pdfPreviewState = state;
    setupPdfJsControls(state);
    loadPdfJsDocument(state).catch(err => {
        if (pdfPreviewState !== state) return;
        if (state.progressEl) state.progressEl.textContent = err && err.message ? err.message : t('previewErrorTitle');
    });
}

function setupPdfJsControls(state) {
    const bind = (selector, handler) => state.pdf.querySelector(selector)?.addEventListener('click', e => {
        e.preventDefault();
        e.stopPropagation();
        handler();
    });
    bind('[data-pdf-toggle-sidebar]', () => state.pdf.classList.toggle('sidebar-collapsed'));
    bind('[data-pdf-sidebar-close]', () => state.pdf.classList.add('sidebar-collapsed'));
    bind('[data-pdf-zoom-out]', () => setPdfJsZoom(state, state.zoom - 0.12));
    bind('[data-pdf-zoom-in]', () => setPdfJsZoom(state, state.zoom + 0.12));
    bind('[data-pdf-fit]', () => setPdfJsZoom(state, 1));
    bind('[data-pdf-rotate]', () => {
        state.rotation = (state.rotation + 90) % 360;
        rerenderPdfJsPages(state);
    });
    state.pageInput?.addEventListener('keydown', e => {
        if (e.key !== 'Enter') return;
        e.preventDefault();
        scrollToPdfJsPage(state, Number(state.pageInput.value) || 1);
    });
    state.scrollEl?.addEventListener('scroll', () => {
        if (state.scrollFrame) return;
        state.scrollFrame = requestAnimationFrame(() => {
            state.scrollFrame = 0;
            updatePdfJsCurrentPage(state);
        });
    }, { passive:true });
}

async function loadPdfJsDocument(state) {
    const pdfjs = await ensurePdfJs();
    if (pdfPreviewState !== state) return;
    state.loadingTask = pdfjs.getDocument({ url:state.url });
    state.doc = await state.loadingTask.promise;
    if (pdfPreviewState !== state) return;
    state.total = state.doc.numPages || 0;
    if (state.totalEl) state.totalEl.textContent = 'de ' + state.total;
    if (state.pageInput) state.pageInput.max = String(state.total || 1);
    if (state.progressEl) state.progressEl.textContent = t('pdfLoaded', { current:0, total:state.total });
    buildPdfJsPageShells(state);
    updatePdfJsToolbar(state);
    observePdfJsPages(state);
    renderPdfJsPage(state, 1);
    renderPdfJsThumb(state, 1);
}

function buildPdfJsPageShells(state) {
    state.pagesEl.innerHTML = '';
    state.thumbsEl.innerHTML = '';
    for (let page = 1; page <= state.total; page++) {
        const section = document.createElement('section');
        section.className = 'pdf-page pdf-page-shell';
        section.dataset.page = page;
        section.innerHTML = `<div class="pdf-page-loading">${icon('picture_as_pdf',28,TYPE_COLOR.pdf)}<span>${page}</span></div>`;
        state.pagesEl.appendChild(section);

        const thumb = document.createElement('button');
        thumb.className = 'pdf-thumb';
        thumb.dataset.page = page;
        thumb.innerHTML = `<div class="pdf-thumb-canvas-wrap"></div><span>${page}</span>`;
        thumb.addEventListener('click', e => {
            e.preventDefault();
            scrollToPdfJsPage(state, page);
        });
        state.thumbsEl.appendChild(thumb);
    }
}

function observePdfJsPages(state) {
    state.observer?.disconnect();
    state.thumbObserver?.disconnect();
    state.observer = new IntersectionObserver(entries => {
        entries.forEach(entry => {
            if (entry.isIntersecting) renderPdfJsPage(state, Number(entry.target.dataset.page));
        });
        updatePdfJsCurrentPage(state);
    }, { root:state.scrollEl, rootMargin:'900px 0px', threshold:[0, .35, .7] });
    state.pagesEl.querySelectorAll('[data-page]').forEach(page => state.observer.observe(page));

    state.thumbObserver = new IntersectionObserver(entries => {
        entries.forEach(entry => {
            if (entry.isIntersecting) renderPdfJsThumb(state, Number(entry.target.dataset.page));
        });
    }, { root:state.thumbsEl, rootMargin:'700px 0px', threshold:.01 });
    state.thumbsEl.querySelectorAll('[data-page]').forEach(thumb => state.thumbObserver.observe(thumb));
}

async function renderPdfJsPage(state, pageNumber) {
    if (!state.doc || !pageNumber || state.rendered.has(pageNumber) || state.rendering.has(pageNumber)) return;
    const epoch = state.renderEpoch || 0;
    state.rendering.add(pageNumber);
    try {
        const page = await state.doc.getPage(pageNumber);
        if (pdfPreviewState !== state || epoch !== (state.renderEpoch || 0)) return;
        const shell = state.pagesEl.querySelector('[data-page="' + pageNumber + '"]');
        if (!shell) return;
        const base = page.getViewport({ scale:1, rotation:state.rotation });
        const available = Math.max(320, state.scrollEl.clientWidth - 72);
        const scale = Math.max(0.35, Math.min(3.6, available / base.width * state.zoom));
        const viewport = page.getViewport({ scale, rotation:state.rotation });
        const canvas = document.createElement('canvas');
        canvas.className = 'pdf-page-canvas';
        await paintPdfPageToCanvas(canvas, page, viewport);
        if (pdfPreviewState !== state || epoch !== (state.renderEpoch || 0)) return;
        const textLayer = document.createElement('div');
        textLayer.className = 'pdfjs-text-layer textLayer';
        textLayer.dataset.page = String(pageNumber);
        unregisterPdfJsSelectableLayers(shell);
        shell.innerHTML = '';
        shell.style.width = viewport.width + 'px';
        shell.style.minHeight = viewport.height + 'px';
        shell.appendChild(canvas);
        shell.appendChild(textLayer);
        shell.classList.add('rendered');
        state.rendered.add(pageNumber);
        if (state.progressEl) state.progressEl.textContent = t('pdfLoaded', { current:Math.min(state.rendered.size, state.total), total:state.total });
        renderPdfJsSelectableText(state, page, viewport, textLayer, epoch);
    } catch (err) {
        const shell = state.pagesEl.querySelector('[data-page="' + pageNumber + '"]');
        if (shell) shell.innerHTML = `<div class="pdf-page-error">${esc(err && err.message ? err.message : t('previewErrorTitle'))}</div>`;
    } finally {
        state.rendering.delete(pageNumber);
    }
}

async function renderPdfJsSelectableText(state, page, viewport, container, epoch) {
    try {
        const pdfjs = await ensurePdfJs();
        if (pdfPreviewState !== state || epoch !== (state.renderEpoch || 0) || !container.isConnected) return;
        const textContentSource = await page.getTextContent({ includeMarkedContent:true, disableNormalization:true });
        if (pdfPreviewState !== state || epoch !== (state.renderEpoch || 0) || !container.isConnected) return;
        const layer = new pdfjs.TextLayer({ textContentSource, container, viewport });
        container._pdfTextLayer = layer;
        await layer.render();
        if (pdfPreviewState !== state || epoch !== (state.renderEpoch || 0) || !container.isConnected) {
            try { layer.cancel(); } catch (_) {}
            return;
        }
        bindPdfJsSelectableLayer(container);
        container.classList.add('ready');
    } catch (err) {
        console.warn('PDF text layer unavailable', err);
        container.classList.add('unavailable');
    }
}

function bindPdfJsSelectableLayer(layer) {
    if (!layer || pdfJsSelectableLayers.has(layer)) return;
    layer.tabIndex = 0;
    const end = document.createElement('div');
    end.className = 'endOfContent';
    layer.appendChild(end);
    layer.addEventListener('mousedown', () => layer.classList.add('selecting'));
    layer.addEventListener('copy', event => {
        const selection = document.getSelection();
        if (!selection || selection.rangeCount === 0) return;
        const text = selection.toString();
        if (!text) return;
        event.clipboardData?.setData('text/plain', text.replace(/\u0000/g, ''));
        event.preventDefault();
        event.stopPropagation();
    });
    pdfJsSelectableLayers.set(layer, end);
    ensurePdfJsSelectionEvents();
}

function unregisterPdfJsSelectableLayers(root = null) {
    const layers = Array.from(pdfJsSelectableLayers.keys());
    layers.forEach(layer => {
        if (!root || layer === root || root.contains?.(layer) || !layer.isConnected) {
            try { layer._pdfTextLayer?.cancel(); } catch (_) {}
            pdfJsSelectableLayers.delete(layer);
        }
    });
}

function ensurePdfJsSelectionEvents() {
    if (pdfJsSelectionEventsBound) return;
    pdfJsSelectionEventsBound = true;
    document.addEventListener('pointerdown', () => { pdfJsSelectionPointerDown = true; });
    document.addEventListener('pointerup', () => {
        pdfJsSelectionPointerDown = false;
        resetPdfJsInactiveSelections();
    });
    window.addEventListener('blur', () => {
        pdfJsSelectionPointerDown = false;
        resetPdfJsInactiveSelections();
    });
    document.addEventListener('keyup', () => {
        if (!pdfJsSelectionPointerDown) resetPdfJsInactiveSelections();
    });
    document.addEventListener('selectionchange', syncPdfJsSelectionEnd);
}

function resetPdfJsInactiveSelections(activeLayers = new Set()) {
    for (const [layer, end] of Array.from(pdfJsSelectableLayers.entries())) {
        if (!layer.isConnected) {
            pdfJsSelectableLayers.delete(layer);
            continue;
        }
        if (activeLayers.has(layer)) continue;
        layer.appendChild(end);
        end.style.width = '';
        end.style.height = '';
        end.style.userSelect = '';
        layer.classList.remove('selecting');
    }
}

function syncPdfJsSelectionEnd() {
    const selection = document.getSelection();
    if (!selection || selection.rangeCount === 0) {
        resetPdfJsInactiveSelections();
        pdfJsPreviousSelectionRange = null;
        return;
    }
    const activeLayers = new Set();
    for (let i = 0; i < selection.rangeCount; i++) {
        const range = selection.getRangeAt(i);
        for (const layer of Array.from(pdfJsSelectableLayers.keys())) {
            if (!layer.isConnected) {
                pdfJsSelectableLayers.delete(layer);
                continue;
            }
            try {
                if (range.intersectsNode(layer)) activeLayers.add(layer);
            } catch (_) {}
        }
    }
    resetPdfJsInactiveSelections(activeLayers);
    activeLayers.forEach(layer => layer.classList.add('selecting'));
    if (!activeLayers.size) {
        pdfJsPreviousSelectionRange = null;
        return;
    }
    const range = selection.getRangeAt(0);
    const modifyStart = pdfJsPreviousSelectionRange &&
        (range.compareBoundaryPoints(Range.END_TO_END, pdfJsPreviousSelectionRange) === 0 ||
         range.compareBoundaryPoints(Range.START_TO_END, pdfJsPreviousSelectionRange) === 0);
    let anchor = modifyStart ? range.startContainer : range.endContainer;
    if (anchor.nodeType === Node.TEXT_NODE) anchor = anchor.parentNode;
    if (!anchor || !anchor.parentElement) return;
    if (!modifyStart && range.endOffset === 0) {
        while (anchor && !anchor.previousSibling && anchor.parentNode && !anchor.classList?.contains('textLayer')) {
            anchor = anchor.parentNode;
        }
        if (anchor?.previousSibling) anchor = anchor.previousSibling;
    }
    const parentLayer = anchor.parentElement?.closest('.pdfjs-text-layer');
    const end = parentLayer ? pdfJsSelectableLayers.get(parentLayer) : null;
    if (end) {
        end.style.width = parentLayer.style.width;
        end.style.height = parentLayer.style.height;
        end.style.userSelect = 'text';
        anchor.parentElement.insertBefore(end, modifyStart ? anchor : anchor.nextSibling);
    }
    pdfJsPreviousSelectionRange = range.cloneRange();
}

async function renderPdfJsThumb(state, pageNumber) {
    if (!state.doc || !pageNumber || state.thumbRendered.has(pageNumber) || state.thumbRendering.has(pageNumber)) return;
    const epoch = state.renderEpoch || 0;
    state.thumbRendering.add(pageNumber);
    try {
        const page = await state.doc.getPage(pageNumber);
        if (pdfPreviewState !== state || epoch !== (state.renderEpoch || 0)) return;
        const thumb = state.thumbsEl.querySelector('[data-page="' + pageNumber + '"] .pdf-thumb-canvas-wrap');
        if (!thumb) return;
        const base = page.getViewport({ scale:1, rotation:state.rotation });
        const viewport = page.getViewport({ scale:118 / base.width, rotation:state.rotation });
        const canvas = document.createElement('canvas');
        canvas.className = 'pdf-thumb-canvas';
        await paintPdfPageToCanvas(canvas, page, viewport);
        if (pdfPreviewState !== state || epoch !== (state.renderEpoch || 0)) return;
        thumb.innerHTML = '';
        thumb.appendChild(canvas);
        state.thumbRendered.add(pageNumber);
    } finally {
        state.thumbRendering.delete(pageNumber);
    }
}

function paintPdfPageToCanvas(canvas, page, viewport) {
    const dpr = Math.max(1, Math.min(2, window.devicePixelRatio || 1));
    canvas.width = Math.floor(viewport.width * dpr);
    canvas.height = Math.floor(viewport.height * dpr);
    canvas.style.width = viewport.width + 'px';
    canvas.style.height = viewport.height + 'px';
    const ctx = canvas.getContext('2d', { alpha:false });
    return page.render({ canvasContext:ctx, viewport, transform:[dpr, 0, 0, dpr, 0, 0] }).promise;
}

function setPdfJsZoom(state, zoom) {
    state.zoom = Math.max(0.45, Math.min(2.6, Number(zoom) || 1));
    rerenderPdfJsPages(state);
}

function rerenderPdfJsPages(state) {
    if (!state || state.mode !== 'pdfjs') return;
    const current = state.currentPage || 1;
    unregisterPdfJsSelectableLayers(state.pdf);
    state.rendered.clear();
    state.rendering.clear();
    state.thumbRendered.clear();
    state.thumbRendering.clear();
    state.renderEpoch = (state.renderEpoch || 0) + 1;
    buildPdfJsPageShells(state);
    observePdfJsPages(state);
    updatePdfJsToolbar(state);
    requestAnimationFrame(() => scrollToPdfJsPage(state, current, false));
    renderPdfJsPage(state, current);
    renderPdfJsThumb(state, current);
}

function scrollToPdfJsPage(state, pageNumber, smooth = true) {
    const target = Math.max(1, Math.min(state.total || 1, Number(pageNumber) || 1));
    const shell = state.pagesEl.querySelector('[data-page="' + target + '"]');
    if (shell) shell.scrollIntoView({ block:'start', behavior:smooth && settings.animationsEnabled !== false ? 'smooth' : 'auto' });
    state.currentPage = target;
    updatePdfJsToolbar(state);
    renderPdfJsPage(state, target);
    renderPdfJsThumb(state, target);
}

function updatePdfJsCurrentPage(state) {
    if (!state || !state.scrollEl || !state.pagesEl) return;
    const center = state.scrollEl.getBoundingClientRect().top + state.scrollEl.clientHeight * .42;
    let best = state.currentPage || 1;
    let bestDistance = Infinity;
    state.pagesEl.querySelectorAll('[data-page]').forEach(page => {
        const rect = page.getBoundingClientRect();
        const distance = Math.abs(rect.top - center);
        if (distance < bestDistance) {
            bestDistance = distance;
            best = Number(page.dataset.page) || best;
        }
    });
    if (best !== state.currentPage) {
        state.currentPage = best;
        updatePdfJsToolbar(state);
        renderPdfJsThumb(state, best);
    }
}

function updatePdfJsToolbar(state) {
    if (!state) return;
    if (state.pageInput && document.activeElement !== state.pageInput) state.pageInput.value = String(state.currentPage || 1);
    if (state.zoomEl) state.zoomEl.textContent = Math.round((state.zoom || 1) * 100) + '%';
    state.thumbsEl?.querySelectorAll('.pdf-thumb').forEach(btn => {
        btn.classList.toggle('active', Number(btn.dataset.page) === state.currentPage);
    });
}

function renderPdfTextLayer(runs) {
    const layer = document.createElement('div');
    layer.className = 'pdf-text-layer';
    (Array.isArray(runs) ? runs : []).forEach(run => {
        if (!run || !run.text) return;
        const span = document.createElement('span');
        span.className = 'pdf-text-run';
        span.textContent = run.text;
        span.dataset.x = clampPercent(run.x);
        span.dataset.y = clampPercent(run.y);
        span.dataset.w = clampPercent(run.w, 100);
        span.dataset.h = clampPercent(run.h, 100);
        span.dataset.fs = Number(run.fs) || 0.012;
        span.style.left = span.dataset.x + '%';
        span.style.top = span.dataset.y + '%';
        span.style.height = span.dataset.h + '%';
        layer.appendChild(span);
    });
    return layer;
}

function layoutPdfTextLayer(section) {
    if (!section) return;
    const width = section.clientWidth || 1;
    const height = section.clientHeight || 1;
    section.querySelectorAll('.pdf-text-run').forEach(span => {
        const ratio = Number(span.dataset.fs) || 0.012;
        const desiredWidth = Math.max(1, width * (Number(span.dataset.w) || 0) / 100);
        const desiredHeight = Math.max(1, height * (Number(span.dataset.h) || 0) / 100);
        const fontSize = Math.max(5, Math.min(48, width * ratio));
        span.style.fontSize = fontSize + 'px';
        span.style.lineHeight = Math.max(fontSize, desiredHeight) + 'px';
        span.style.transform = 'none';
        span.style.width = 'auto';
        const measured = span.scrollWidth || span.getBoundingClientRect().width || desiredWidth;
        const scale = Math.max(0.35, Math.min(3.2, desiredWidth / Math.max(1, measured)));
        span.style.transform = 'scaleX(' + scale.toFixed(4) + ')';
    });
}

function layoutAllPdfTextLayers() {
    document.querySelectorAll('.pdf-page').forEach(layoutPdfTextLayer);
}

function clampPercent(value, fallback = 0) {
    const n = Number(value);
    return Math.max(0, Math.min(100, Number.isFinite(n) ? n : fallback));
}

function requestNextPdfBatch() {
    const st = pdfPreviewState;
    if (!st || st.loading || st.done || !st.total || !window.bridge || !window.bridge.requestPdfPages) return;
    const start = st.nextPage;
    if (start > st.total) {
        st.done = true;
        updatePdfProgress();
        return;
    }
    const count = Math.min(st.batchSize || PDF_DEFAULT_BATCH_SIZE, st.total - start + 1);
    st.loading = true;
    updatePdfProgress(start);
    window.bridge.requestPdfPages(st.threadId, start, count);
}

function maybeLoadMorePdfPages() {
    const st = pdfPreviewState;
    if (!st || st.loading || st.done) return;
    const pdf = getActivePdfDoc(st.threadId);
    if (!pdf) return;
    const remaining = pdf.scrollHeight - pdf.scrollTop - pdf.clientHeight;
    const threshold = Math.max(720, pdf.clientHeight * 1.4);
    if (remaining <= threshold) requestNextPdfBatch();
}

function updatePdfProgress(loadingPage = null) {
    const st = pdfPreviewState;
    if (!st) return;
    const progress = getActivePdfDoc(st.threadId)?.querySelector('.pdf-progress');
    if (!progress) return;
    if (st.done) {
        progress.textContent = t('pdfLoaded', { current:st.total, total:st.total });
        return;
    }
    progress.textContent = st.loading
        ? t('pdfProgress', { current:loadingPage || st.nextPage, total:st.total })
        : t('pdfLoaded', { current:Math.min(st.loaded, st.total), total:st.total });
}

window._onStatus  = (m,l) => setStatus(m, l);
window._onError   = m     => setStatus(t('errorPrefix') + m, false);
window._onNonfatalError = message => {
    nonfatalMessages.push(String(message));
    showNextNonfatalError();
};
window._onUploadConflict = (requestId, payload) => openUploadConflict(requestId, payload || {});
window._onPreviewCacheCleared = () => {
    setStatus(t('cacheCleared'), false);
    updatePreviewCacheSize(0);
    scheduleVisibleThumbnails();
};
window._onPreviewCacheSize = bytes => updatePreviewCacheSize(bytes);
window._onMarkdownSaved = (id, payload) => finishMarkdownAutoSave(id, payload || {});
window._onMarkdownSaveError = (id, msg) => failMarkdownAutoSave(id, msg || '');
window._onMarkdownImageReady = (id, payload) => {
    const data = payload || {};
    if (!data.url) return;
    if (editorImageState && editorImageState.entry && editorImageState.entry.id === id) {
        insertEditorImage(editorImageState.entry, editorImageState.selection, data.url, $('editor-image-alt').value.trim() || data.name || '');
        closeEditorImageDialog();
        return;
    }
    const pending = pendingPastedMarkdownImages.get(id);
    if (pending && pending.entry) {
        pendingPastedMarkdownImages.delete(id);
        insertEditorImage(pending.entry, pending.selection, data.url, pending.alt || data.name || '');
        setStatus(t('editorSaved'), false);
    }
};
window._onMarkdownImageError = (id, msg) => {
    if (editorImageState && editorImageState.entry && editorImageState.entry.id === id) {
        $('editor-image-status').textContent = msg || t('editorSaveError');
    }
    pendingPastedMarkdownImages.delete(id);
    setStatus(t('errorPrefix') + (msg || t('editorSaveError')), false);
};
window._onMarkdownImageCancelled = id => {
    if (editorImageState && editorImageState.entry && editorImageState.entry.id === id) {
        $('editor-image-status').textContent = '';
    }
    pendingPastedMarkdownImages.delete(id);
};
window._onEncryptedMarkdownImageReady = (id, reference, url) => {
    const entry = [...markdownTabs.values()].find(tab => tab.imageViewId === id);
    if (!entry) {
        if (url) window.bridge?.closePreview(id);
        return;
    }
    entry.loadingImages.delete(reference);
    if (!url) return;
    entry.editor.querySelectorAll('img').forEach(img => {
        if (img.dataset.organessoniumImage === reference) {
            img.src = url;
        }
    });
};
window._onEncryptionSettingsChanged = (mode, customKeyAvailable) => {
    settings.encryptionMode = mode === 'custom' ? 'custom' : 'standard';
    encryptionSelection = settings.encryptionMode;
    settings.customKeyAvailable = customKeyAvailable === true;
    syncEncryptionSettings();
    setStatus(t('encryptionUpdated'), false);
};
window._onEncryptionKeyExported = () => setStatus(t('encryptionExported'), false);
window._onEncryptionKeyImported = legacy => setStatus(t(legacy === true ? 'encryptionImportedLegacy' : 'encryptionImported'), false);
window._onRecoveryPasswordRequired = requestId => {
    if (typeof requestId === 'string' && requestId) openRecoveryPasswordDialog('import', requestId);
};
function canUseWorkspaceFileInput() {
    return activeWorkspaceTab === 'files' && activeLibraryView === 'files' &&
        !isSettingsOpen() && previewOverlay.classList.contains('hidden');
}

function syncWorkspaceFileInput() {
    const allowed = canUseWorkspaceFileInput();
    if (allowed === workspaceFileInputAllowed) return;
    workspaceFileInputAllowed = allowed;
    document.body.toggleAttribute('data-workspace-file-input', allowed);
    window.bridge?.setWorkspaceFileInput?.(allowed);
    if (!allowed) window._onDragLeave();
}

function positionFileDropOverlay() {
    const {left, top, width, height} = $('main-area').getBoundingClientRect();
    Object.assign(dragOverlay.style, {left:left + 'px', top:top + 'px', width:width + 'px', height:height + 'px'});
}

window._onDragOver = () => {
    if (!canUseWorkspaceFileInput() || dragOverlay.classList.contains('drag-active')) return;
    stopWorkspacePointerGestures();
    positionFileDropOverlay();
    $('main-area').classList.add('file-drop-active');
    dragOverlay.classList.add('drag-active');
    dragOverlay.setAttribute('aria-hidden', 'false');
};
window._onDragLeave = () => {
    $('main-area').classList.remove('file-drop-active');
    dragOverlay.classList.remove('drag-active');
    dragOverlay.setAttribute('aria-hidden', 'true');
};

function setupWorkspaceFileInput() {
    const hasFiles = event => event.dataTransfer?.types.includes('Files');
    window.addEventListener('dragover', event => {
        if (!hasFiles(event)) return;
        event.preventDefault();
        event.dataTransfer.dropEffect = canUseWorkspaceFileInput() ? 'copy' : 'none';
        window._onDragOver();
    });
    window.addEventListener('dragleave', event => {
        if (hasFiles(event) && !event.relatedTarget &&
            (event.clientX <= 0 || event.clientY <= 0 || event.clientX >= innerWidth || event.clientY >= innerHeight))
            window._onDragLeave();
    });
    window.addEventListener('drop', event => {
        if (!hasFiles(event)) return;
        event.preventDefault();
        window._onDragLeave();
    });
    window.addEventListener('wheel', event => {
        if (dragOverlay.classList.contains('drag-active')) event.preventDefault();
    }, { capture:true, passive:false });
    window.addEventListener('blur', window._onDragLeave);
    window.addEventListener('resize', () => {
        if (dragOverlay.classList.contains('drag-active')) positionFileDropOverlay();
    });
    document.addEventListener('copy', copyLibrarySelection);
    document.addEventListener('paste', pasteIntoLibrary);
    document.addEventListener('keydown', event => {
        if (!event.isTrusted || event.defaultPrevented || event.repeat || !(event.ctrlKey || event.metaKey) ||
            event.shiftKey || event.altKey || event.key.toLowerCase() !== 'v' || !canPasteInLibrary(event.target)) return;
        nativePaste = { destination:currentPath, started:performance.now(), result:askNativeClipboard(currentPath) };
    });
}

function canUseLibraryClipboard(target) {
    return activeWorkspaceTab === 'files' && !isSettingsOpen() && previewOverlay.classList.contains('hidden') &&
        !document.querySelector('.modal-overlay:not(.hidden)') &&
        !target?.closest?.('input,textarea,select,[contenteditable]:not([contenteditable="false"])');
}

function canPasteInLibrary(target) {
    return activeLibraryView === 'files' && canUseLibraryClipboard(target);
}

function copyLibrarySelection(event) {
    if (!event.clipboardData || event.defaultPrevented || (!copyFromMenu &&
        (!canUseLibraryClipboard(event.target) || window.getSelection()?.toString()))) return;
    const selected = copyFromMenu || getSelectedApps();
    const files = (selected.length ? selected : [focusedFileApp()])
        .filter(app => app?.metadataMessageId && !isFolderApp(app) && !isTrashApp(app));
    if (!files.length) return;
    libraryClipboard = { id:crypto.randomUUID(), files:files.map(app => app.metadataMessageId) };
    event.clipboardData.setData(libraryClipboardFormat, libraryClipboard.id);
    event.clipboardData.setData('text/plain', files.map(app => app.name).join('\n'));
    event.preventDefault();
}

function copyLibraryContextItems(items) {
    copyFromMenu = items;
    try { document.execCommand('copy'); }
    finally { copyFromMenu = null; }
}

function waitForClipboardReply(pending, requestId, send) {
    return new Promise(resolve => {
        const timer = setTimeout(() => finish(null), 15000);
        function finish(result) {
            clearTimeout(timer);
            pending.delete(requestId);
            resolve(result);
        }
        pending.set(requestId, finish);
        send();
    });
}

window._onClipboardPathsHandled = (id, accepted) => clipboardPathReplies.get(id)?.(accepted);
window._onClipboardFileWritten = (id, error) => clipboardFileReplies.get(id)?.({error});

function askNativeClipboard(destination) {
    const id = crypto.randomUUID().replaceAll('-', '');
    return waitForClipboardReply(clipboardPathReplies, id, () => window.bridge.pasteLocalFiles(id, destination));
}

function pasteCopiedLibraryFiles(destination) {
    if (libraryClipboard && canPasteInLibrary(null) && currentPath === destination)
        window.bridge.pasteLibraryFiles(JSON.stringify(libraryClipboard.files), destination);
}

async function pasteIntoLibrary(event) {
    if (!event.isTrusted || event.defaultPrevented || !event.clipboardData || !canPasteInLibrary(event.target)) return;
    const destination = currentPath;
    const previous = nativePaste;
    nativePaste = null;
    if (libraryClipboard && event.clipboardData.getData(libraryClipboardFormat) === libraryClipboard.id) {
        event.preventDefault();
        pasteCopiedLibraryFiles(destination);
        return;
    }
    const files = [...event.clipboardData.files];
    const paths = previous?.destination === destination && performance.now() - previous.started < 1500
        ? previous.result : askNativeClipboard(destination);
    if (!files.length) return;
    event.preventDefault();
    if (await paths || stagingClipboardFiles) return;

    stagingClipboardFiles = true;
    try {
        for (const file of files) {
            if (!canPasteInLibrary(null) || currentPath !== destination) break;
            await stageClipboardFile(file, destination);
        }
    } catch (error) {
        window._onNonfatalError(error.message || t('clipboardFileFailed'));
    } finally {
        stagingClipboardFiles = false;
    }
}

async function stageClipboardFile(file, destination) {
    const id = crypto.randomUUID().replaceAll('-', '');
    async function sendAndWait(send) {
        const reply = await waitForClipboardReply(clipboardFileReplies, id, send);
        if (!reply || reply.error) throw new Error(reply?.error || t('clipboardFileFailed'));
    }
    try {
        await sendAndWait(() => window.bridge.beginClipboardFile(id, destination, file.name || 'clipboard.png', file.size));
        for (let offset = 0; offset < file.size; offset += clipboardBlockBytes) {
            const block = file.slice(offset, offset + clipboardBlockBytes);
            const data = await new Promise((resolve, reject) => {
                const reader = new FileReader();
                reader.onload = () => resolve(String(reader.result).split(',', 2)[1]);
                reader.onerror = () => reject(new Error(t('clipboardFileFailed')));
                reader.readAsDataURL(block);
            });
            await sendAndWait(() => window.bridge.appendClipboardFile(id, offset, data));
        }
        await sendAndWait(() => window.bridge.finishClipboardFile(id));
    } catch (error) {
        window.bridge.cancelClipboardFile(id);
        throw error;
    }
}
window._onPathChosen = (type, path) => {
    if (type==='download') { $('setting-dlpath').value  = path; settings.downloadPath = path; }
    else if (type==='data') { $('setting-datapath').value = path; settings.dataPath = path; }
    else return;
    queueSettingsSave();
};

function updateTransferPauseButton(container, id, index, status) {
    if (!container) return;
    let button = container.querySelector('.transfer-pause-toggle');
    if (!button) {
        const original = document.createElement('span'); original.className = 'transfer-default-icon';
        while (container.firstChild) original.appendChild(container.firstChild);
        container.appendChild(original);
        button = document.createElement('button'); button.type = 'button'; button.className = 'transfer-pause-toggle';
        button.addEventListener('click', event => {
            event.stopPropagation();
            button.disabled = true;
            window.bridge?.toggleTransferPause?.(id, index);
        });
        container.appendChild(button);
    }
    const paused = status === 'paused';
    button.disabled = status === 'finalizing' || uploadTerminalStates.has(status);
    const action = paused ? 'play_arrow' : 'pause';
    if (button.dataset.action !== action) {
        button.dataset.action = action;
        button.innerHTML = icon(action, 17);
    }
    button.setAttribute('aria-label', t(paused ? 'resumeTransfer' : 'pauseTransfer'));
    button.title = button.getAttribute('aria-label');
    container.classList.toggle('transfer-paused', paused);
    container.classList.toggle('transfer-controllable', !button.disabled);
}

window._opsTransferResumed = (id, index = -1) => {
    if (index >= 0) {
        const batch = uploadBatches.get(id);
        if (batch) updateUploadFile(batch, index, 'queued', -1, t('queuedUpload'), true, true);
    } else {
        const item = $('op-' + id);
        if (item) {
            item.dataset.opStatus = 'active';
            if (item.dataset.opType === 'download') transferRateStates.delete(id);
        }
    }
};

function removeOperation(item) {
    const id = item.dataset.operationId;
    transferRateStates.delete(id);
    if (uploadBatches.delete(id)) scheduleUploadRows();
    item.remove();
    if (!opsList.children.length) opsPanel.classList.add('hidden');
    refreshOpsTitle();
}

window._opsRemove = id => {
    const item = $('op-' + id);
    if (item) removeOperation(item);
};

window._opsClearTransferFailure = transferId => {
    for (const item of Array.from(opsList.children))
        if (item.dataset.opStatus === 'error' && item.dataset.failedTransferId === transferId) removeOperation(item);
};

function operationIcon(type) {
    return {upload:'upload','folder-preparation':'create_new_folder',delete:'delete',cleanup:'delete',move:'drive_file_move',
        createFolder:'create_new_folder',rename:'edit',trash:'delete',restore:'restore_from_trash',releaseStorage:'delete_sweep'}[type] || 'download';
}

window._opsAdd = (id, type, name) => {
    window._opsRemove(id);
    opsPanel.classList.remove('hidden');
    const item = document.createElement('div');
    item.className = 'op-item';
    item.id = 'op-' + id;
    item.dataset.operationId = id;
    item.dataset.opType = type || 'download';
    item.dataset.opStatus = 'active';
    item.classList.toggle('op-cleanup-indeterminate', type === 'cleanup');
    item.innerHTML = `<span class="op-icon ${type}">${icon(operationIcon(type),17)}</span>
        <div class="op-info">
            <div class="op-header"><div class="op-name">${esc(truncate(name || opTypeTitle(type),34))}</div></div>
            <div class="op-msg" id="op-msg-${id}">${esc(t('waiting'))}</div>
            <div class="op-meta"><span class="op-speed hidden" id="op-speed-${id}"></span><div class="op-eta hidden" id="op-eta-${id}"></div></div>
            <div class="op-check hidden" id="op-check-${id}"></div>
            <div class="op-progress-line"><div class="op-progress"><div class="op-progress-bar" id="op-progress-${id}" style="width:0%"></div></div><span class="op-percent" id="op-percent-${id}">0%</span></div>
        </div>`;
    opsList.appendChild(item);
    if (type === 'download') showPreviewDownloadNotice(name);
    if (['upload','download'].includes(type)) updateTransferPauseButton(item.querySelector('.op-icon'), id, -1, 'active');
    if (type === 'cleanup') { item.setAttribute('aria-busy', 'true'); $('op-percent-' + id).textContent = '…'; }
    opsList.scrollTop = opsList.scrollHeight;
    refreshOpsTitle();
};

let previewDownloadNoticeTimer = 0;
function showPreviewDownloadNotice(name) {
    if (previewOverlay.classList.contains('hidden')) return;
    const fullscreen = document.fullscreenElement;
    (fullscreen && previewOverlay.contains(fullscreen) ? fullscreen : previewOverlay).appendChild(previewDownloadNotice);
    previewDownloadNotice.textContent = t('previewDownloadQueued', {name:truncate(name || t('download'), 72)});
    previewDownloadNotice.classList.remove('hidden');
    clearTimeout(previewDownloadNoticeTimer);
    previewDownloadNoticeTimer = setTimeout(() => previewDownloadNotice.classList.add('hidden'), 4500);
}

window._opsUploadBatch = (id, names, sizes) => {
    opsPanel.classList.remove('hidden');
    const safeNames = Array.isArray(names) ? names : [];
    const existing = $('op-' + id);
    if (existing) existing.remove();
    const item = document.createElement('section');
    item.className = 'op-batch';
    item.id = 'op-' + id;
    item.dataset.operationId = id;
    item.dataset.opType = 'upload';
    item.dataset.opStatus = 'active';
    item.dataset.itemCount = String(safeNames.length);
    item.innerHTML = `<div class="op-batch-summary">
            <span id="op-msg-${id}">${esc(t('startingUploads'))}</span>
            <button type="button" class="op-batch-cancel">${esc(t('cancelUpload'))}</button>
        </div>
        <div class="op-batch-track-line"><div class="op-batch-track"><span id="op-progress-${id}" style="width:0%"></span></div><span class="op-percent" id="op-percent-${id}">0%</span></div>
        <div class="op-eta hidden" id="op-eta-${id}"></div>
        <div class="op-file-list"><div class="op-file-spacer" aria-hidden="true"></div><div class="op-file-spacer" aria-hidden="true"></div></div>`;
    item.querySelector('.op-batch-cancel').addEventListener('click', e => {
        e.stopPropagation();
        requestCancelUploadBatch(id);
    });
    const files = safeNames.map((name, index) => ({
        name, size:Math.max(1, Number(sizes?.[index]) || 1), status:'queued', progress:0, message:'', cancelling:false
    }));
    const list = item.querySelector('.op-file-list');
    const batch = {
        id, item, files, list, top:list.firstElementChild, bottom:list.lastElementChild, visible:new Map(),
        weight:files.reduce((sum, file) => sum + file.size, 0), progress:0, completed:0, finished:0, finalizing:0
    };
    uploadBatches.set(id, batch);
    list.addEventListener('click', e => {
        const button = e.target.closest('.op-file-cancel');
        if (!button) return;
        e.stopPropagation();
        const index = Number(button.dataset.fileIndex);
        const file = files[index];
        if (!file || file.cancelling || uploadTerminalStates.has(file.status)) return;
        file.cancelling = true;
        paintUploadRow(batch, index, batch.visible.get(index));
        if (window.bridge?.cancelUploadFile) window.bridge.cancelUploadFile(id, index);
    });
    opsList.appendChild(item);
    renderUploadRows(batch);
    refreshOpsTitle();
};

function createUploadRow(batch, index) {
    const file = batch.files[index];
    const suffix = batch.id + '-' + index;
    const row = document.createElement('div');
    row.id = 'op-file-' + suffix;
    row.className = 'op-file-row';
    row.innerHTML = `<span class="op-file-icon">${icon(fileIcon(fileType(file.name)),16)}</span>
        <div class="op-file-copy">
            <div class="op-file-name" title="${esc(file.name)}">${esc(file.name)}</div>
            <div class="op-file-detail" id="op-file-detail-${suffix}"></div>
        </div>
        <span class="op-file-percent" id="op-file-percent-${suffix}"></span>
        <span class="op-file-action">
            <span class="op-file-progress" id="op-file-progress-${suffix}"></span>
            <button type="button" class="op-file-cancel" data-file-index="${index}" aria-label="${esc(t('cancelFileUpload'))}: ${esc(file.name)}">${icon('close',16)}</button>
        </span>`;
    paintUploadRow(batch, index, row);
    return row;
}

function paintUploadRow(batch, index, row) {
    if (!row) return;
    const file = batch.files[index];
    const previousStatus = row.dataset.fileStatus;
    row.dataset.fileStatus = file.status;
    if (previousStatus !== file.status) updateTransferPauseButton(row.querySelector('.op-file-icon'), batch.id, index, file.status);
    const cancelButton = row.querySelector('.op-file-cancel');
    cancelButton.disabled = file.cancelling || uploadTerminalStates.has(file.status);
    const detail = row.querySelector('.op-file-detail');
    const message = file.cancelling ? t('cancellingFileUpload') : file.status === 'queued' ? t('queuedUpload') : file.message;
    if (detail.textContent !== message) detail.textContent = message;
    const indicator = row.querySelector('.op-file-progress');
    const percent = Math.round(file.progress) + '%';
    if (row.dataset.progress !== String(file.progress)) {
        row.dataset.progress = String(file.progress);
        indicator.style.setProperty('--progress', file.progress);
        indicator.setAttribute('aria-label', percent);
        row.querySelector('.op-file-percent').textContent = percent;
    }
    if (previousStatus !== file.status) {
        indicator.className = 'op-file-progress ' + file.status;
        const symbol = {done:'check',waiting:'schedule',paused:'pause',error:'error',cancelled:'block'}[file.status];
        indicator.innerHTML = symbol ? icon(symbol,15) : '';
    }
    indicator.classList.toggle('has-progress', file.progress > 0 && !uploadTerminalStates.has(file.status));
}

function renderUploadRows(batch) {
    const viewport = $('ops-body');
    const height = viewport.clientHeight;
    const offset = batch.list.getBoundingClientRect().top - viewport.getBoundingClientRect().top;
    const count = batch.files.length;
    const start = Math.min(count, Math.max(0, Math.floor(-offset / uploadRowHeight) - uploadRowOverscan));
    const end = height === 0 ? start : Math.min(count, Math.max(start, Math.ceil((height - offset) / uploadRowHeight) + uploadRowOverscan));
    if (start === batch.start && end === batch.end) return;
    batch.start = start;
    batch.end = end;
    batch.top.style.height = start * uploadRowHeight + 'px';
    batch.bottom.style.height = (count - end) * uploadRowHeight + 'px';
    for (const [index, row] of batch.visible) {
        if (index >= start && index < end) continue;
        row.remove();
        batch.visible.delete(index);
    }
    let next = batch.bottom;
    for (let index = end - 1; index >= start; index--) {
        let row = batch.visible.get(index);
        if (!row) {
            row = createUploadRow(batch, index);
            batch.visible.set(index, row);
            batch.list.insertBefore(row, next);
        }
        next = row;
    }
}

function scheduleUploadRows() {
    if (uploadRowsFrame || !uploadBatches.size) return;
    uploadRowsFrame = requestAnimationFrame(() => {
        uploadRowsFrame = 0;
        renderVisibleUploadRows();
    });
}

function renderVisibleUploadRows() {
    for (const batch of uploadBatches.values()) renderUploadRows(batch);
}

function updateUploadFile(batch, index, status, percent, message, refresh = true, resuming = false) {
    const file = batch.files[index];
    if (!file || uploadTerminalStates.has(file.status)) return;
    const normalizedStatus = uploadFileStates.has(status) ? status : 'active';
    if (!resuming && file.status === 'paused' && ['queued','active','processing','finalizing','waiting'].includes(normalizedStatus)) return;
    if (!resuming && file.status === 'finalizing' && ['queued','active','processing','waiting'].includes(normalizedStatus)) return;
    const incomingPercent = Number(percent);
    const previous = file.progress;
    if (Number.isFinite(incomingPercent) && incomingPercent >= 0)
        file.progress = Math.max(previous, Math.min(100, incomingPercent));
    const terminal = uploadTerminalStates.has(normalizedStatus);
    batch.progress += file.size * ((terminal ? 100 : file.progress) - previous);
    batch.completed += Number(normalizedStatus === 'done');
    batch.finished += Number(terminal);
    batch.finalizing += Number(normalizedStatus === 'finalizing') - Number(file.status === 'finalizing');
    file.status = normalizedStatus;
    if (terminal) file.cancelling = false;
    if (message) file.message = message;
    paintUploadRow(batch, index, batch.visible.get(index));
    if (refresh) refreshBatchProgress(batch.id);
}

window._opsUploadFileProgress = (id, fileIndex, status, percent, message) => {
    const batch = uploadBatches.get(id);
    if (batch) updateUploadFile(batch, fileIndex, status, percent, message);
};

window._opsUpdate = (id, status, msg) => {
    const item = $('op-'+id); if (!item) return;
    const priorStatus = item.dataset.opStatus;
    if (priorStatus === 'paused' && ['active','waiting','verifying'].includes(status)) return;
    if (priorStatus === 'verifying' && status === 'active') return;
    if (uploadTerminalStates.has(priorStatus) && !uploadTerminalStates.has(status)) return;
    item.dataset.opStatus = status || 'active';
    if (uploadTerminalStates.has(status) && item.dataset.opType === 'folder-preparation') {
        item.classList.remove('op-folder-counting');
        item.setAttribute('aria-busy', 'false');
    }
    if (uploadTerminalStates.has(status)) {
        item.classList.remove('op-library-indeterminate');
        item.setAttribute('aria-busy', 'false');
    }
    if (item.dataset.opType === 'cleanup') {
        item.setAttribute('aria-busy', status === 'active' ? 'true' : 'false');
        if (status === 'done') item.classList.remove('op-cleanup-indeterminate');
        if (status === 'active') {
            const cleanupIcon = item.querySelector('.op-icon');
            if (cleanupIcon) { cleanupIcon.className = 'op-icon cleanup'; cleanupIcon.innerHTML = icon('delete',17); }
        }
    }
    if (['done', 'cancelled', 'error', 'waiting', 'paused', 'verifying'].includes(status)) {
        const rate = transferRateStates.get(id);
        if (rate && ['waiting','paused'].includes(status)) rate.etaSamples = [];
        const etaEl = $('op-eta-' + id);
        if (etaEl) { etaEl.textContent = ''; etaEl.classList.add('hidden'); }
        $('op-speed-' + id)?.classList.add('hidden');
        if (status !== 'verifying') $('op-check-' + id)?.classList.add('hidden');
    }
    const msgEl = $('op-msg-'+id); if (msgEl) msgEl.textContent = msg;
    if (item.classList.contains('op-batch')) {
        const batch = uploadBatches.get(id);
        const removeBatch = () => { if (item.isConnected) removeOperation(item); };
        if (status === 'done') {
            setOpProgress(id, 100);
            setTimeout(removeBatch, 4500);
        } else if (batch && ['cancelled','error','waiting'].includes(status)) {
            for (let index = 0; index < batch.files.length; index++) {
                if (status === 'error' && batch.files[index].status !== 'queued') continue;
                updateUploadFile(batch, index, status, -1, msg, false);
            }
            refreshBatchProgress(id);
            if (status === 'cancelled') setTimeout(removeBatch, 4500);
        }
        refreshOpsTitle();
        return;
    }

    const iconEl = item.querySelector('.op-icon');
    if (status==='done') {
        setOpProgress(id, 100);
        if (iconEl) { iconEl.className='op-icon done'; iconEl.innerHTML=icon('check_circle',17); }
        setTimeout(()=>{ if(item.isConnected) removeOperation(item); },3000);
    } else if (status==='cancelled') {
        if (iconEl) { iconEl.className='op-icon error'; iconEl.innerHTML=icon('block',17); }
        setTimeout(()=>{ if(item.isConnected) removeOperation(item); },3500);
    } else if (status==='waiting' && iconEl) {
        iconEl.className='op-icon waiting'; iconEl.innerHTML=icon('schedule',17);
    } else if (status==='error' && iconEl) {
        iconEl.className='op-icon error'; iconEl.innerHTML=icon('error',17);
        if (msgEl) msgEl.title = msg;
        if (!item.querySelector('.op-dismiss')) {
            const dismiss = document.createElement('button');
            dismiss.type = 'button'; dismiss.className = 'op-dismiss';
            dismiss.innerHTML = icon('close', 16);
            dismiss.title = t('removeFailedTransfer');
            dismiss.setAttribute('aria-label', dismiss.title);
            dismiss.addEventListener('click', () => {
                const transferId = item.dataset.failedTransferId;
                if (!transferId) { removeOperation(item); return; }
                askConfirm(t('removeFailedTransferTitle'), t('removeFailedTransferText'), () => {
                    window.bridge?.discardFailedTransfer?.(id, transferId);
                }, 'removeFailedTransfer');
            });
            item.querySelector('.op-header').appendChild(dismiss);
        }
    } else if (status==='active' && priorStatus==='waiting' && iconEl) {
        iconEl.className='op-icon ' + item.dataset.opType;
        iconEl.innerHTML=icon(operationIcon(item.dataset.opType),17);
    }
    if (['upload','download'].includes(item.dataset.opType)) updateTransferPauseButton(iconEl, id, -1, status);
    refreshOpsTitle();
};

window._opsTransferFailure = (id, transferId, message) => {
    const item = $('op-' + id);
    if (!item) return;
    if (transferId) {
        for (const other of Array.from(opsList.children))
            if (other !== item && other.dataset.failedTransferId === transferId) removeOperation(other);
        item.dataset.failedTransferId = transferId;
    }
    window._opsUpdate(id, 'error', message);
};

window._opsFolderProgress = (id, done, total) => {
    const item = $('op-' + id);
    if (!item) return;
    item.classList.toggle('op-folder-counting', total === 0);
    item.setAttribute('aria-busy', String(total === 0));
    window._opsProgress(id, total ? done * 100 / total : 0,
        total ? t('createdUploadFolders', {done,total}) : t('readingUploadFolders'));
    if (total === 0) $('op-percent-' + id).textContent = '…';
};

window._opsLibraryProgress = (id, stage, done, total) => {
    const item = $('op-' + id);
    if (!item || uploadTerminalStates.has(item.dataset.opStatus)) return;
    if (stage === 'done') {
        item.setAttribute('aria-busy', 'false');
        window._opsUpdate(id, 'done', done > 0 ? `${t('libraryReleased')} · ${done}/${total}` : t(item.dataset.opType === 'createFolder' ? 'folderReady' : 'libraryDone'));
        return;
    }
    const label = {creating:'folderPending',queued:'libraryQueued',prepare:'libraryPreparing',index:'libraryIndex',metadata:'libraryMetadata',
        move:'libraryMoved',delete:'libraryDeleted',folders:'libraryFoldersDeleted',cleanup:'libraryReleased',
        cleanupWaiting:'libraryCleanupWaiting',retry:'libraryRetry',network:'libraryNetwork'}[stage];
    const waiting = ['queued','cleanupWaiting','retry','network'].includes(stage);
    if (!waiting) {
        if (item.dataset.libraryStage === stage) done = Math.max(done, Number(item.dataset.libraryDone) || 0);
        item.dataset.libraryStage = stage;
        item.dataset.libraryDone = String(done);
        item.dataset.libraryTotal = String(total);
    } else if (!total) {
        done = Number(item.dataset.libraryDone) || 0;
        total = Number(item.dataset.libraryTotal) || 0;
    }
    item.classList.toggle('op-library-indeterminate', !waiting && total === 0);
    item.setAttribute('aria-busy', String(!waiting));
    window._opsUpdate(id, waiting ? 'waiting' : 'active', t(label) + (total > 0 ? ` · ${done}/${total}` : ''));
    setOpProgress(id, total ? Math.min(99, done * 100 / total) : 0);
    if (!total) $('op-percent-' + id).textContent = '…';
};

window._opsDownloadCheck = (id, stage, bytes, total, complete) => {
    const item = $('op-' + id);
    const detail = $('op-check-' + id);
    if (!item || !detail || item.dataset.opStatus === 'paused' || uploadTerminalStates.has(item.dataset.opStatus)) return;
    const values = {read:fmtSize(bytes),total:fmtSize(total)};
    if (stage === 'resume') {
        detail.textContent = t('readingSavedDownload', values);
        detail.classList.toggle('hidden', Boolean(complete));
        return;
    }
    window._opsUpdate(id, 'verifying', t('verifyingDownload'));
    detail.textContent = t('verifiedDownloadBytes', values);
    detail.classList.remove('hidden');
    setOpProgress(id, total > 0 ? Math.min(99, bytes * 100 / total) : 0);
};

window._opsProgress = (id, percent, msg) => {
    const item = $('op-' + id);
    if (!item || uploadTerminalStates.has(item.dataset.opStatus)) return;
    if (item.dataset.opStatus === 'verifying') {
        item.dataset.opStatus = 'active';
        $('op-check-' + id)?.classList.add('hidden');
    }
    if (item?.dataset.batchPhase || Number(item?.dataset.batchCompleted) > 0)
        msg = t('uploadCompletedCount', { done:Number(item.dataset.batchCompleted), total:Number(item.dataset.itemCount) });
    window._opsUpdate(id, 'active', msg);
    setOpProgress(id, percent);
};

window._opsTransferMetrics = (id, direction, completedItems, totalItems, transferredBytes, totalBytes, activeTransferSeconds, rateBytes) => {
    const item = $('op-' + id);
    if (!item) return;
    const now = performance.now();
    const reportedBytes = Math.max(0, Number(transferredBytes) || 0);
    const reportedRateBytes = rateBytes == null ? reportedBytes : Math.max(0, Number(rateBytes) || 0);
    const total = Math.max(0, Number(totalBytes) || 0);
    const reportedActiveSeconds = Number(activeTransferSeconds);
    const hasActiveClock = activeTransferSeconds != null && Number.isFinite(reportedActiveSeconds) && reportedActiveSeconds >= 0;
    let state = transferRateStates.get(id);
    if (!state || state.direction !== direction || state.hasActiveClock !== hasActiveClock) {
        state = {
            direction,
            hasActiveClock,
            highWaterBytes:reportedBytes,
            highWaterRateBytes:reportedRateBytes,
            activeSeconds:hasActiveClock ? reportedActiveSeconds : 0,
            samples:[[now, reportedRateBytes, hasActiveClock ? reportedActiveSeconds : 0]],
            speed:0
        };
        transferRateStates.set(id, state);
    } else {
        const beginningReception = direction === 'download' && state.highWaterRateBytes === 0 && reportedRateBytes > 0;
        state.highWaterBytes = Math.max(state.highWaterBytes, reportedBytes);
        state.highWaterRateBytes = Math.max(state.highWaterRateBytes, reportedRateBytes);
        if (hasActiveClock) {
            state.activeSeconds = Math.max(state.activeSeconds, reportedActiveSeconds);
            state.samples.push([now, state.highWaterRateBytes, state.activeSeconds]);
            while (state.samples.length > 1 && state.activeSeconds - state.samples[1][2] >= 60) state.samples.shift();
            const baseline = state.samples[0];
            const elapsed = state.activeSeconds - baseline[2];
            state.speed = elapsed >= 1
                ? Math.max(0, state.highWaterRateBytes - baseline[1]) / elapsed
                : 0;
        } else {
            if (beginningReception) state.samples = [];
            state.samples.push([now, state.highWaterRateBytes, 0]);
            const cutoff = now - 60000;
            while (state.samples.length > 1 && state.samples[1][0] <= cutoff) state.samples.shift();
            const baseline = state.samples[0];
            const elapsed = now - baseline[0];
            state.speed = elapsed >= 1000
                ? Math.max(0, state.highWaterRateBytes - baseline[1]) / (elapsed / 1000)
                : 0;
        }
    }
    const bytes = state.highWaterBytes;
    const completed = Math.max(Number(item.dataset.batchCompleted) || 0, Number(item.dataset.metricCompleted) || 0, Number(completedItems) || 0);
    state.etaSamples ||= [];
    state.etaSamples.push([now,bytes,completed]);
    const largeBatch = direction === 'upload' && totalItems >= 256;
    const etaWindow = largeBatch ? 300000 : 60000;
    while (state.etaSamples.length > 1 && state.etaSamples[1][0] <= now - etaWindow) state.etaSamples.shift();
    const etaBaseline = state.etaSamples[0];
    const wallSeconds = (now - etaBaseline[0]) / 1000;
    const logicalRate = wallSeconds >= 1 ? Math.max(0,bytes - etaBaseline[1]) / wallSeconds : 0;
    const completedRate = wallSeconds >= 1 ? Math.max(0,completed - etaBaseline[2]) / wallSeconds : 0;

    item.dataset.metricDirection = direction === 'upload' ? 'upload' : 'download';
    item.dataset.metricCompleted = String(Math.max(0, completed));
    item.dataset.metricTotal = String(Math.max(1, Number(totalItems) || 1));
    item.dataset.metricSpeed = formatTransferRate(state.speed);
    item.dataset.metricReady = 'true';
    item.dataset.metricBytes = String(bytes);
    item.dataset.metricByteTotal = String(total);
    const rateLabel = $('op-speed-' + id);
    if (rateLabel && direction === 'download') {
        rateLabel.textContent = item.dataset.metricSpeed;
        rateLabel.classList.toggle('hidden', item.dataset.opStatus !== 'active');
    }

    const etaEl = $('op-eta-' + id);
    if (etaEl) {
        const remaining = Math.max(0, total - bytes);
        const payloadRate = direction === 'download' ? state.speed : logicalRate;
        const payloadEta = payloadRate > 0 && remaining > 0 ? remaining / payloadRate : 0;
        const publicationEta = direction === 'upload' && Number(totalItems) > 1 && completedRate > 0
            ? Math.max(0,Number(totalItems) - completed) / completedRate : 0;
        const sampling = largeBatch && (wallSeconds < 20 || completedRate === 0 || (remaining > 0 && !logicalRate));
        const etaSeconds = sampling ? 0 : Math.max(payloadEta,publicationEta);
        etaEl.textContent = item.dataset.opStatus === 'active' && !item.dataset.batchPhase && etaSeconds > 0
            ? t('transferEta', { eta:formatTransferEta(etaSeconds) })
            : '';
        etaEl.classList.toggle('hidden', !etaEl.textContent);
    }
    refreshBatchProgress(id);
    refreshOpsTitle();
};

const transferNotifications = new Set(['_opsAdd','_opsUploadBatch','_opsUploadFileProgress','_opsUpdate',
    '_opsProgress','_opsTransferMetrics','_opsTransferResumed','_opsDownloadCheck','_opsFolderProgress',
    '_opsTransferFailure','_opsClearTransferFailure','_opsRemove','_opsLibraryProgress']);
window.chrome?.webview?.addEventListener('message', ({data}) => {
    if (data?.kind === 'transferProgress' && transferNotifications.has(data.functionName) && Array.isArray(data.args))
        window[data.functionName](...data.args);
});

window._onInterruptedTransfers = count => {
    const total = Number(count) || 0;
    if (total <= 0) return;
    askConfirm(t('interruptedTransfersTitle'), t('interruptedTransfersMessage', { count:total }), () => {
        if (window.bridge && window.bridge.resumeTransfers) window.bridge.resumeTransfers();
    }, 'resumeTransfers');
};

function setOpProgress(id, percent) {
    const bar = $('op-progress-'+id);
    if (!bar) return;
    const item = $('op-' + id);
    const incoming = Math.max(0, Math.min(100, Number(percent) || 0));
    const current = Math.max(0, Number(item?.dataset.progress) || 0);
    const safe = item?.classList.contains('op-batch') ? Math.max(current, incoming) : incoming;
    if (item) item.dataset.progress = String(safe);
    bar.style.width = safe + '%';
    const percentEl = $('op-percent-' + id);
    if (percentEl) percentEl.textContent = Math.round(safe) + '%';
}

function requestVisibleFolderStatistics() {
    if (!window.bridge || typeof window.bridge.loadVisibleFolderStatistics !== 'function') return;
    if (activeLibraryView === 'favorites' || (activeLibraryView === 'devices' && currentPath === '/@synchronized')) return;
    const requestedAt = Date.now();
    const folderIds = allApps
        .filter(app => app.type === 'folder' && !app.pendingCreation && (app.path || '/') === currentPath && app.folderId)
        .map(app => app.folderId)
        .filter(folderId => !folderFileCounts.has(folderId) && (requestedAt - (requestedFolderStatistics.get(folderId) || 0)) > 1000);
    if (!folderIds.length) return;
    folderIds.forEach(folderId => requestedFolderStatistics.set(folderId, requestedAt));
    window.bridge.loadVisibleFolderStatistics(JSON.stringify(folderIds));
}

function scheduleVisibleFolderStatistics() {
    clearTimeout(folderStatisticsTimer);
    folderStatisticsTimer = setTimeout(() => {
        folderStatisticsTimer = 0;
        requestVisibleFolderStatistics();
    }, 80);
}

function refreshBatchProgress(id) {
    const batch = uploadBatches.get(id);
    if (!batch?.files.length) return;
    const {item, completed, finished, finalizing, weight, progress} = batch;
    const total = batch.files.length;
    const phase = completed === total ? 'done' : finalizing && finished + finalizing === total ? 'finalizing' : '';
    const titleChanged = item.dataset.batchCompleted !== String(completed) || item.dataset.batchPhase !== phase;
    item.dataset.batchCompleted = String(completed);
    item.dataset.batchPhase = phase;
    item.querySelector('.op-batch-cancel').disabled = finished === total;
    if (item.dataset.opStatus === 'active' && (completed || phase))
        $('op-msg-' + id).textContent = t('uploadCompletedCount', { done:completed, total });
    if (phase) $('op-eta-' + id)?.classList.add('hidden');
    setOpProgress(id, item.dataset.opStatus === 'done' || phase === 'done' ? 100 : Math.min(99, progress / weight));
    if (titleChanged) refreshOpsTitle();
}

function formatTransferRate(bytesPerSecond) {
    let value = Math.max(0, Number(bytesPerSecond) || 0);
    const units = ['B/s','KB/s','MB/s','GB/s','TB/s'];
    let unit = 0;
    while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit++; }
    const digits = value >= 100 || unit === 0 ? 0 : 1;
    return new Intl.NumberFormat(resolveLanguage() === 'pt-BR' ? 'pt-BR' : 'en-US', {
        minimumFractionDigits:digits,
        maximumFractionDigits:digits
    }).format(value) + ' ' + units[unit];
}

function formatTransferEta(seconds) {
    const total = Math.max(1, Math.round(Number(seconds) || 0));
    if (total < 60) return total + ' s';
    const minutes = Math.ceil(total / 60);
    if (minutes < 60) return minutes + ' min';
    const hours = Math.floor(minutes / 60);
    const rest = minutes % 60;
    return rest ? hours + ' h ' + rest + ' min' : hours + ' h';
}

function opTypeTitle(type) {
    if (type === 'cleanup') return t('cleanupProgress');
    if (type === 'folder-preparation') return t('creatingUploadFolders');
    const libraryTitle = {createFolder:'creatingFolder',delete:'deleteProgress',move:'moveProgress',rename:'renameProgress',trash:'trashProgress',
        restore:'restoreProgress',releaseStorage:'releaseStorageProgress'}[type];
    if (libraryTitle) return t(libraryTitle);
    return type === 'upload'
        ? t('uploadProgress')
        : t('downloadProgress');
}

function refreshOpsTitle() {
    const items = Array.from(opsList.children);
    if (!items.length) {
        $('ops-title').textContent = t('transfers');
        return;
    }
    const running = items.filter(item => !uploadTerminalStates.has(item.dataset.opStatus));
    const uploads = running.filter(item => item.dataset.opType === 'upload');
    const downloads = running.filter(item => item.dataset.opType === 'download');
    const speed = rows => formatTransferRate(rows.reduce((sum, item) => sum +
        (item.dataset.opStatus === 'active' ? (transferRateStates.get(item.dataset.operationId)?.speed || 0) : 0), 0));
    if (uploads.length && downloads.length) {
        $('ops-title').textContent = t('simultaneousTransferRates', {upload:speed(uploads),download:speed(downloads)});
        return;
    }
    if (downloads.length) {
        if (downloads.every(item => item.dataset.opStatus === 'verifying')) {
            $('ops-title').textContent = t('verifyingDownload');
            return;
        }
        if (downloads.some(item => item.dataset.metricReady === 'true')) {
            $('ops-title').textContent = t('downloadingProgress', {
                done:downloads.reduce((total, item) => total + (Number(item.dataset.metricCompleted) || 0), 0),
                total:downloads.reduce((total, item) => total + (Number(item.dataset.metricTotal) || 1), 0), speed:speed(downloads)
            });
            return;
        }
    }
    const errors = items.filter(item => item.dataset.opStatus === 'error').length;
    if (!running.length && errors) {
        $('ops-title').textContent = t('failedTransfers', {count:errors});
        return;
    }
    const batch = uploads.length === 1 ? uploads[0] : items.length === 1 ? items[0] : null;
    if (batch?.classList.contains('op-batch')) {
        const item = batch;
        const values = { done:Number(item.dataset.batchCompleted) || 0, total:Number(item.dataset.itemCount) || 1,
            speed:item.dataset.metricSpeed || formatTransferRate(0) };
        const phase = item.dataset.batchPhase;
        $('ops-title').textContent = item.dataset.opStatus === 'done' || phase === 'done' ? t('uploadsComplete', values)
            : phase === 'finalizing' ? t('uploadsFinalizing', values) : t('sendingProgress', values);
        return;
    }
    if (items.length === 1 && items[0].dataset.metricReady === 'true') {
        const item = items[0];
        const values = {
            done:Number(item.dataset.metricCompleted) || 0,
            total:Number(item.dataset.metricTotal) || 1,
            speed:item.dataset.metricSpeed || formatTransferRate(0)
        };
        $('ops-title').textContent = item.dataset.metricDirection === 'upload'
            ? t('sendingProgress', values)
            : t('downloadingProgress', values);
        return;
    }
    const types = new Set(items.map(el => el.dataset.opType || 'download'));
    const title = types.size === 1 ? opTypeTitle(items[0].dataset.opType || 'download') : t('transfers');
    $('ops-title').textContent = title + ' (' + items.length + ')';
}

function activeTransferIds() {
    return Array.from(opsList.children)
        .filter(item => ['upload', 'download', 'folder-preparation'].includes(item.dataset.opType || 'download'))
        .filter(item => !['done', 'error', 'cancelled'].includes(item.dataset.opStatus || 'active'))
        .map(item => item.dataset.operationId || (item.id && item.id.startsWith('op-') ? item.id.slice(3) : ''))
        .filter(Boolean);
}

function requestCancelUploadBatch(id) {
    askConfirm(t('cancelTransfersTitle'), t('cancelTransfersMessage', { count:1 }), () => {
        setStatus(t('transfersCancelled'), true);
        if (window.bridge && window.bridge.cancelTransfers) window.bridge.cancelTransfers(JSON.stringify([id]));
    }, 'cancelTransfers');
}

function toggleOpsMinimized() {
    const body = $('ops-body');
    const minimized = body.classList.toggle('minimized');
    $('ops-toggle').innerHTML = icon(minimized ? 'expand_less' : 'expand_more', 18);
    $('ops-toggle').setAttribute('aria-expanded', minimized ? 'false' : 'true');
    scheduleUploadRows();
}

function requestCancelTransfers() {
    const ids = activeTransferIds();
    if (!ids.length) {
        opsPanel.classList.add('hidden');
        return;
    }

    askConfirm(t('cancelTransfersTitle'), t('cancelTransfersMessage', { count:ids.length }), () => {
        setStatus(t('transfersCancelled'), true);
        if (window.bridge && window.bridge.cancelTransfers) window.bridge.cancelTransfers(JSON.stringify(ids));
    }, 'cancelTransfers');
}

document.addEventListener('DOMContentLoaded', () => {
    initIcons();
    restoreSidebarState();
    syncMotionPreference();
    window.addEventListener('resize', () => {
        layoutAllPdfTextLayers();
        scheduleNativeTitleBarDragRegion();
    });
    applyI18n();

    $('btn-sidebar-toggle').addEventListener('click', toggleSidebar);
    $('btn-sidebar-new').addEventListener('click', e => {
        e.stopPropagation();
        toggleSidebarNewMenu();
    });
    $('sidebar-new-folder').addEventListener('click', () => { closeSidebarNewMenu(); openFolderModal(); });
    $('sidebar-new-markdown').addEventListener('click', () => { closeSidebarNewMenu(); createMarkdownDocument(); });
    $('sidebar-upload-files').addEventListener('click', () => { closeSidebarNewMenu(); window.bridge.startUpload(); });
    $('sidebar-upload-folder').addEventListener('click', () => { closeSidebarNewMenu(); window.bridge.startFolderUpload(); });
    $('sidebar-files').addEventListener('click', () => { closeSidebarNewMenu(); showFilesWorkspace(); });
    $('sidebar-favorites').addEventListener('click', () => { closeSidebarNewMenu(); showFavoritesWorkspace(); });
    $('sidebar-trash').addEventListener('click', () => { closeSidebarNewMenu(); showTrashWorkspace(); });
    $('sidebar-devices').addEventListener('click', () => { closeSidebarNewMenu(); showDevicesWorkspace(); });
    $('sidebar-settings').addEventListener('click', () => { closeSidebarNewMenu(); openSettings(); });

    $('btn-refresh').addEventListener('click',       refreshCurrentFolder);
    $('btn-restore-trash').addEventListener('click', () => {
        if (activeLibraryView !== 'trash' || currentPath !== '/@trash') return;
        window.bridge.restoreTrash();
        clearSelection();
    });
    $('btn-empty-trash').addEventListener('click', () => {
        if (trashEmptying || activeLibraryView !== 'trash' || currentPath !== '/@trash') return;
        askConfirm(t('emptyTrashTitle'), t('emptyTrashMessage'), () => {
            window._onTrashEmptying(true);
            window.bridge.emptyTrash();
        }, 'emptyTrash');
    });
    $('btn-grid').addEventListener('click', () => setView('grid'));
    $('btn-list').addEventListener('click', () => setView('list'));
    LibrarySearch.bind(app => {
        if (isSettingsOpen()) closeSettings();
        activateWorkspaceTab('files');
        if (isFolderApp(app)) navigate(folderPathForApp(app), true, app.folderId);
        else if (isMarkdownFile(app.name)) openMarkdownEditor(app);
        else if (settings.previewEnabled) openPreview(app, [app]);
        else window.bridge.startDownload(fileRequestId(app), app.name);
    });

    btnBack.addEventListener('click',    goBack);
    btnForward.addEventListener('click', goForward);

    // Nova pasta
    $('folder-cancel').addEventListener('click',   closeFolderModal);
    $('folder-confirm').addEventListener('click',  confirmFolder);
    folderInput.addEventListener('keydown', e => { if (e.key==='Enter') confirmFolder(); if (e.key==='Escape') closeFolderModal(); });
    folderOverlay.addEventListener('click', e => { if (e.target===folderOverlay) closeFolderModal(); });
    $('folder-color-picker').addEventListener('input', e => syncCustomFolderColor(e.target.value, 'picker'));
    $('folder-color-hex').addEventListener('input', e => syncCustomFolderColor(e.target.value, 'hex'));
    ['r','g','b'].forEach(channel => $('folder-color-' + channel).addEventListener('input', () => syncCustomFolderColor('', 'rgb')));
    $('folder-color-cancel').addEventListener('click', closeCustomFolderColor);
    $('folder-color-apply').addEventListener('click', applyCustomFolderColor);
    $('folder-color-overlay').addEventListener('click', e => { if (e.target.id === 'folder-color-overlay') closeCustomFolderColor(); });
    $('rename-cancel').addEventListener('click',   closeRenameModal);
    $('rename-confirm').addEventListener('click',  confirmRename);
    $('rename-name-input').addEventListener('keydown', e => {
        if (e.key === 'Enter') confirmRename();
        if (e.key === 'Escape') {
            if (!previewOverlay.classList.contains('hidden')) e.stopPropagation();
            closeRenameModal();
        }
    });
    $('rename-overlay').addEventListener('click', e => { if (e.target.id === 'rename-overlay') closeRenameModal(); });

    // Confirmação
    $('recovery-password-cancel').addEventListener('click', () => closeRecoveryPasswordDialog(true));
    $('recovery-password-confirm-btn').addEventListener('click', confirmRecoveryPasswordDialog);
    $('recovery-password-overlay').addEventListener('click', e => {
        if (e.target.id === 'recovery-password-overlay') closeRecoveryPasswordDialog(true);
    });
    ['recovery-password-input', 'recovery-password-confirm'].forEach(id => {
        $(id).addEventListener('keydown', e => {
            if (e.key === 'Enter') confirmRecoveryPasswordDialog();
            if (e.key === 'Escape') closeRecoveryPasswordDialog(true);
        });
    });
    $('confirm-ok').addEventListener('click',     () => { if (confirmCb) confirmCb(); hideConfirm(); });
    $('confirm-cancel').addEventListener('click', hideConfirm);
    confirmOverlay.addEventListener('click', e => { if (e.target===confirmOverlay) hideConfirm(); });
    $('upload-conflict-overwrite').addEventListener('click', () => resolveUploadConflict('overwrite'));
    $('upload-conflict-keep').addEventListener('click', () => resolveUploadConflict('keep'));
    $('upload-conflict-skip').addEventListener('click', () => resolveUploadConflict('skip'));
    uploadConflictOverlay.addEventListener('click', e => { if (e.target===uploadConflictOverlay) resolveUploadConflict('skip'); });
    $('editor-link-cancel').addEventListener('click', closeEditorLinkDialog);
    $('editor-link-confirm').addEventListener('click', confirmEditorLinkDialog);
    $('editor-link-overlay').addEventListener('click', e => { if (e.target.id === 'editor-link-overlay') closeEditorLinkDialog(); });
    $('editor-link-url').addEventListener('keydown', e => { if (e.key === 'Enter') confirmEditorLinkDialog(); if (e.key === 'Escape') closeEditorLinkDialog(); });
    $('editor-link-text').addEventListener('keydown', e => { if (e.key === 'Enter') $('editor-link-url').focus(); if (e.key === 'Escape') closeEditorLinkDialog(); });
    $('editor-table-cancel').addEventListener('click', closeEditorTableDialog);
    $('editor-table-overlay').addEventListener('click', e => { if (e.target.id === 'editor-table-overlay') closeEditorTableDialog(); });
    $('editor-table-form').addEventListener('keydown', e => {
        if (e.key !== 'Escape') return;
        e.preventDefault();
        e.stopPropagation();
        closeEditorTableDialog();
    });
    $('editor-table-form').addEventListener('submit', e => {
        e.preventDefault();
        if (!editorTableState) return;
        const { entry, selection } = editorTableState;
        closeEditorTableDialog();
        insertMarkdownTable(entry, selection, $('editor-table-rows').valueAsNumber, $('editor-table-columns').valueAsNumber);
    });
    $('editor-image-cancel').addEventListener('click', closeEditorImageDialog);
    $('editor-image-confirm').addEventListener('click', confirmEditorImageDialog);
    $('editor-image-local-choose').addEventListener('click', chooseLocalMarkdownImage);
    $('editor-image-overlay').addEventListener('click', e => { if (e.target.id === 'editor-image-overlay') closeEditorImageDialog(); });
    document.querySelectorAll('[data-image-tab]').forEach(btn => btn.addEventListener('click', () => setEditorImageTab(btn.dataset.imageTab)));
    $('editor-image-url').addEventListener('keydown', e => { if (e.key === 'Enter') confirmEditorImageDialog(); if (e.key === 'Escape') closeEditorImageDialog(); });
    $('editor-image-alt').addEventListener('keydown', e => { if (e.key === 'Enter') confirmEditorImageDialog(); if (e.key === 'Escape') closeEditorImageDialog(); });

    // Mover
    $('ctx-move').addEventListener('click', () => {
        if (ctxTarget) openMoveModal(contextActionItems());
        hideCtx();
    });
    $('move-cancel').addEventListener('click',  closeMoveModal);
    $('move-confirm').addEventListener('click', confirmMove);
    moveOverlay.addEventListener('click', e => { if (e.target===moveOverlay) closeMoveModal(); });
    $('sel-clear').addEventListener('click', clearSelection);
    $('sel-move').addEventListener('click', () => { if (selectedKeys.size) openMoveModal(getSelectedApps()); });
    $('sel-download').addEventListener('click', downloadSelected);
    $('sel-delete').addEventListener('click', () => deleteSelected(activeLibraryView === 'trash'));
    $('sel-restore').addEventListener('click', () => restoreItems(getSelectedApps()));

    // Sort
    $('btn-sort').addEventListener('click', e => { e.stopPropagation(); closeSidebarNewMenu(); sortMenu.classList.toggle('hidden'); });
    sortMenu.querySelectorAll('button').forEach(btn => {
        btn.addEventListener('click', () => {
            sortMode = btn.dataset.sort;
            sortMenu.querySelectorAll('button').forEach(b=>b.classList.remove('active'));
            btn.classList.add('active');
            $('sort-label').textContent = sortLabel(sortMode);
            sortMenu.classList.add('hidden'); render();
        });
    });

    // Filtros da pasta atual
    $('btn-type-filter').addEventListener('click', e => {
        e.stopPropagation();
        closeSidebarNewMenu();
        typeFilterMenu.classList.toggle('hidden');
        dateFilterMenu.classList.add('hidden');
        sortMenu.classList.add('hidden');
    });
    $('btn-date-filter').addEventListener('click', e => {
        e.stopPropagation();
        closeSidebarNewMenu();
        dateFilterMenu.classList.toggle('hidden');
        typeFilterMenu.classList.add('hidden');
        sortMenu.classList.add('hidden');
    });
    typeFilterMenu.querySelectorAll('[data-type-filter]').forEach(btn => {
        btn.addEventListener('click', () => {
            typeFilter = btn.dataset.typeFilter || 'all';
            updateFilterLabels();
            typeFilterMenu.classList.add('hidden');
            render();
        });
    });
    dateFilterMenu.querySelectorAll('[data-date-filter]').forEach(btn => {
        btn.addEventListener('click', () => {
            dateFilter = btn.dataset.dateFilter || 'all';
            updateFilterLabels();
            dateFilterMenu.classList.add('hidden');
            render();
        });
    });

    // Ops
    $('ops-toggle').addEventListener('click', toggleOpsMinimized);
    $('ops-close').addEventListener('click', requestCancelTransfers);
    $('ops-body').addEventListener('scroll', renderVisibleUploadRows, { passive:true });
    new ResizeObserver(scheduleUploadRows).observe($('ops-body'));
    $('background-activity-close').addEventListener('click', () => $('background-activity').classList.add('hidden'));

    // Context
    $('ctx-copy').addEventListener('click', () => { const app = ctxTarget; hideCtx(); if (app) window.bridge.copyFile(app.metadataMessageId); });
    $('ctx-copy-clipboard').addEventListener('click', () => {
        if (!ctxTarget) return;
        const items = contextActionItems();
        hideCtx();
        copyLibraryContextItems(items);
    });
    $('ctx-paste-clipboard').addEventListener('click', () => {
        hideCtx();
        pasteCopiedLibraryFiles(currentPath);
    });
    $('ctx-info').addEventListener('click', () => { const app = ctxTarget; hideCtx(); if (app) openFileDetails(app, false); });
    $('ctx-versions').addEventListener('click', () => { const app = ctxTarget; hideCtx(); if (app) openFileDetails(app, true); });
    $('ctx-download').addEventListener('click', () => { if (ctxTarget) window.bridge.startDownload(fileRequestId(ctxTarget), ctxTarget.name); hideCtx(); });
    $('ctx-rename').addEventListener('click', () => { const app = ctxTarget; hideCtx(); openRenameModal(app); });
    $('ctx-favorite').addEventListener('click', () => {
        const app = ctxTarget;
        hideCtx();
        if (app && app.metadataMessageId) window.bridge.setFavorite(app.metadataMessageId, !app.favorite);
    });
    $('ctx-new-folder').addEventListener('click', () => { hideCtx(); openFolderModal(); });
    $('ctx-upload').addEventListener('click', () => { hideCtx(); window.bridge.startUpload(); });
    $('ctx-upload-folder').addEventListener('click', () => { hideCtx(); window.bridge.startFolderUpload(); });
    $('ctx-refresh').addEventListener('click', () => { hideCtx(); refreshCurrentFolder(); });
    $('ctx-grid').addEventListener('click', () => { hideCtx(); setView('grid'); });
    $('ctx-list').addEventListener('click', () => { hideCtx(); setView('list'); });
    $('ctx-clear').addEventListener('click', () => { hideCtx(); clearSelection(); });
    $('ctx-settings').addEventListener('click', () => { hideCtx(); openSettings(); });
    $('ctx-close-tab').addEventListener('click', () => { const id = ctxTabTarget; hideCtx(); if (id && id !== 'files') closeMarkdownTab(id); });
    $('ctx-close-others').addEventListener('click', () => { const id = ctxTabTarget; hideCtx(); closeOtherMarkdownTabs(id); });
    $('ctx-folder-colors').addEventListener('click', e => {
        const custom = e.target.closest('#ctx-folder-color-custom');
        if (custom && ctxTarget && ctxTarget.metadataMessageId) {
            const target = ctxTarget;
            hideCtx();
            openCustomFolderColor(target);
            return;
        }
        const btn = e.target.closest('[data-folder-color]');
        if (!btn || !ctxTarget || !ctxTarget.metadataMessageId) return;
        window.bridge.updateFolderColor(ctxTarget.metadataMessageId, btn.dataset.folderColor);
        hideCtx();
    });
    $('ctx-delete').addEventListener('click', deleteContextTarget);
    $('ctx-restore').addEventListener('click', () => {
        const items = contextActionItems();
        hideCtx(); restoreItems(items);
    });

    // Preview
    $('preview-close').addEventListener('click', closePreview);
    $('preview-prev').addEventListener('click',  previewPrev);
    $('preview-next').addEventListener('click',  previewNext);
    $('preview-more').addEventListener('click', event => {
        if (ctxMode === 'preview') {
            event.stopPropagation();
            hideCtx();
        } else if (previewAppRef) showCtx(event, previewAppRef, 'preview');
    });
    $('preview-dl').addEventListener('click', () => { if (previewAppRef) window.bridge.startDownload(fileRequestId(previewAppRef), previewAppRef.name); });
    $('preview-body').addEventListener('click', closePreviewFromBackdrop);

    // Zoom buttons
    $('preview-zoom-in').addEventListener('click',    () => { if (activeImgWrap) activeImgWrap._zoomIn(); });
    $('preview-zoom-out').addEventListener('click',   () => { if (activeImgWrap) activeImgWrap._zoomOut(); });
    $('preview-zoom-reset').addEventListener('click', () => { if (activeImgWrap) activeImgWrap._zoomReset(); });

    // Settings
    $('btn-settings')?.addEventListener('click',   openSettings);
    if ($('btn-save-settings')) $('btn-save-settings').addEventListener('click', saveSettings);
    if ($('btn-clear-cache')) $('btn-clear-cache').addEventListener('click', () => {
        setStatus(t('loading'), true);
        if (window.bridge && window.bridge.clearPreviewCache) window.bridge.clearPreviewCache();
    });
    if ($('btn-logout')) $('btn-logout').addEventListener('click', () => {
        askConfirm(t('logoutTitle'), t('logoutMessage'), () => {
            clearTimeout(settingsSaveTimer);
            settingsSaveTimer = 0;
            $('btn-logout').disabled = true;
            setStatus(t('loading'), true);
            if (window.bridge && window.bridge.logout) window.bridge.logout();
        }, 'logout');
    });
    $('setting-threads').addEventListener('input', e => { settings.downloadThreads=+e.target.value; $('thr-val').textContent=e.target.value; queueSettingsSave(); });
    $('setting-force-download').addEventListener('click', () => {
        settings.forceDownloadParallelism = !settings.forceDownloadParallelism;
        syncDownloadSettings();
        saveSettings(false);
    });
    $('setting-preview-threads').addEventListener('input', e => { settings.previewThreads=+e.target.value; $('preview-thr-val').textContent=e.target.value; queueSettingsSave(); });
    $('btn-library-audit').addEventListener('click', () => window.bridge.runLibraryAudit());
    $('setting-video-prefetch').addEventListener('input', e => { settings.videoPrefetchChunks=+e.target.value; $('video-prefetch-val').textContent=e.target.value; queueSettingsSave(); });
    $('setting-generate-video-previews').addEventListener('change', e => { settings.generateVideoPreviews=e.target.checked; queueSettingsSave(); });
    $('setting-upload-files').addEventListener('input', e => { settings.maxParallelUploads=+e.target.value; $('upload-files-val').textContent=e.target.value; queueSettingsSave(); });
    $('setting-upload-threads').addEventListener('input', e => { settings.uploadThreads=+e.target.value; $('upload-thr-val').textContent=e.target.value; queueSettingsSave(); });
    $('setting-force-upload').addEventListener('click', () => {
        settings.forceUploadParallelism = !settings.forceUploadParallelism;
        syncUploadSettings();
        saveSettings(false);
    });
    $('btn-encryption-standard')?.addEventListener('click', () => {
        encryptionSelection = 'standard';
        syncEncryptionSettings();
        window.bridge.setEncryptionMode('standard');
    });
    $('btn-encryption-custom')?.addEventListener('click', () => {
        encryptionSelection = 'custom';
        syncEncryptionSettings();
    });
    $('btn-configure-custom-key')?.addEventListener('click', () => {
        const passphrase = settings.customKeyAvailable ? '' : $('setting-custom-passphrase').value;
        askConfirm(t('encryptionActivate'), t('encryptionWarning') + '\n\n' + t('encryptionConfirm'), () => {
            if (settings.customKeyAvailable) window.bridge.setEncryptionMode('custom');
            else {
                window.bridge.configureCustomEncryption(passphrase, true);
                $('setting-custom-passphrase').value = '';
                syncEncryptionSettings();
            }
        }, 'encryptionActivate');
    });
    $('btn-export-custom-key')?.addEventListener('click', () => openRecoveryPasswordDialog('export'));
    $('btn-import-custom-key')?.addEventListener('click', () => {
        askConfirm(t('encryptionImportTitle'), t('encryptionImportWarning'), () => window.bridge.importCustomEncryptionKey(), 'encryptionProceed');
    });
    $('setting-custom-passphrase').addEventListener('input', syncEncryptionSettings);
    setupSettingsCategories();
    $('setting-proxy-mode').addEventListener('change', e => {
        settings.proxy.proxyMode = e.target.value;
        applyProxySettingsVisibility();
        queueSettingsSave();
    });
    $('setting-proxy-auth').addEventListener('change', e => {
        settings.proxy.proxyAuthenticationEnabled = e.target.checked;
        applyProxySettingsVisibility();
        queueSettingsSave();
    });
    $('setting-proxy-host').addEventListener('change', e => { settings.proxy.proxyHost = e.target.value.trim(); queueSettingsSave(); });
    $('setting-proxy-port').addEventListener('change', e => { settings.proxy.proxyPort = Number(e.target.value) || 0; queueSettingsSave(); });
    $('setting-proxy-protocol').addEventListener('change', e => { settings.proxy.proxyProtocol = e.target.value; queueSettingsSave(); });
    $('setting-proxy-user').addEventListener('change', e => { settings.proxy.proxyUsername = e.target.value; queueSettingsSave(); });
    $('setting-proxy-pass').addEventListener('change', e => {
        settingsProxyPasswordDirty = true;
        settings.proxy.proxyPassword = e.target.value;
        queueSettingsSave();
    });
    $('btn-test-proxy').addEventListener('click', () => {
        const proxy = settings.proxy;
        $('proxy-test-result').textContent = t('proxyTesting');
        $('proxy-test-result').className = 'proxy-test-result testing';
        $('proxy-test-result').classList.remove('hidden');
        window.bridge.testProxy(proxy.proxyHost || '', proxy.proxyPort || 0, proxy.proxyProtocol || 'auto', !!proxy.proxyAuthenticationEnabled, proxy.proxyUsername || '', settingsProxyPasswordDirty ? (proxy.proxyPassword || '') : null, true);
    });
    $('btn-choose-dl').addEventListener('click',  () => window.bridge.chooseDownloadPath());
    if ($('btn-choose-data')) $('btn-choose-data').addEventListener('click', () => window.bridge.chooseDataPath());
    bindPathSetting('setting-dlpath', 'downloadPath');
    bindPathSetting('setting-datapath', 'dataPath');
    $('setting-preview').addEventListener('change', e => {
        settings.previewEnabled = e.target.checked;
        queueSettingsSave();
        if (settings.previewEnabled) requestVisibleThumbnails();
    });
    $('setting-animations').addEventListener('change', e => {
        settings.animationsEnabled = e.target.checked;
        syncMotionPreference();
        queueSettingsSave();
    });
    $('setting-hardware').addEventListener('change', e => {
        settings.hardwareAcceleration = e.target.checked;
        setStatus(t('requiresRestart'), false);
        queueSettingsSave();
    });
    $('setting-language').addEventListener('change', e => setLanguage(e.target.value));
    $('language-select-button').addEventListener('click', e => { e.stopPropagation(); toggleLanguageMenu(); });
    $('language-select').addEventListener('keydown', e => {
        if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); toggleLanguageMenu(); }
        if (e.key === 'Escape') closeLanguageMenu();
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const order = ['system', 'pt-BR', 'en'];
            const index = Math.max(0, order.indexOf(settings.language));
            const delta = e.key === 'ArrowDown' ? 1 : -1;
            const next = order[(index + delta + order.length) % order.length];
            setLanguage(next);
        }
    });
    $('language-menu').addEventListener('click', e => {
        const btn = e.target.closest('[data-language]');
        if (!btn) return;
        setLanguage(btn.dataset.language);
        closeLanguageMenu();
    });
    document.querySelectorAll('.theme-btn[data-theme-value]').forEach(btn => {
        btn.addEventListener('click', () => {
            document.querySelectorAll('.theme-btn[data-theme-value]').forEach(b=>b.classList.remove('active'));
            btn.classList.add('active'); settings.theme=btn.dataset.themeValue; applyTheme(settings.theme); queueSettingsSave();
        });
    });
    document.querySelectorAll('.card-size-btn[data-size]').forEach(btn => {
        btn.addEventListener('click', () => {
            document.querySelectorAll('.card-size-btn[data-size]').forEach(b=>b.classList.remove('active'));
            btn.classList.add('active'); settings.cardSize=btn.dataset.size; applyCardSize(settings.cardSize); queueSettingsSave();
        });
    });
    document.querySelectorAll('.video-quality-btn').forEach(btn => {
        btn.addEventListener('click', () => {
            document.querySelectorAll('.video-quality-btn').forEach(b=>b.classList.remove('active'));
            btn.classList.add('active');
            settings.videoPreviewQuality = btn.dataset.videoQuality === 'original' ? 'original' : 'low';
            queueSettingsSave();
        });
    });

    document.addEventListener('click', e => {
        const markdownLink = e.target && e.target.closest ? e.target.closest('a[href]') : null;
        if (markdownLink) {
            e.preventDefault();
            const external = safeExternalUrl(markdownLink.getAttribute('href'));
            if (external && window.bridge && window.bridge.openExternalLink) window.bridge.openExternalLink(external);
        }
        if (!$('btn-sidebar-new').contains(e.target) && !$('sidebar-new-menu').contains(e.target)) closeSidebarNewMenu();
        if (!$('btn-sort').contains(e.target)) sortMenu.classList.add('hidden');
        if (!$('btn-type-filter').contains(e.target) && !typeFilterMenu.contains(e.target)) typeFilterMenu.classList.add('hidden');
        if (!$('btn-date-filter').contains(e.target) && !dateFilterMenu.contains(e.target)) dateFilterMenu.classList.add('hidden');
        if (!$('language-select').contains(e.target)) closeLanguageMenu();
        if (!ctxMenu.contains(e.target))       hideCtx();
    });
    setupSmoothScroll();
    setupMarqueeSelection();
    setupWorkspaceFileInput();
    setupRootDropTarget();
    $('main-area').addEventListener('contextmenu', showBackgroundCtx);
    document.addEventListener('contextmenu', e => {
        if (e.defaultPrevented) return;
        if (!$('main-area').classList.contains('hidden')) showBackgroundCtx(e);
    });
    window.addEventListener('resize', scheduleCardPreviewSync);
    document.addEventListener('keydown', e => {
        if (e.key === 'Escape' && (marqueeState || itemDragState)) {
            stopWorkspacePointerGestures();
            return;
        }
        if (!confirmOverlay.classList.contains('hidden')) {
            if (e.key === 'Enter') {
                e.preventDefault();
                if (confirmCb) confirmCb();
                hideConfirm();
                return;
            }
            if (e.key === 'Escape') {
                e.preventDefault();
                hideConfirm();
                return;
            }
        }
        if (!uploadConflictOverlay.classList.contains('hidden')) {
            if (e.key === 'Enter') {
                e.preventDefault();
                resolveUploadConflict('keep');
                return;
            }
            if (e.key === 'Escape') {
                e.preventDefault();
                resolveUploadConflict('skip');
                return;
            }
        }
        if (isSettingsOpen()) {
            if (e.key === 'Escape') {
                if (!$('language-menu').classList.contains('hidden')) closeLanguageMenu(); else closeSettings();
            }
            if (e.altKey && e.key === 'ArrowLeft') { e.preventDefault(); closeSettings(); }
            if (e.key === 'F5') e.preventDefault();
            return;
        }
        if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'f') {
            const activeEditor = activeWorkspaceTab !== 'files' ? markdownTabs.get(activeWorkspaceTab) : null;
            if (activeEditor) {
                e.preventDefault();
                if (e.shiftKey) openEditorReplace(activeEditor);
                else openEditorFind(activeEditor);
                return;
            }
        }
        if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'a' && activeWorkspaceTab === 'files' && canUseGlobalShortcut(e)) {
            e.preventDefault();
            selectAllCurrentView();
            return;
        }
        if (e.key === 'F5' && activeWorkspaceTab === 'files' && canUseGlobalShortcut(e)) {
            e.preventDefault();
            refreshServerIndex(e.ctrlKey || e.metaKey);
            return;
        }
        if ((e.key === 'Delete' || e.key === 'Backspace') && canUseGlobalShortcut(e)) {
            const focused = focusedFileApp();
            if (!selectedKeys.size && focused) toggleSelection(focused);
            if (getSelectedApps().length) {
                e.preventDefault();
                deleteSelected(e.key === 'Delete' && e.shiftKey);
                return;
            }
        }
        if (e.key === 'F2' && canUseGlobalShortcut(e)) {
            const items = getSelectedApps();
            if (items.length === 1) {
                e.preventDefault();
                openRenameModal(items[0]);
                return;
            }
            const focused = document.activeElement && document.activeElement.closest ? document.activeElement.closest('[data-key]') : null;
            if (focused) {
                const app = allApps.find(a => itemKey(a) === focused.dataset.key);
                if (app) {
                    e.preventDefault();
                    openRenameModal(app);
                    return;
                }
            }
        }
        if (e.key==='Escape') {
            if (closeFileDetails()) return;
            if (ctxMode === 'preview') { hideCtx(); $('preview-more').focus(); return; }
            if (!previewOverlay.classList.contains('hidden')) {
                if (!moveOverlay.classList.contains('hidden')) closeMoveModal();
                else closePreview();
                return;
            }
            if (selectedKeys.size) { clearSelection(); return; }
            closeSidebarNewMenu(); sortMenu.classList.add('hidden'); typeFilterMenu.classList.add('hidden'); dateFilterMenu.classList.add('hidden'); hideCtx(); closeSettings(); closeFolderModal(); hideConfirm(); closeMoveModal();
        }
        if (!previewOverlay.classList.contains('hidden') && !activeVideoPlayer?.isMini()) {
            if (e.key==='ArrowLeft')  previewPrev();
            if (e.key==='ArrowRight') previewNext();
            if (e.key==='+' || e.key==='=') { if (activeImgWrap) activeImgWrap._zoomIn(); }
            if (e.key==='-')               { if (activeImgWrap) activeImgWrap._zoomOut(); }
            if (e.key==='0')               { if (activeImgWrap) activeImgWrap._zoomReset(); }
        }
        if (e.altKey && e.key==='ArrowLeft')  { e.preventDefault(); goBack(); }
        if (e.altKey && e.key==='ArrowRight') { e.preventDefault(); goForward(); }
    });
});

// ─── Zoom em imagem ───────────────────────────────────────────────────────────
function setupImageZoomLegacy(wrap, img) {
    let scale = 1, tx = 0, ty = 0;
    let isDragging = false, lastX = 0, lastY = 0;

    function maxTranslate() {
        // Quanto o usuário pode arrastar sem sair dos limites
        const ww = wrap.clientWidth, wh = wrap.clientHeight;
        const iw = img.naturalWidth  || ww;
        const ih = img.naturalHeight || wh;
        // Tamanho renderizado da imagem antes do scale
        const rendW = Math.min(ww, wh * iw / ih);
        const rendH = Math.min(wh, ww * ih / iw);
        const maxX = Math.max(0, (rendW  * scale - ww) / 2 / scale);
        const maxY = Math.max(0, (rendH  * scale - wh) / 2 / scale);
        return { maxX, maxY };
    }

    function clamp() {
        if (scale <= 1) { tx = 0; ty = 0; return; }
        const { maxX, maxY } = maxTranslate();
        tx = Math.max(-maxX, Math.min(maxX, tx));
        ty = Math.max(-maxY, Math.min(maxY, ty));
    }

    function apply() {
        img.style.transform = `scale(${scale}) translate(${tx}px,${ty}px)`;
        wrap.style.cursor = scale > 1 ? (isDragging ? 'grabbing' : 'grab') : 'default';
    }

    function updateUI() {
        const lbl = $('preview-zoom-label');
        if (lbl) lbl.textContent = Math.round(scale * 100) + '%';
        const inBtn  = $('preview-zoom-in');
        const outBtn = $('preview-zoom-out');
        if (inBtn)  inBtn.disabled  = scale >= 6;
        if (outBtn) outBtn.disabled = scale <= 1;
    }

    function zoomTo(newScale) {
        scale = Math.max(1, Math.min(6, newScale));
        clamp(); apply(); updateUI();
    }

    // Expose para botões externos
    wrap._zoomIn    = () => zoomTo(scale * 1.3);
    wrap._zoomOut   = () => zoomTo(scale / 1.3);
    wrap._zoomReset = () => { scale = 1; tx = 0; ty = 0; apply(); updateUI(); };

    // Scroll para zoom
    wrap.addEventListener('wheel', e => {
        e.preventDefault();
        zoomTo(scale * (e.deltaY < 0 ? 1.15 : 0.87));
    }, { passive: false });

    // Arrastar para pan
    wrap.addEventListener('mousedown', e => {
        if (scale <= 1) return;
        isDragging = true; lastX = e.clientX; lastY = e.clientY;
        apply(); e.preventDefault();
    });
    document.addEventListener('mousemove', e => {
        if (!isDragging) return;
        tx += (e.clientX - lastX) / scale;
        ty += (e.clientY - lastY) / scale;
        lastX = e.clientX; lastY = e.clientY;
        clamp(); apply();
    });
    document.addEventListener('mouseup', () => { if (isDragging) { isDragging = false; apply(); } });

    // Duplo clique — toggle zoom
    wrap.addEventListener('dblclick', () => {
        if (scale > 1) { scale = 1; tx = 0; ty = 0; }
        else scale = 2.5;
        clamp(); apply(); updateUI();
    });

    updateUI();
}

function setupImageZoom(wrap, img) {
    const MIN_SCALE = 1;
    const MAX_SCALE = 5;
    const STEP = 1.25;

    let scale = 1, tx = 0, ty = 0;
    let isDragging = false, lastX = 0, lastY = 0, lastMoveAt = 0;
    let movedDuringDrag = false, skipCloseUntil = 0;
    let frame = 0, inertiaFrame = 0, vx = 0, vy = 0;
    const PAN_MULTIPLIER = 1.08;
    let metrics = { wrapW: 1, wrapH: 1, imgW: 1, imgH: 1 };
    let maxX = 0, maxY = 0;

    function measure() {
        const wrapRect = wrap.getBoundingClientRect();
        const wrapW = Math.max(1, wrapRect.width);
        const wrapH = Math.max(1, wrapRect.height);
        const naturalW = img.naturalWidth || img.clientWidth || wrapW;
        const naturalH = img.naturalHeight || img.clientHeight || wrapH;
        const fit = Math.min(wrapW / naturalW, wrapH / naturalH, 1);
        metrics = { wrapW, wrapH, imgW: naturalW * fit, imgH: naturalH * fit };
        updateLimits();
    }

    function updateLimits() {
        if (scale <= MIN_SCALE) {
            maxX = 0; maxY = 0; tx = 0; ty = 0;
            return;
        }
        maxX = Math.max(0, (metrics.imgW * scale - metrics.wrapW) / 2);
        maxY = Math.max(0, (metrics.imgH * scale - metrics.wrapH) / 2);
        clampPan();
    }

    function clampPan() {
        if (scale <= MIN_SCALE) {
            tx = 0; ty = 0;
            return;
        }
        tx = Math.max(-maxX, Math.min(maxX, tx));
        ty = Math.max(-maxY, Math.min(maxY, ty));
    }

    function applyNow() {
        frame = 0;
        clampPan();
        img.style.transform = scale <= MIN_SCALE
            ? 'translate(0,0)'
            : `translate(${tx.toFixed(1)}px, ${ty.toFixed(1)}px) scale(${scale.toFixed(4)})`;
        wrap.classList.toggle('is-zoomed', scale > MIN_SCALE);
        wrap.classList.toggle('is-dragging', isDragging);
    }

    function scheduleApply() {
        if (!frame) frame = requestAnimationFrame(applyNow);
    }

    function updateUI() {
        const lbl = $('preview-zoom-label');
        if (lbl) lbl.textContent = Math.round(scale * 100) + '%';
        const inBtn  = $('preview-zoom-in');
        const outBtn = $('preview-zoom-out');
        const fitBtn = $('preview-zoom-reset');
        if (inBtn)  inBtn.disabled  = scale >= MAX_SCALE;
        if (outBtn) outBtn.disabled = scale <= MIN_SCALE;
        if (fitBtn) fitBtn.disabled = scale <= MIN_SCALE;
    }

    function cancelInertia() {
        if (inertiaFrame) cancelAnimationFrame(inertiaFrame);
        inertiaFrame = 0;
        vx = 0;
        vy = 0;
    }

    function startInertia() {
        if (scale <= MIN_SCALE || (Math.abs(vx) < 0.4 && Math.abs(vy) < 0.4)) return;
        const step = () => {
            tx += vx;
            ty += vy;
            const beforeX = tx, beforeY = ty;
            clampPan();
            if (beforeX !== tx) vx = 0;
            if (beforeY !== ty) vy = 0;
            vx *= 0.86;
            vy *= 0.86;
            scheduleApply();
            if (Math.abs(vx) < 0.25 && Math.abs(vy) < 0.25) {
                inertiaFrame = 0;
                vx = 0;
                vy = 0;
                return;
            }
            inertiaFrame = requestAnimationFrame(step);
        };
        inertiaFrame = requestAnimationFrame(step);
    }

    function fitToScreen() {
        cancelInertia();
        scale = MIN_SCALE;
        tx = 0; ty = 0;
        isDragging = false;
        updateLimits();
        scheduleApply();
        updateUI();
    }

    function zoomTo(nextScale, focusX, focusY) {
        cancelInertia();
        const next = Math.max(MIN_SCALE, Math.min(MAX_SCALE, nextScale));
        if (next === scale) return;

        if (focusX != null && focusY != null) {
            const rect = wrap.getBoundingClientRect();
            const cx = focusX - rect.left - rect.width / 2;
            const cy = focusY - rect.top - rect.height / 2;
            const ratio = next / scale;
            tx = cx - (cx - tx) * ratio;
            ty = cy - (cy - ty) * ratio;
        }

        scale = next;
        updateLimits();
        if (scale <= MIN_SCALE) { tx = 0; ty = 0; }
        scheduleApply();
        updateUI();
    }

    function onWheel(e) {
        e.preventDefault();
        cancelInertia();
        zoomTo(scale * (e.deltaY < 0 ? 1.12 : 0.89), e.clientX, e.clientY);
    }

    function onMouseDown(e) {
        if (scale <= MIN_SCALE) return;
        cancelInertia();
        isDragging = true;
        movedDuringDrag = false;
        lastX = e.clientX;
        lastY = e.clientY;
        lastMoveAt = performance.now();
        document.addEventListener('mousemove', onMouseMove);
        document.addEventListener('mouseup', onMouseUp);
        scheduleApply();
        e.preventDefault();
    }

    function onMouseMove(e) {
        if (!isDragging) return;
        if ((e.buttons & 1) !== 1) { onMouseUp(); return; }
        const now = performance.now();
        const dt = Math.max(8, now - lastMoveAt);
        const dx = (e.clientX - lastX) * PAN_MULTIPLIER;
        const dy = (e.clientY - lastY) * PAN_MULTIPLIER;
        if (Math.abs(dx) > 1 || Math.abs(dy) > 1) movedDuringDrag = true;
        tx += dx;
        ty += dy;
        vx = Math.max(-28, Math.min(28, dx * (16 / dt)));
        vy = Math.max(-28, Math.min(28, dy * (16 / dt)));
        lastX = e.clientX;
        lastY = e.clientY;
        lastMoveAt = now;
        e.preventDefault();
        scheduleApply();
    }

    function onMouseUp() {
        if (!isDragging) return;
        isDragging = false;
        if (movedDuringDrag) skipCloseUntil = Date.now() + 180;
        document.removeEventListener('mousemove', onMouseMove);
        document.removeEventListener('mouseup', onMouseUp);
        scheduleApply();
        if (movedDuringDrag) startInertia();
    }

    function onDoubleClick(e) {
        if (scale > MIN_SCALE) fitToScreen();
        else zoomTo(2.5, e.clientX, e.clientY);
    }

    function onResize() {
        measure();
        scheduleApply();
    }

    wrap._zoomIn    = () => zoomTo(scale * STEP);
    wrap._zoomOut   = () => zoomTo(scale / STEP);
    wrap._zoomReset = fitToScreen;
    wrap._skipCloseClick = () => Date.now() < skipCloseUntil;
    wrap._dispose = () => {
        if (frame) cancelAnimationFrame(frame);
        cancelInertia();
        wrap.removeEventListener('wheel', onWheel);
        wrap.removeEventListener('mousedown', onMouseDown);
        wrap.removeEventListener('dblclick', onDoubleClick);
        wrap.removeEventListener('dragstart', preventDrag);
        document.removeEventListener('mousemove', onMouseMove);
        document.removeEventListener('mouseup', onMouseUp);
        window.removeEventListener('resize', onResize);
    };

    function preventDrag(e) { e.preventDefault(); }

    wrap.addEventListener('wheel', onWheel, { passive: false });
    wrap.addEventListener('mousedown', onMouseDown);
    wrap.addEventListener('dblclick', onDoubleClick);
    wrap.addEventListener('dragstart', preventDrag);
    window.addEventListener('resize', onResize);

    if (img.complete) {
        measure();
        fitToScreen();
    } else {
        measure();
        img.addEventListener('load', () => { measure(); fitToScreen(); }, { once: true });
    }
    updateUI();
}

function disposeActiveImage() {
    if (activeVideoPlayer) stopVideoPlayback();
    if (activeImgWrap && typeof activeImgWrap._dispose === 'function') activeImgWrap._dispose();
    activeImgWrap = null;
}

// ─── Preview ──────────────────────────────────────────────────────────────────
function closePreviewFromBackdrop(e) {
    if (!activeImgWrap) return;
    if (typeof activeImgWrap._skipCloseClick === 'function' && activeImgWrap._skipCloseClick()) return;
    const img = activeImgWrap.querySelector('img');
    if (!img) return;
    const r = img.getBoundingClientRect();
    const outsideImg = e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
    if (outsideImg) closePreview();
}

function setupSmoothScroll() {
    // Native Chromium/WebView2 scrolling gives the same cadence as Chrome.
    const main = $('main-area');
    const requestNextPage = () => {
        if (libraryPagingFrame || libraryVisibleLimit >= libraryItemCount || main.classList.contains('hidden')) return;
        const pageKey = libraryPageKey;
        libraryPagingFrame = requestAnimationFrame(() => {
            libraryPagingFrame = 0;
            if (pageKey !== libraryPageKey) return;
            if (main.scrollHeight - main.scrollTop - main.clientHeight > 400) return;
            libraryVisibleLimit += libraryPageSize;
            render();
        });
    };
    main.addEventListener('scroll', () => { if (main.scrollTop > 0) requestNextPage(); }, { passive:true });
    main.addEventListener('wheel', event => { if (event.deltaY > 0) requestNextPage(); }, { passive:true });
    main.addEventListener('keydown', event => {
        if (['PageDown','End','ArrowDown'].includes(event.key) && canUseGlobalShortcut(event)) requestNextPage();
    });
}

function stepSmoothScroll() {
    const main = $('main-area');
    main.scrollTop += smoothScrollVelocity;
    smoothScrollVelocity *= 0.82;
    if (Math.abs(smoothScrollVelocity) < 0.4) {
        smoothScrollFrame = 0;
        smoothScrollVelocity = 0;
        return;
    }
    smoothScrollFrame = requestAnimationFrame(stepSmoothScroll);
}

function setupWorkspaceTabs() {
    if (workspaceTabs && editorArea) return;
    const topbar = document.querySelector('.topbar');
    workspaceTabs = document.createElement('div');
    workspaceTabs.id = 'workspace-tabs';
    workspaceTabs.className = 'workspace-tabs hidden';
    workspaceTabs.innerHTML = `<button class="workspace-tab active" data-tab-id="files">
        ${icon('folder',15)}<span>${esc(t('filesTab'))}</span>
    </button>`;
    topbar.insertAdjacentElement('afterend', workspaceTabs);

    editorArea = document.createElement('section');
    editorArea.id = 'editor-area';
    editorArea.className = 'editor-area hidden';
    $('main-area').insertAdjacentElement('afterend', editorArea);
    workspaceTabs.addEventListener('click', e => {
        const btn = e.target.closest('[data-tab-id]');
        if (btn) activateWorkspaceTab(btn.dataset.tabId);
        const close = e.target.closest('[data-close-tab]');
        if (close) {
            e.stopPropagation();
            closeMarkdownTab(close.dataset.closeTab);
        }
    });
    workspaceTabs.addEventListener('mousedown', e => {
        if (e.button === 1 && e.target.closest('[data-tab-id]')) e.preventDefault();
    });
    workspaceTabs.addEventListener('auxclick', e => {
        if (e.button !== 1) return;
        const tab = e.target.closest('[data-tab-id]');
        if (!tab) return;
        e.preventDefault();
        if (tab.dataset.tabId !== 'files') closeMarkdownTab(tab.dataset.tabId);
    });
    workspaceTabs.addEventListener('contextmenu', e => {
        const tab = e.target.closest('[data-tab-id]');
        if (tab) showTabCtx(e, tab.dataset.tabId);
    });
}

function activateWorkspaceTab(id) {
    if (id === 'files') flushLibraryReconciliation();
    if (isSettingsOpen()) { closeSettings(false); if (isSettingsOpen()) return; }
    if (!workspaceTabs || !editorArea) { $('main-area').classList.remove('hidden'); return; }
    const previousTab = activeWorkspaceTab;
    activeWorkspaceTab = id || 'files';
    if (previousTab !== activeWorkspaceTab) resetWorkspaceSelection();
    $('main-area').classList.toggle('hidden', activeWorkspaceTab !== 'files');
    editorArea.classList.toggle('hidden', activeWorkspaceTab === 'files');
    syncWorkspaceFileInput();
    if (activeWorkspaceTab !== 'files') editorArea.classList.add('editor-area-active');
    else editorArea.classList.remove('editor-area-active');
    workspaceTabs.querySelectorAll('.workspace-tab').forEach(btn => btn.classList.toggle('active', btn.dataset.tabId === activeWorkspaceTab));
    editorArea.querySelectorAll('.markdown-editor-tab').forEach(panel => panel.classList.toggle('hidden', panel.dataset.tabId !== activeWorkspaceTab));
    if (previousTab !== activeWorkspaceTab) animateWorkspaceContent(activeWorkspaceTab === 'files'
        ? $('main-area') : [...editorArea.querySelectorAll('.markdown-editor-tab')].find(panel => panel.dataset.tabId === activeWorkspaceTab));
    if (activeWorkspaceTab !== 'files') scheduleMarkdownToolbarLabelSync(markdownTabs.get(activeWorkspaceTab));
    if (activeWorkspaceTab === 'files') refreshFilesIfNeeded();
}

function refreshFilesIfNeeded() {
    if (!filesNeedRefresh || !window.bridge || !window.bridge.loadApps) {
        render();
        return;
    }
    filesNeedRefresh = false;
    setStatus(t('loading'), true);
    window.bridge.loadApps();
}

function openMarkdownEditor(app) {
    if (!app || !app.threadId) return;
    closePreview();
    setupWorkspaceTabs();
    showWorkspaceTabs();
    const id = 'md-' + fileRequestId(app).replace(/[^a-zA-Z0-9_-]/g, '');
    if (markdownTabs.has(id)) {
        activateWorkspaceTab(id);
        return;
    }
    const tab = document.createElement('button');
    tab.className = 'workspace-tab';
    tab.dataset.tabId = id;
    tab.innerHTML = `${icon('description',16)}<span data-tab-label>${esc(truncate(app.name, 24))}</span>
        <span class="tab-close" data-close-tab="${esc(id)}">${icon('close',14)}</span>`;
    workspaceTabs.appendChild(tab);

    const panel = document.createElement('section');
    panel.className = 'markdown-editor-tab';
    panel.dataset.tabId = id;
    panel.innerHTML = `<div class="editor-loading">
        <div class="editor-loading-card">
            <div class="preview-spinner"></div>
            <strong>${esc(t('markdownEditor'))}</strong>
            <span>${esc(t('loading'))}</span>
        </div>
    </div>`;
    editorArea.appendChild(panel);
    markdownTabs.set(id, {
        id, app, tab, panel,
        editor:null, rawEditor:null, saveState:null, rawToggle:null, zoomLabel:null,
        toolbarWrapCleanup:null,
        rawMode:false, zoom:1,
        lastSavedMarkdown:null, savingMarkdown:null, saveTimer:0
    });
    pendingMarkdownEditorApp = { app, id };
    activateWorkspaceTab(id);
    setStatus(t('loading'), true);
    window.bridge.requestPreview(fileRequestId(app), app.name);
}

function finishMarkdownEditor(name, markdown) {
    const pending = pendingMarkdownEditorApp;
    pendingMarkdownEditorApp = null;
    if (!pending || !markdownTabs.has(pending.id)) return false;
    const entry = markdownTabs.get(pending.id);
    entry.panel.innerHTML = '';
    entry.lastSavedMarkdown = markdown || '';
    entry.panel.appendChild(createMarkdownEditor(markdown || '', entry, pending.app.name || name));
    setStatus(t('editorReady'), false);
    activateWorkspaceTab(pending.id);
    return true;
}

function closeMarkdownTab(id) {
    const tab = markdownTabs.get(id);
    if (!tab) return;
    if (tab.editor && (tab.savingMarkdown !== null || getEditorMarkdown(tab) !== tab.lastSavedMarkdown)) {
        tab.closeAfterSave = true;
        saveMarkdownNow(tab);
        return;
    }
    clearTimeout(tab.saveTimer);
    if (tab.imageViewId) window.bridge?.closePreview(tab.imageViewId);
    if (typeof tab.toolbarWrapCleanup === 'function') tab.toolbarWrapCleanup();
    tab.tab.remove();
    tab.panel.remove();
    markdownTabs.delete(id);
    activateWorkspaceTab(activeWorkspaceTab === id ? 'files' : activeWorkspaceTab);
    if (markdownTabs.size === 0) {
        activeWorkspaceTab = 'files';
        $('main-area').classList.remove('hidden');
        if (editorArea) editorArea.classList.add('hidden');
        hideWorkspaceTabs();
    }
}

function showWorkspaceTabs() {
    if (!workspaceTabs) return;
    workspaceTabs.classList.remove('hidden', 'tabs-closing');
    workspaceTabs.classList.add('tabs-opening');
    clearTimeout(workspaceTabs._animTimer);
    workspaceTabs._animTimer = setTimeout(() => workspaceTabs.classList.remove('tabs-opening'), motionMs(260));
}

function hideWorkspaceTabs() {
    if (!workspaceTabs) return;
    workspaceTabs.classList.remove('tabs-opening');
    workspaceTabs.classList.add('tabs-closing');
    clearTimeout(workspaceTabs._animTimer);
    workspaceTabs._animTimer = setTimeout(() => {
        if (markdownTabs.size === 0) workspaceTabs.classList.add('hidden');
        workspaceTabs.classList.remove('tabs-closing');
    }, motionMs(220));
}

function createMarkdownEditor(markdown, entry, name) {
    const shell = document.createElement('div');
    shell.className = 'markdown-editor-shell';
    shell.innerHTML = `<div class="markdown-editor-toolbar">
        <div class="editor-doc-meta">
            <div class="editor-doc-icon">${icon('description',18)}</div>
            <div class="editor-doc-copy">
                <span class="editor-doc-label" data-editor-label="editorDocument">${esc(t('editorDocument'))}</span>
                <strong title="${esc(name)}">${esc(truncate(name, 42))}</strong>
            </div>
            <span class="editor-save-state saved" data-save-state>${esc(t('editorSaved'))}</span>
        </div>
        <div class="editor-toolbar-groups">
            <div class="editor-tool-group" aria-label="${esc(t('editorHeading'))}">
                <span class="editor-group-label" data-editor-label="editorHeading">${esc(t('editorHeading'))}</span>
                <button data-cmd="formatBlock:h1" title="${esc(t('editorHeading'))} 1">${icon('format_h1',20)}</button>
                <button data-cmd="formatBlock:h2" title="${esc(t('editorHeading'))} 2">${icon('format_h2',20)}</button>
                <button data-cmd="formatBlock:h3" title="${esc(t('editorHeading'))} 3">${icon('format_h3',20)}</button>
                <button data-cmd="formatBlock:h4" title="${esc(t('editorHeading'))} 4">${icon('format_h4',20)}</button>
                <button data-cmd="formatBlock:h5" title="${esc(t('editorHeading'))} 5">${icon('format_h5',20)}</button>
                <button data-cmd="formatBlock:h6" title="${esc(t('editorHeading'))} 6">${icon('format_h6',20)}</button>
            </div>
            <div class="editor-tool-group" aria-label="${esc(t('editorFormat'))}">
                <span class="editor-group-label" data-editor-label="editorFormat">${esc(t('editorFormat'))}</span>
                <button data-cmd="bold" data-title-key="editorBold" title="${esc(t('editorBold'))} Ctrl+B">${icon('format_bold',20)}<span data-editor-label="editorBold">${esc(t('editorBold'))}</span></button>
                <button data-cmd="italic" data-title-key="editorItalic" title="${esc(t('editorItalic'))} Ctrl+I">${icon('format_italic',20)}<span data-editor-label="editorItalic">${esc(t('editorItalic'))}</span></button>
                <button data-cmd="formatBlock:blockquote" data-title-key="editorQuote" title="${esc(t('editorQuote'))}">${icon('format_quote',16)}<span data-editor-label="editorQuote">${esc(t('editorQuote'))}</span></button>
                <button data-cmd="formatBlock:pre" data-title-key="editorCode" title="${esc(t('editorCode'))}">${icon('code',16)}<span data-editor-label="editorCode">${esc(t('editorCode'))}</span></button>
            </div>
            <div class="editor-tool-group" aria-label="${esc(t('editorInsert'))}">
                <span class="editor-group-label" data-editor-label="editorInsert">${esc(t('editorInsert'))}</span>
                <button data-cmd="insertUnorderedList" data-title-key="editorList" title="${esc(t('editorList'))}">${icon('format_list_bulleted',16)}<span data-editor-label="editorList">${esc(t('editorList'))}</span></button>
                <button data-cmd="insertOrderedList" data-title-key="editorOrderedList" title="${esc(t('editorOrderedList'))}">${icon('format_list_numbered',16)}<span data-editor-label="editorOrderedList">${esc(t('editorOrderedList'))}</span></button>
                <button data-cmd="link" data-title-key="editorLink" title="${esc(t('editorLink'))} Ctrl+K">${icon('link',16)}<span data-editor-label="editorLink">${esc(t('editorLink'))}</span></button>
                <button data-cmd="image" data-title-key="editorImage" title="${esc(t('editorImage'))}">${icon('image',16)}<span data-editor-label="editorImage">${esc(t('editorImage'))}</span></button>
                <button data-cmd="table" data-title-key="editorTable" title="${esc(t('editorTable'))}">${icon('table_chart',16)}<span data-editor-label="editorTable">${esc(t('editorTable'))}</span></button>
            </div>
            <div class="editor-tool-group" aria-label="${esc(t('editorView'))}">
                <span class="editor-group-label" data-editor-label="editorView">${esc(t('editorView'))}</span>
                <button class="editor-icon-only" data-cmd="find" data-title-key="editorFind" title="${esc(t('editorFind'))} Ctrl+F">${icon('search',16)}</button>
                <button class="editor-icon-only" data-cmd="toggleRaw" data-raw-toggle title="${esc(t('editorRaw'))}">${icon('code',16)}</button>
                <button data-cmd="zoomOut" title="${esc(t('zoomOut'))}">${icon('remove',16)}</button>
                <span class="editor-zoom-label" data-editor-zoom>100%</span>
                <button data-cmd="zoomIn" title="${esc(t('zoomIn'))}">${icon('add',16)}</button>
                <button data-cmd="zoomReset" title="${esc(t('editorZoomReset'))}">${icon('fit_screen',16)}</button>
            </div>
        </div>
    </div>
    <div class="editor-find-bar hidden" data-editor-find>
        <div class="editor-find-row">
            <span class="editor-find-icon">${icon('search',15)}</span>
            <input type="text" data-find-input placeholder="${esc(t('editorFindPlaceholder'))}" aria-label="${esc(t('editorFind'))}">
            <span class="editor-find-count" data-find-count></span>
            <button data-find-replace-toggle title="${esc(t('editorReplace'))} Ctrl+Shift+F">${icon('refresh',14)}</button>
            <button data-find-prev title="${esc(t('back'))}">${icon('arrow_back',14)}</button>
            <button data-find-next title="${esc(t('forward'))}">${icon('arrow_forward',14)}</button>
            <button data-find-close title="${esc(t('close'))}">${icon('close',14)}</button>
        </div>
        <div class="editor-replace-row hidden" data-replace-row>
            <span class="editor-find-icon">${icon('drive_file_move',15)}</span>
            <input type="text" data-replace-input placeholder="${esc(t('editorReplacePlaceholder'))}" aria-label="${esc(t('editorReplace'))}">
            <button class="editor-replace-action" data-replace-one>${esc(t('editorReplaceCurrent'))}</button>
            <button class="editor-replace-action" data-replace-all>${esc(t('editorReplaceAll'))}</button>
        </div>
    </div>
    <div class="markdown-editor-scroll">
        <div class="markdown-editor-page" contenteditable="true" spellcheck="true" aria-label="${esc(name)}"></div>
        <textarea class="markdown-raw-editor hidden" spellcheck="false" aria-label="${esc(t('editorRaw'))}"></textarea>
    </div>`;
    const editor = shell.querySelector('.markdown-editor-page');
    const rawEditor = shell.querySelector('.markdown-raw-editor');
    entry.editor = editor;
    entry.rawEditor = rawEditor;
    entry.imageViewId = 'markdown-images-' + (++markdownImageViewSequence);
    entry.loadingImages = new Set();
    entry.saveState = shell.querySelector('[data-save-state]');
    entry.rawToggle = shell.querySelector('[data-raw-toggle]');
    entry.zoomLabel = shell.querySelector('[data-editor-zoom]');
    entry.findBar = shell.querySelector('[data-editor-find]');
    entry.findInput = shell.querySelector('[data-find-input]');
    entry.findCount = shell.querySelector('[data-find-count]');
    entry.replaceRow = shell.querySelector('[data-replace-row]');
    entry.replaceInput = shell.querySelector('[data-replace-input]');
    editor.innerHTML = markdownToHtml(markdown) || '<p><br></p>';
    prepareEditorMedia(entry);
    rawEditor.value = markdown || '';
    const editorScroll = shell.querySelector('.markdown-editor-scroll');
    entry.editorScroll = editorScroll;
    rawEditor.wrap = 'soft';
    editorScroll.style.setProperty('--editor-zoom', String(entry.zoom || 1));
    setupMomentumScroll(editorScroll, { multiplier:0.82, friction:0.84, maxVelocity:130 });
    const toolbar = shell.querySelector('.markdown-editor-toolbar');
    entry.toolbarWrapCleanup = setupMarkdownToolbarWrapObserver(toolbar);
    toolbar.addEventListener('mousedown', e => {
        if (e.target.closest('[data-cmd]')) e.preventDefault();
    });
    toolbar.addEventListener('click', e => {
        const btn = e.target.closest('[data-cmd]');
        if (!btn) return;
        e.preventDefault();
        runMarkdownEditorCommand(entry, btn.dataset.cmd);
    });
    editor.addEventListener('keydown', e => handleMarkdownEditorShortcut(e, entry));
    editor.addEventListener('input', () => scheduleMarkdownAutoSave(entry));
    editor.addEventListener('keyup', () => refreshEditorToolbarState(entry));
    editor.addEventListener('mouseup', () => refreshEditorToolbarState(entry));
    editor.addEventListener('paste', e => pasteIntoMarkdownEditor(e, entry));
    editor.addEventListener('dragstart', e => handleEditorImageDragStart(e, entry));
    editor.addEventListener('dragover', e => handleEditorImageDragOver(e, entry));
    editor.addEventListener('drop', e => handleEditorImageDrop(e, entry));
    editor.addEventListener('dragend', () => { entry.draggedImage = null; });
    rawEditor.addEventListener('keydown', e => handleMarkdownEditorShortcut(e, entry));
    rawEditor.addEventListener('input', () => {
        autoSizeRawMarkdownEditor(entry);
        scheduleMarkdownAutoSave(entry);
    });
    entry.findInput.addEventListener('input', () => updateEditorFind(entry));
    entry.findInput.addEventListener('keydown', e => {
        if (e.key === 'Enter') { e.preventDefault(); jumpEditorFind(entry, e.shiftKey ? -1 : 1); }
        if (e.key === 'Escape') { e.preventDefault(); closeEditorFind(entry); }
    });
    if (entry.replaceInput) {
        entry.replaceInput.addEventListener('keydown', e => {
            if (e.key === 'Enter') { e.preventDefault(); replaceCurrentEditorFind(entry); }
            if (e.key === 'Escape') { e.preventDefault(); closeEditorFind(entry); }
        });
    }
    shell.querySelector('[data-find-replace-toggle]').addEventListener('click', () => openEditorReplace(entry));
    shell.querySelector('[data-find-prev]').addEventListener('click', () => jumpEditorFind(entry, -1));
    shell.querySelector('[data-find-next]').addEventListener('click', () => jumpEditorFind(entry, 1));
    shell.querySelector('[data-find-close]').addEventListener('click', () => closeEditorFind(entry));
    shell.querySelector('[data-replace-one]').addEventListener('click', () => replaceCurrentEditorFind(entry));
    shell.querySelector('[data-replace-all]').addEventListener('click', () => replaceAllEditorFind(entry));
    updateRawToggle(entry);
    applyEditorZoom(entry);
    updateMarkdownSaveState(entry, 'saved');
    return shell;
}

function setupMarkdownToolbarWrapObserver(toolbar) {
    if (!toolbar) return null;
    let frame = 0;
    let lastMeasuredWidth = -1;
    let forceNext = false;
    const schedule = (force = false) => {
        forceNext = forceNext || force;
        if (frame) return;
        frame = requestAnimationFrame(() => {
            frame = 0;
            const shouldForce = forceNext;
            forceNext = false;
            const width = toolbar.isConnected && toolbar.offsetParent !== null ? toolbar.clientWidth : 0;
            if (!shouldForce && width === lastMeasuredWidth) return;
            lastMeasuredWidth = width;
            syncMarkdownToolbarLabels(toolbar);
        });
    };
    toolbar._scheduleToolbarLabels = schedule;

    let observer = null;
    if (typeof ResizeObserver === 'function') {
        observer = new ResizeObserver(schedule);
        observer.observe(toolbar);
        const groups = toolbar.querySelector('.editor-toolbar-groups');
        if (groups) observer.observe(groups);
    } else {
        window.addEventListener('resize', schedule);
    }
    schedule(true);
    return () => {
        if (frame) cancelAnimationFrame(frame);
        if (observer) observer.disconnect();
        else window.removeEventListener('resize', schedule);
        delete toolbar._scheduleToolbarLabels;
    };
}

function scheduleMarkdownToolbarLabelSync(entry) {
    const toolbar = entry && entry.panel && entry.panel.querySelector('.markdown-editor-toolbar');
    if (!toolbar) return;
    if (typeof toolbar._scheduleToolbarLabels === 'function') toolbar._scheduleToolbarLabels(true);
    else syncMarkdownToolbarLabels(toolbar);
}

function syncMarkdownToolbarLabels(toolbar) {
    const groupsWrap = toolbar && toolbar.querySelector('.editor-toolbar-groups');
    if (!groupsWrap || !toolbar.isConnected || toolbar.offsetParent === null) return;
    toolbar.classList.remove('editor-toolbar-groups-wrapped');
    const groups = Array.from(groupsWrap.children).filter(child => child.classList && child.classList.contains('editor-tool-group'));
    if (groups.length < 2) return;
    const firstTop = groups[0].offsetTop;
    const wrapped = groups.some(group => Math.abs(group.offsetTop - firstTop) > 2);
    toolbar.classList.toggle('editor-toolbar-groups-wrapped', wrapped);
}

function runMarkdownEditorCommand(entry, command) {
    if (!entry) return;
    if (command === 'toggleRaw') { toggleRawMarkdown(entry); return; }
    if (command === 'find') { openEditorFind(entry); return; }
    if (command === 'zoomIn') { setEditorZoom(entry, (entry.zoom || 1) + 0.1); return; }
    if (command === 'zoomOut') { setEditorZoom(entry, (entry.zoom || 1) - 0.1); return; }
    if (command === 'zoomReset') { setEditorZoom(entry, 1); return; }
    if (command === 'table') { openEditorTableDialog(entry); return; }

    if (entry.rawMode) {
        runRawMarkdownCommand(entry, command);
        return;
    }

    const editor = entry.editor;
    if (!editor) return;
    editor.focus();
    if (command.startsWith('formatBlock:')) {
        toggleBlockFormat(editor, command.split(':')[1]);
    } else if (command === 'link') {
        openEditorLinkDialog(entry);
        return;
    } else if (command === 'image') {
        openEditorImageDialog(entry);
        return;
    } else {
        document.execCommand(command, false, null);
    }
    normalizeEditorDom(editor);
    prepareEditorMedia(entry);
    refreshEditorToolbarState(entry);
    editor.dispatchEvent(new Event('input', { bubbles:true }));
}

function handleMarkdownEditorShortcut(e, entry) {
    if (!e.ctrlKey && !e.metaKey) return;
    const key = e.key.toLowerCase();
    if (key === 'f' && e.shiftKey) { e.preventDefault(); openEditorReplace(entry); return; }
    if (key === 'f') { e.preventDefault(); openEditorFind(entry); return; }
    if (key === 'b') { e.preventDefault(); runMarkdownEditorCommand(entry, 'bold'); }
    if (key === 'i') { e.preventDefault(); runMarkdownEditorCommand(entry, 'italic'); }
    if (key === 'k') { e.preventDefault(); runMarkdownEditorCommand(entry, 'link'); }
    if (key === '+' || key === '=') { e.preventDefault(); runMarkdownEditorCommand(entry, 'zoomIn'); }
    if (key === '-') { e.preventDefault(); runMarkdownEditorCommand(entry, 'zoomOut'); }
    if (key === '0') { e.preventDefault(); runMarkdownEditorCommand(entry, 'zoomReset'); }
    if (e.shiftKey && e.key === '8') { e.preventDefault(); runMarkdownEditorCommand(entry, 'insertUnorderedList'); }
    if (e.shiftKey && e.key === '7') { e.preventDefault(); runMarkdownEditorCommand(entry, 'insertOrderedList'); }
}

function getEditorMarkdown(entry) {
    if (!entry) return '';
    return entry.rawMode && entry.rawEditor
        ? entry.rawEditor.value.replace(/\r\n/g, '\n')
        : editorHtmlToMarkdown(entry.editor);
}

function toggleRawMarkdown(entry) {
    if (!entry || !entry.editor || !entry.rawEditor) return;
    closeEditorFind(entry, false);
    const scrollState = captureMarkdownEditorScroll(entry);
    if (!entry.rawMode) {
        entry.rawEditor.value = editorHtmlToMarkdown(entry.editor);
        entry.renderedMarkdown = entry.rawEditor.value;
        entry.editor.classList.add('hidden');
        entry.rawEditor.classList.remove('hidden');
        entry.rawMode = true;
        autoSizeRawMarkdownEditor(entry);
        focusWithoutScroll(entry.rawEditor);
    } else {
        if (entry.rawEditor.value !== entry.renderedMarkdown) {
            entry.editor.innerHTML = markdownToHtml(entry.rawEditor.value) || '<p><br></p>';
            normalizeEditorDom(entry.editor);
        }
        prepareEditorMedia(entry);
        entry.rawEditor.classList.add('hidden');
        entry.editor.classList.remove('hidden');
        entry.rawMode = false;
        focusWithoutScroll(entry.editor);
    }
    restoreMarkdownEditorScroll(entry, scrollState);
    updateRawToggle(entry);
    scheduleMarkdownAutoSave(entry);
}

function captureMarkdownEditorScroll(entry) {
    const scroll = entry && (entry.editorScroll || entry.panel?.querySelector('.markdown-editor-scroll'));
    if (!scroll) return { ratio:0, top:0 };
    const max = Math.max(0, scroll.scrollHeight - scroll.clientHeight);
    return { ratio:max ? scroll.scrollTop / max : 0, top:scroll.scrollTop };
}

function restoreMarkdownEditorScroll(entry, state) {
    const scroll = entry && (entry.editorScroll || entry.panel?.querySelector('.markdown-editor-scroll'));
    if (!scroll || !state) return;
    requestAnimationFrame(() => {
        if (entry.rawMode) autoSizeRawMarkdownEditor(entry);
        const max = Math.max(0, scroll.scrollHeight - scroll.clientHeight);
        scroll.scrollTop = max ? Math.round(state.ratio * max) : Math.min(state.top || 0, max);
    });
}

function autoSizeRawMarkdownEditor(entry) {
    const textarea = entry && entry.rawEditor;
    const scroll = entry && (entry.editorScroll || entry.panel?.querySelector('.markdown-editor-scroll'));
    if (!textarea || textarea.classList.contains('hidden')) return;
    textarea.style.height = 'auto';
    const minHeight = scroll ? Math.max(260, scroll.clientHeight - 74) : 260;
    textarea.style.height = Math.max(minHeight, textarea.scrollHeight + 2) + 'px';
}

function focusWithoutScroll(el) {
    if (!el) return;
    try { el.focus({ preventScroll:true }); }
    catch { el.focus(); }
}

function updateRawToggle(entry) {
    if (!entry || !entry.rawToggle) return;
    entry.rawToggle.classList.toggle('active', !!entry.rawMode);
    entry.rawToggle.title = entry.rawMode ? t('editorRich') : t('editorRaw');
    entry.rawToggle.innerHTML = icon(entry.rawMode ? 'description' : 'code', 16);
}

function refreshOpenEditorsI18n() {
    if (workspaceTabs) {
        const filesLabel = workspaceTabs.querySelector('[data-tab-id="files"] span');
        if (filesLabel) filesLabel.textContent = t('filesTab');
    }
    markdownTabs.forEach(entry => {
        if (!entry || !entry.panel) return;
        entry.panel.querySelectorAll('[data-editor-label]').forEach(el => {
            const key = el.dataset.editorLabel;
            if (key) el.textContent = t(key);
        });
        entry.panel.querySelectorAll('[data-cmd^="formatBlock:h"]').forEach(btn => {
            btn.title = t('editorHeading') + ' ' + btn.dataset.cmd.replace('formatBlock:h', '');
        });
        entry.panel.querySelectorAll('[data-title-key]').forEach(btn => {
            const key = btn.dataset.titleKey;
            if (!key) return;
            const shortcut = btn.dataset.cmd === 'bold' ? ' Ctrl+B'
                : (btn.dataset.cmd === 'italic' ? ' Ctrl+I'
                    : (btn.dataset.cmd === 'link' ? ' Ctrl+K'
                        : (btn.dataset.cmd === 'find' ? ' Ctrl+F' : '')));
            btn.title = t(key) + shortcut;
        });
        const zoomOut = entry.panel.querySelector('[data-cmd="zoomOut"]');
        const zoomIn = entry.panel.querySelector('[data-cmd="zoomIn"]');
        const zoomReset = entry.panel.querySelector('[data-cmd="zoomReset"]');
        if (zoomOut) zoomOut.title = t('zoomOut');
        if (zoomIn) zoomIn.title = t('zoomIn');
        if (zoomReset) zoomReset.title = t('editorZoomReset');
        if (entry.rawEditor) entry.rawEditor.setAttribute('aria-label', t('editorRaw'));
        if (entry.findInput) {
            entry.findInput.placeholder = t('editorFindPlaceholder');
            entry.findInput.setAttribute('aria-label', t('editorFind'));
        }
        if (entry.replaceInput) {
            entry.replaceInput.placeholder = t('editorReplacePlaceholder');
            entry.replaceInput.setAttribute('aria-label', t('editorReplace'));
        }
        const replaceOne = entry.panel.querySelector('[data-replace-one]');
        const replaceAll = entry.panel.querySelector('[data-replace-all]');
        const replaceToggle = entry.panel.querySelector('[data-find-replace-toggle]');
        if (replaceOne) replaceOne.textContent = t('editorReplaceCurrent');
        if (replaceAll) replaceAll.textContent = t('editorReplaceAll');
        if (replaceToggle) replaceToggle.title = t('editorReplace') + ' Ctrl+Shift+F';
        updateRawToggle(entry);
        const state = ['saving', 'dirty', 'error'].find(name => entry.saveState && entry.saveState.classList.contains(name)) || 'saved';
        updateMarkdownSaveState(entry, state);
        scheduleMarkdownToolbarLabelSync(entry);
    });
}

function openEditorFind(entry) {
    if (!entry || !entry.findBar || !entry.findInput) return;
    entry.findBar.classList.remove('replace-mode');
    if (entry.replaceRow) entry.replaceRow.classList.add('hidden');
    entry.findBar.classList.remove('hidden');
    updateEditorFind(entry);
    entry.findInput.focus();
    entry.findInput.select();
}

function openEditorReplace(entry) {
    if (!entry || !entry.findBar || !entry.findInput) return;
    entry.findBar.classList.add('replace-mode');
    if (entry.replaceRow) entry.replaceRow.classList.remove('hidden');
    entry.findBar.classList.remove('hidden');
    updateEditorFind(entry);
    entry.findInput.focus();
    entry.findInput.select();
}

function closeEditorFind(entry, restoreFocus = true) {
    if (!entry) return;
    clearEditorFindMarks(entry);
    entry.findIndex = -1;
    entry.findMatches = [];
    if (entry.findBar) entry.findBar.classList.add('hidden');
    if (entry.replaceRow) entry.replaceRow.classList.add('hidden');
    if (entry.findBar) entry.findBar.classList.remove('replace-mode');
    if (entry.findCount) entry.findCount.textContent = '';
    if (restoreFocus) (entry.rawMode ? entry.rawEditor : entry.editor)?.focus();
}

function updateEditorFind(entry) {
    if (!entry || !entry.findInput) return;
    const query = entry.findInput.value || '';
    entry.findIndex = -1;
    entry.findMatches = [];
    if (entry.rawMode) {
        updateRawEditorFind(entry, query);
    } else {
        updateRichEditorFind(entry, query);
    }
    if (entry.findMatches.length) {
        entry.findIndex = 0;
        selectEditorFindMatch(entry, 0);
    } else {
        updateEditorFindCount(entry);
    }
}

function updateRawEditorFind(entry, query) {
    const textarea = entry.rawEditor;
    if (!textarea) return;
    if (!query) return;
    const haystack = textarea.value.toLowerCase();
    const needle = query.toLowerCase();
    let index = haystack.indexOf(needle);
    while (index >= 0) {
        entry.findMatches.push({ start:index, end:index + query.length });
        index = haystack.indexOf(needle, index + Math.max(1, query.length));
    }
}

function updateRichEditorFind(entry, query) {
    clearEditorFindMarks(entry);
    if (!query || !entry.editor) return;
    const needle = query.toLowerCase();
    const walker = document.createTreeWalker(entry.editor, NodeFilter.SHOW_TEXT, {
        acceptNode(node) {
            if (!node.nodeValue || !node.nodeValue.toLowerCase().includes(needle)) return NodeFilter.FILTER_REJECT;
            if (node.parentElement && node.parentElement.closest('mark.editor-find-match')) return NodeFilter.FILTER_REJECT;
            return NodeFilter.FILTER_ACCEPT;
        }
    });
    const textNodes = [];
    while (walker.nextNode()) textNodes.push(walker.currentNode);
    textNodes.forEach(node => markTextNodeMatches(node, query, entry.findMatches));
}

function markTextNodeMatches(node, query, matches) {
    const text = node.nodeValue;
    const lower = text.toLowerCase();
    const needle = query.toLowerCase();
    const frag = document.createDocumentFragment();
    let pos = 0, index = lower.indexOf(needle);
    while (index >= 0) {
        if (index > pos) frag.appendChild(document.createTextNode(text.slice(pos, index)));
        const mark = document.createElement('mark');
        mark.className = 'editor-find-match';
        mark.textContent = text.slice(index, index + query.length);
        frag.appendChild(mark);
        matches.push(mark);
        pos = index + query.length;
        index = lower.indexOf(needle, pos);
    }
    if (pos < text.length) frag.appendChild(document.createTextNode(text.slice(pos)));
    node.replaceWith(frag);
}

function clearEditorFindMarks(entry) {
    if (!entry || !entry.editor) return;
    entry.editor.querySelectorAll('mark.editor-find-match').forEach(mark => {
        mark.replaceWith(document.createTextNode(mark.textContent || ''));
    });
    entry.editor.normalize();
}

function jumpEditorFind(entry, direction) {
    if (!entry || !entry.findMatches || !entry.findMatches.length) {
        updateEditorFind(entry);
        return;
    }
    const total = entry.findMatches.length;
    entry.findIndex = (Number(entry.findIndex || 0) + direction + total) % total;
    selectEditorFindMatch(entry, entry.findIndex);
}

function selectEditorFindMatch(entry, index) {
    if (!entry || !entry.findMatches || !entry.findMatches.length) {
        updateEditorFindCount(entry);
        return;
    }
    if (entry.rawMode) {
        const match = entry.findMatches[index];
        scrollRawEditorToMatch(entry, match);
    } else {
        entry.findMatches.forEach(mark => mark.classList.remove('current'));
        const mark = entry.findMatches[index];
        if (mark && mark.parentNode) {
            mark.classList.add('current');
            mark.scrollIntoView({ block:'center', inline:'nearest' });
        }
    }
    updateEditorFindCount(entry);
}

function scrollRawEditorToMatch(entry, match) {
    if (!entry || !entry.rawEditor || !match) return;
    const textarea = entry.rawEditor;
    const scroll = entry.editorScroll || entry.panel?.querySelector('.markdown-editor-scroll');
    if (!scroll) return;
    const before = textarea.value.slice(0, match.start);
    const lineIndex = before.split('\n').length - 1;
    const lineHeight = parseFloat(getComputedStyle(textarea).lineHeight) || 22;
    const top = textarea.offsetTop + lineIndex * lineHeight - scroll.clientHeight / 2;
    scroll.scrollTop = Math.max(0, top);
}

function updateEditorFindCount(entry) {
    if (!entry || !entry.findCount) return;
    const total = entry.findMatches ? entry.findMatches.length : 0;
    if (!entry.findInput || !entry.findInput.value) {
        entry.findCount.textContent = '';
    } else if (!total) {
        entry.findCount.textContent = t('editorFindNoResults');
    } else {
        entry.findCount.textContent = (Number(entry.findIndex) + 1) + '/' + total;
    }
}

function replaceCurrentEditorFind(entry) {
    if (!entry || !entry.findInput || !entry.findInput.value) return;
    if (!entry.findMatches || !entry.findMatches.length) updateEditorFind(entry);
    if (!entry.findMatches || !entry.findMatches.length) return;
    const replacement = entry.replaceInput ? entry.replaceInput.value : '';
    const focusTarget = document.activeElement === entry.replaceInput ? entry.replaceInput : entry.findInput;

    if (entry.rawMode) {
        const match = entry.findMatches[Math.max(0, entry.findIndex || 0)];
        if (!match || !entry.rawEditor) return;
        entry.rawEditor.value = entry.rawEditor.value.slice(0, match.start) + replacement + entry.rawEditor.value.slice(match.end);
        autoSizeRawMarkdownEditor(entry);
        entry.rawEditor.dispatchEvent(new Event('input', { bubbles:true }));
    } else {
        const mark = entry.findMatches[Math.max(0, entry.findIndex || 0)];
        if (!mark || !mark.parentNode) return;
        mark.replaceWith(document.createTextNode(replacement));
        entry.editor.normalize();
        entry.editor.dispatchEvent(new Event('input', { bubbles:true }));
    }

    updateEditorFind(entry);
    focusWithoutScroll(focusTarget);
}

function replaceAllEditorFind(entry) {
    if (!entry || !entry.findInput || !entry.findInput.value) return;
    if (!entry.findMatches || !entry.findMatches.length) updateEditorFind(entry);
    if (!entry.findMatches || !entry.findMatches.length) return;
    const replacement = entry.replaceInput ? entry.replaceInput.value : '';
    const focusTarget = document.activeElement === entry.replaceInput ? entry.replaceInput : entry.findInput;

    if (entry.rawMode) {
        const pattern = new RegExp(escapeRegExp(entry.findInput.value), 'gi');
        entry.rawEditor.value = entry.rawEditor.value.replace(pattern, () => replacement);
        autoSizeRawMarkdownEditor(entry);
        entry.rawEditor.dispatchEvent(new Event('input', { bubbles:true }));
    } else {
        entry.findMatches.slice().forEach(mark => {
            if (mark && mark.parentNode) mark.replaceWith(document.createTextNode(replacement));
        });
        entry.editor.normalize();
        entry.editor.dispatchEvent(new Event('input', { bubbles:true }));
    }

    updateEditorFind(entry);
    focusWithoutScroll(focusTarget);
}

function escapeRegExp(value) {
    return String(value || '').replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

function runRawMarkdownCommand(entry, command) {
    const textarea = entry.rawEditor;
    if (!textarea) return;
    textarea.focus();
    if (command.startsWith('formatBlock:')) {
        const tag = command.split(':')[1];
        if (/h[1-6]/.test(tag)) toggleLinePrefix(textarea, '#'.repeat(Number(tag[1])) + ' ', /^#{1,6}\s+/);
        else if (tag === 'blockquote') toggleLinePrefix(textarea, '> ', /^>\s?/);
        else if (tag === 'pre') toggleFence(textarea);
    } else if (command === 'bold') wrapTextareaSelection(textarea, '**', '**', 'texto');
    else if (command === 'italic') wrapTextareaSelection(textarea, '*', '*', 'texto');
    else if (command === 'insertUnorderedList') toggleLinePrefix(textarea, '- ', /^[-*+]\s+/);
    else if (command === 'insertOrderedList') toggleOrderedPrefix(textarea);
    else if (command === 'link') {
        openEditorLinkDialog(entry);
        return;
    } else if (command === 'image') {
        openEditorImageDialog(entry);
        return;
    }
    textarea.dispatchEvent(new Event('input', { bubbles:true }));
}

function toggleLinePrefix(textarea, prefix, matcher) {
    const start = textarea.selectionStart, end = textarea.selectionEnd;
    const value = textarea.value;
    const lineStart = value.lastIndexOf('\n', Math.max(0, start - 1)) + 1;
    const lineEndPos = value.indexOf('\n', end);
    const lineEnd = lineEndPos === -1 ? value.length : lineEndPos;
    const block = value.slice(lineStart, lineEnd);
    const lines = block.split('\n');
    const allHave = lines.every(line => !line.trim() || matcher.test(line));
    const next = lines.map(line => {
        if (!line.trim()) return line;
        const stripped = line.replace(matcher, '');
        return allHave ? stripped : prefix + stripped;
    }).join('\n');
    textarea.value = value.slice(0, lineStart) + next + value.slice(lineEnd);
    textarea.setSelectionRange(lineStart, lineStart + next.length);
}

function toggleOrderedPrefix(textarea) {
    const start = textarea.selectionStart, end = textarea.selectionEnd;
    const value = textarea.value;
    const lineStart = value.lastIndexOf('\n', Math.max(0, start - 1)) + 1;
    const lineEndPos = value.indexOf('\n', end);
    const lineEnd = lineEndPos === -1 ? value.length : lineEndPos;
    const block = value.slice(lineStart, lineEnd);
    const lines = block.split('\n');
    const allHave = lines.every(line => !line.trim() || /^\d+\.\s+/.test(line));
    let n = 1;
    const next = lines.map(line => {
        if (!line.trim()) return line;
        return allHave ? line.replace(/^\d+\.\s+/, '') : line.replace(/^\d+\.\s+/, '').replace(/^/, (n++) + '. ');
    }).join('\n');
    textarea.value = value.slice(0, lineStart) + next + value.slice(lineEnd);
    textarea.setSelectionRange(lineStart, lineStart + next.length);
}

function toggleFence(textarea) {
    const start = textarea.selectionStart, end = textarea.selectionEnd;
    const value = textarea.value;
    const selected = value.slice(start, end) || 'codigo';
    const fenced = selected.startsWith('```\n') && selected.endsWith('\n```');
    const next = fenced ? selected.replace(/^```\n/, '').replace(/\n```$/, '') : '```\n' + selected.replace(/\n?$/, '\n') + '```';
    textarea.value = value.slice(0, start) + next + value.slice(end);
    textarea.setSelectionRange(start, start + next.length);
}

function wrapTextareaSelection(textarea, before, after, placeholder) {
    const start = textarea.selectionStart, end = textarea.selectionEnd;
    const value = textarea.value;
    const selected = value.slice(start, end) || placeholder || '';
    const hasWrap = selected.startsWith(before) && selected.endsWith(after);
    const next = hasWrap ? selected.slice(before.length, selected.length - after.length) : before + selected + after;
    textarea.value = value.slice(0, start) + next + value.slice(end);
    textarea.setSelectionRange(start + (hasWrap ? 0 : before.length), start + next.length - (hasWrap ? 0 : after.length));
}

function insertTextareaText(textarea, text) {
    const start = textarea.selectionStart, end = textarea.selectionEnd;
    textarea.value = textarea.value.slice(0, start) + text + textarea.value.slice(end);
    textarea.setSelectionRange(start + text.length, start + text.length);
}

function toggleBlockFormat(editor, targetTag) {
    const block = getCurrentEditorBlock(editor);
    if (!block) {
        document.execCommand('formatBlock', false, targetTag);
        return;
    }
    const current = block.tagName.toLowerCase();
    if (current === targetTag || (targetTag === 'pre' && block.closest('pre'))) {
        replaceBlock(block.closest('pre') || block, 'p');
    } else {
        replaceBlock(block, targetTag);
    }
}

function getCurrentEditorBlock(editor) {
    const sel = window.getSelection();
    if (!sel || !sel.rangeCount) return null;
    let node = sel.anchorNode;
    if (!node || !editor.contains(node)) return null;
    if (node.nodeType === Node.TEXT_NODE) node = node.parentNode;
    while (node && node !== editor) {
        if (node.nodeType === Node.ELEMENT_NODE && /^(p|div|h[1-6]|blockquote|pre|li)$/i.test(node.tagName)) return node;
        node = node.parentNode;
    }
    return null;
}

function replaceBlock(block, tag) {
    const next = document.createElement(tag);
    if (tag === 'pre') {
        const code = document.createElement('code');
        code.textContent = block.innerText.replace(/\n+$/, '') || 'codigo';
        next.appendChild(code);
    } else {
        next.innerHTML = block.tagName.toLowerCase() === 'pre'
            ? esc(block.innerText.replace(/\n+$/, '') || '')
            : (block.innerHTML || '<br>');
    }
    block.replaceWith(next);
    placeCaretAtEnd(next);
}

function placeCaretAtEnd(el) {
    const range = document.createRange();
    range.selectNodeContents(el);
    range.collapse(false);
    const sel = window.getSelection();
    sel.removeAllRanges();
    sel.addRange(range);
}

function normalizeEditorDom(editor) {
    editor.querySelectorAll('script,style,iframe,object,embed,link,meta,base,form,input,button,textarea,select,template,svg,math').forEach(el => el.remove());
    editor.querySelectorAll('*').forEach(el => {
        Array.from(el.attributes).forEach(attribute => {
            const name = attribute.name.toLowerCase();
            if (name === 'style') {
                const alignment = /^(td|th)$/i.test(el.tagName) ? safeCellAlignment(attribute.value) : '';
                if (alignment) el.setAttribute('style', 'text-align:' + alignment);
                else el.removeAttribute('style');
                return;
            }
            if (name.startsWith('on') || name === 'srcdoc' || name === 'formaction' ||
                name === 'xlink:href' || name === 'srcset' ||
                name === 'poster' || name === 'action' || name === 'data') {
                el.removeAttribute(attribute.name);
                return;
            }
            if (name === 'href') {
                const safe = safeLinkUrl(attribute.value);
                if (safe) el.setAttribute('href', safe);
                else el.removeAttribute('href');
            } else if (name === 'src') {
                const safe = safeImageUrl(attribute.value);
                if (safe) el.setAttribute('src', safe);
                else el.removeAttribute('src');
            }
        });
    });
    editor.querySelectorAll('pre pre').forEach(pre => {
        pre.replaceWith(document.createTextNode(pre.innerText));
    });
    editor.querySelectorAll('pre').forEach(pre => {
        const nested = pre.querySelectorAll('pre, blockquote');
        nested.forEach(el => el.replaceWith(document.createTextNode(el.innerText)));
        if (!pre.querySelector('code')) {
            const code = document.createElement('code');
            code.textContent = pre.innerText.replace(/\n+$/, '');
            pre.textContent = '';
            pre.appendChild(code);
        }
    });
}

function refreshEditorToolbarState(entry) {
    if (!entry || !entry.editor || entry.rawMode) return;
    const toolbar = entry.panel.querySelector('.markdown-editor-toolbar');
    if (!toolbar) return;
    const block = getCurrentEditorBlock(entry.editor);
    const tag = block ? block.tagName.toLowerCase() : '';
    toolbar.querySelectorAll('[data-cmd^="formatBlock:"]').forEach(btn => {
        btn.classList.toggle('active', btn.dataset.cmd === 'formatBlock:' + tag);
    });
    toolbar.querySelector('[data-cmd="bold"]')?.classList.toggle('active', document.queryCommandState('bold'));
    toolbar.querySelector('[data-cmd="italic"]')?.classList.toggle('active', document.queryCommandState('italic'));
}

function pastePlainText(e, editor) {
    if (!e.clipboardData) return;
    e.preventDefault();
    const text = e.clipboardData.getData('text/plain');
    document.execCommand('insertText', false, text);
    normalizeEditorDom(editor);
}

function pasteIntoMarkdownEditor(e, entry) {
    const items = e.clipboardData ? Array.from(e.clipboardData.items || []) : [];
    const imageItem = items.find(item => item.kind === 'file' && /^image\//i.test(item.type || ''));
    if (!imageItem) {
        pastePlainText(e, entry.editor);
        return;
    }

    e.preventDefault();
    const file = imageItem.getAsFile();
    if (!file) return;
    const reader = new FileReader();
    const selection = captureEditorInsertionState(entry, false);
    const alt = file.name ? file.name.replace(/\.[^.]+$/, '') : 'imagem';
    pendingPastedMarkdownImages.set(entry.id, { entry, selection, alt });
    setStatus(t('editorPasteImage'), true);
    reader.onload = () => {
        window.bridge.uploadMarkdownImageData(entry.id, fileRequestId(entry.app), file.name || 'clipboard.png', String(reader.result || ''));
    };
    reader.onerror = () => {
        pendingPastedMarkdownImages.delete(entry.id);
        setStatus(t('errorPrefix') + t('editorSaveError'), false);
    };
    reader.readAsDataURL(file);
}

function prepareEditorMedia(entry) {
    const editor = entry && entry.editor;
    if (!editor) return;
    editor.querySelectorAll('img').forEach(img => {
        img.draggable = true;
        img.setAttribute('contenteditable', 'false');
        const reference = img.dataset.organessoniumImage;
        if (!reference || img.hasAttribute('src') || entry.loadingImages.has(reference)) return;
        entry.loadingImages.add(reference);
        if (reference.startsWith('organessonium-image://'))
            window.bridge.resolveEncryptedMarkdownImage(entry.imageViewId, entry.app.fileId || fileRequestId(entry.app), reference);
        else
            window.bridge.resolveEncryptedDriveMarkdownImage(entry.imageViewId, reference.slice('organessonium-drive-image://'.length));
    });
}

function handleEditorImageDragStart(e, entry) {
    const img = e.target && e.target.closest ? e.target.closest('.markdown-editor-page img') : null;
    if (!img || !entry || !entry.editor || !entry.editor.contains(img)) return;
    entry.draggedImage = img;
    try {
        e.dataTransfer.effectAllowed = 'move';
        e.dataTransfer.setData('text/plain', img.getAttribute('alt') || img.getAttribute('src') || '');
    } catch (_) {}
}

function handleEditorImageDragOver(e, entry) {
    if (!entry || !entry.draggedImage) return;
    e.preventDefault();
    try { e.dataTransfer.dropEffect = 'move'; } catch (_) {}
}

function handleEditorImageDrop(e, entry) {
    if (!entry || !entry.draggedImage) return;
    const source = entry.draggedImage;
    entry.draggedImage = null;
    if (!source.isConnected) return;
    e.preventDefault();
    const range = caretRangeFromPoint(e.clientX, e.clientY);
    if (!range || !entry.editor.contains(range.startContainer)) return;
    const clone = source.cloneNode(true);
    clone.draggable = true;
    source.remove();
    range.insertNode(clone);
    range.setStartAfter(clone);
    range.collapse(true);
    const selection = window.getSelection();
    selection.removeAllRanges();
    selection.addRange(range);
    normalizeEditorDom(entry.editor);
    prepareEditorMedia(entry);
    entry.editor.dispatchEvent(new Event('input', { bubbles:true }));
}

function caretRangeFromPoint(x, y) {
    if (document.caretRangeFromPoint) return document.caretRangeFromPoint(x, y);
    if (document.caretPositionFromPoint) {
        const pos = document.caretPositionFromPoint(x, y);
        if (!pos) return null;
        const range = document.createRange();
        range.setStart(pos.offsetNode, pos.offset);
        range.collapse(true);
        return range;
    }
    return null;
}

function setEditorZoom(entry, value) {
    if (!entry) return;
    entry.zoom = Math.max(0.7, Math.min(1.8, Number(value) || 1));
    applyEditorZoom(entry);
}

function applyEditorZoom(entry) {
    if (!entry || !entry.panel) return;
    const scroll = entry.panel.querySelector('.markdown-editor-scroll');
    if (scroll) scroll.style.setProperty('--editor-zoom', String(entry.zoom || 1));
    if (entry.zoomLabel) entry.zoomLabel.textContent = Math.round((entry.zoom || 1) * 100) + '%';
    if (entry.rawMode) requestAnimationFrame(() => autoSizeRawMarkdownEditor(entry));
}

function scheduleMarkdownAutoSave(entry) {
    if (!entry || (!entry.editor && !entry.rawEditor)) return;
    clearTimeout(entry.saveTimer);
    if (entry.savingMarkdown !== null) return;
    const markdown = getEditorMarkdown(entry);
    if (markdown === entry.lastSavedMarkdown) {
        updateMarkdownSaveState(entry, 'saved');
        return;
    }
    updateMarkdownSaveState(entry, 'dirty');
    entry.saveTimer = setTimeout(() => saveMarkdownNow(entry), 1800);
}

function saveMarkdownNow(entry) {
    if (!entry || (!entry.editor && !entry.rawEditor)) return;
    clearTimeout(entry.saveTimer);
    if (entry.savingMarkdown !== null) return;
    const markdown = getEditorMarkdown(entry);
    if (markdown === entry.lastSavedMarkdown) {
        updateMarkdownSaveState(entry, 'saved');
        return;
    }
    entry.savingMarkdown = markdown;
    updateMarkdownSaveState(entry, 'saving');
    window.bridge.saveMarkdown(entry.id, fileRequestId(entry.app), entry.app.metadataMessageId || '', entry.app.name, entry.app.path || '/', markdown);
}

function finishMarkdownAutoSave(id, payload) {
    const entry = markdownTabs.get(id);
    if (!entry) return;
    const oldThreadId = fileRequestId(entry.app);
    const oldMetadataMessageId = entry.app.metadataMessageId;
    entry.lastSavedMarkdown = entry.savingMarkdown;
    entry.savingMarkdown = null;
    entry.app = Object.assign(entry.app, payload);
    for (const [key, app] of confirmedApps)
        if ((oldMetadataMessageId && app.metadataMessageId === oldMetadataMessageId) || (oldThreadId && fileRequestId(app) === oldThreadId)) {
            confirmedApps.delete(key);
            break;
        }
    confirmedApps.set(appIdentityKey(entry.app), entry.app);
    projectLibraryChanges();
    filesNeedRefresh = true;
    if (activeWorkspaceTab === 'files') refreshFilesIfNeeded();
    updateMarkdownSaveState(entry, 'saved');
    setStatus(t('editorSaved'), false);
    if (getEditorMarkdown(entry) !== entry.lastSavedMarkdown) {
        if (entry.closeAfterSave) saveMarkdownNow(entry);
        else scheduleMarkdownAutoSave(entry);
    } else if (entry.closeAfterSave) closeMarkdownTab(id);
}

function failMarkdownAutoSave(id, msg) {
    const entry = markdownTabs.get(id);
    if (!entry) return;
    entry.savingMarkdown = null;
    entry.closeAfterSave = false;
    updateMarkdownSaveState(entry, 'error');
    setStatus(t('editorSaveError') + (msg ? ': ' + msg : ''), false);
}

function updateMarkdownSaveState(entry, state) {
    if (!entry || !entry.saveState) return;
    const labels = {
        saved:t('editorSaved'),
        dirty:t('editorUnsaved'),
        saving:t('editorSaving'),
        error:t('editorSaveError')
    };
    entry.saveState.className = 'editor-save-state ' + state;
    entry.saveState.textContent = labels[state] || labels.saved;
}

function editorHtmlToMarkdown(root) {
    const blocks = Array.from(root.childNodes)
        .map(node => blockToMarkdown(node))
        .filter(block => block !== null && block !== undefined);
    return blocks.join('\n\n').replace(/\n{3,}/g, '\n\n').trimEnd();
}

function blockToMarkdown(node, index = 1) {
    if (node.nodeType === Node.TEXT_NODE) return node.nodeValue.trim() || null;
    if (node.nodeType !== Node.ELEMENT_NODE) return '';
    const tag = node.tagName.toLowerCase();
    if (/h[1-6]/.test(tag)) return '#'.repeat(Number(tag[1])) + ' ' + inlineMarkdown(node).trim();
    if (tag === 'p' || tag === 'div') return inlineMarkdown(node).trim();
    if (tag === 'blockquote') return inlineMarkdown(node).split('\n').map(line => '> ' + line).join('\n');
    if (tag === 'pre') return '```\n' + node.innerText.replace(/\n$/,'') + '\n```';
    if (tag === 'ul') return Array.from(node.children)
        .filter(li => li.tagName.toLowerCase() === 'li')
        .map(li => inlineMarkdown(li).trim())
        .filter(Boolean)
        .map(text => '- ' + text)
        .join('\n');
    if (tag === 'ol') {
        let n = 1;
        return Array.from(node.children)
            .filter(li => li.tagName.toLowerCase() === 'li')
            .map(li => inlineMarkdown(li).trim())
            .filter(Boolean)
            .map(text => (n++) + '. ' + text)
            .join('\n');
    }
    if (tag === 'table') return tableToMarkdown(node);
    if (tag === 'hr') return '---';
    if (tag === 'br') return '';
    return inlineMarkdown(node).trim();
}

function inlineMarkdown(node) {
    if (node.nodeType === Node.TEXT_NODE) return node.nodeValue.replace(/\s+/g, ' ');
    if (node.nodeType !== Node.ELEMENT_NODE) return '';
    const tag = node.tagName.toLowerCase();
    const inner = Array.from(node.childNodes).map(inlineMarkdown).join('');
    if (tag === 'strong' || tag === 'b') return '**' + inner + '**';
    if (tag === 'em' || tag === 'i') return '*' + inner + '*';
    if (tag === 'code') return '`' + node.innerText.replace(/`/g, '\\`') + '`';
    if (tag === 'a') return '[' + (inner || node.href) + '](' + (node.getAttribute('href') || '') + ')';
    if (tag === 'img') {
        const src = node.dataset.organessoniumImage || node.getAttribute('src') || '';
        return '![' + escapeMarkdownLabel(node.getAttribute('alt')) + '](' + escapeMarkdownUrl(src) + ')';
    }
    if (tag === 'br') return '\n';
    return inner;
}

function tableToMarkdown(table) {
    const rows = Array.from(table.rows).filter(row => row.cells.length);
    if (!rows.length) return '';
    const width = rows.reduce((max, row) => Math.max(max, row.cells.length), 0);
    const cells = rows.map(row => Array.from({ length:width }, (_, index) => {
        const cell = row.cells[index];
        return cell ? escapeMarkdownCell(inlineMarkdown(cell).replace(/\n+/g, ' ').trim()) : '';
    }));
    const markers = { left:':---', center:':---:', right:'---:' };
    const separator = cells[0].map((_, index) => markers[rows[0].cells[index]?.style.textAlign] || '---');
    return formatMarkdownTable(cells, separator);
}

function formatMarkdownTable([header, ...body], separator) {
    return [header, separator, ...body]
        .map(row => '| ' + row.join(' | ') + ' |')
        .join('\n');
}

function escapeMarkdownCell(text) {
    return text.replace(/[\\|]/g, '\\$&');
}

function markdownToHtml(markdown) {
    const lines = String(markdown || '').replace(/\r\n/g, '\n').split('\n');
    const html = [];
    let list = null, inCode = false, code = [];
    const closeList = () => { if (list) { html.push('</' + list + '>'); list = null; } };
    for (let i = 0; i < lines.length; i++) {
        const line = lines[i];
        if (/^```/.test(line.trim())) {
            if (inCode) { html.push('<pre><code>' + esc(code.join('\n')) + '</code></pre>'); code = []; inCode = false; }
            else { closeList(); inCode = true; }
            continue;
        }
        if (inCode) { code.push(line); continue; }
        if (!line.trim()) { closeList(); continue; }
        const table = collectMarkdownTable(lines, i);
        if (table) {
            closeList();
            html.push(table.html);
            i = table.nextIndex - 1;
            continue;
        }
        const h = line.match(/^(#{1,6})\s+(.+)$/);
        if (h) { closeList(); html.push('<h' + h[1].length + '>' + markdownInline(h[2]) + '</h' + h[1].length + '>'); continue; }
        const quote = line.match(/^>\s?(.*)$/);
        if (quote) { closeList(); html.push('<blockquote>' + markdownInline(quote[1]) + '</blockquote>'); continue; }
        const ul = line.match(/^\s*[-*+]\s+(.+)$/);
        if (ul) { if (list !== 'ul') { closeList(); list = 'ul'; html.push('<ul>'); } html.push('<li>' + markdownInline(ul[1]) + '</li>'); continue; }
        const ol = line.match(/^\s*\d+\.\s+(.+)$/);
        if (ol) { if (list !== 'ol') { closeList(); list = 'ol'; html.push('<ol>'); } html.push('<li>' + markdownInline(ol[1]) + '</li>'); continue; }
        if (/^\s*(-{3,}|\*{3,}|_{3,})\s*$/.test(line)) { closeList(); html.push('<hr>'); continue; }
        closeList();
        html.push('<p>' + markdownInline(line) + '</p>');
    }
    closeList();
    if (inCode) html.push('<pre><code>' + esc(code.join('\n')) + '</code></pre>');
    return html.join('');
}

function collectMarkdownTable(lines, start) {
    const header = splitMarkdownTableRow(lines[start]);
    if (!header.length) return null;
    const separator = splitMarkdownTableRow(lines[start + 1]);
    if (separator.length !== header.length || !separator.every(cell => /^:?-{3,}:?$/.test(cell))) return null;
    const alignment = separator.map(cell => cell.endsWith(':') ? (cell.startsWith(':') ? 'center' : 'right') : cell.startsWith(':') ? 'left' : '');
    const rows = [];
    let width = header.length;
    let index = start + 2;
    while (index < lines.length) {
        const row = splitMarkdownTableRow(lines[index]);
        if (!row.length) break;
        width = Math.max(width, row.length);
        rows.push(row);
        index++;
    }
    const renderRow = (row, tag) => '<tr>' + Array.from({ length:width }, (_, column) => {
        const style = alignment[column] ? ' style="text-align:' + alignment[column] + '"' : '';
        const scope = tag === 'th' ? ' scope="col"' : '';
        return '<' + tag + scope + style + '>' + (markdownInline(row[column] || '') || '<br>') + '</' + tag + '>';
    }).join('') + '</tr>';
    return {
        html:'<table><thead>' + renderRow(header, 'th') + '</thead><tbody>' + rows.map(row => renderRow(row, 'td')).join('') + '</tbody></table>',
        nextIndex:index
    };
}

function splitMarkdownTableRow(line) {
    const text = String(line || '').trim();
    if (!text.includes('|')) return [];
    const cells = [];
    let hasSeparator = text.startsWith('|'), cell = '', endedAtSeparator = false;
    for (let index = hasSeparator ? 1 : 0; index < text.length; index++) {
        const ch = text[index];
        endedAtSeparator = false;
        if (ch === '\\' && (text[index + 1] === '|' || text[index + 1] === '\\')) {
            cell += text[++index];
        } else if (ch === '|') {
            cells.push(cell.trim());
            cell = '';
            hasSeparator = endedAtSeparator = true;
        } else {
            cell += ch;
        }
    }
    if (!endedAtSeparator) cells.push(cell.trim());
    return hasSeparator ? cells : [];
}

function normalizeMarkdownUrl(value) {
    const raw = String(value || '').trim();
    if (!raw || raw.length > 4096) return '';
    for (const ch of raw) {
        const code = ch.charCodeAt(0);
        if (code < 0x20 || code === 0x7f) return '';
    }
    return raw;
}

function safeCellAlignment(value) {
    const match = String(value || '').match(/(?:^|;)\s*text-align\s*:\s*(left|right|center)\b/i);
    return match ? match[1].toLowerCase() : '';
}

function safeLinkUrl(value) {
    const raw = normalizeMarkdownUrl(value);
    if (!raw) return '';
    const match = raw.match(/^([a-z][a-z0-9+.-]*):/i);
    if (!match) return '';
    const protocol = match[1].toLowerCase();
    return protocol === 'http' || protocol === 'https' || protocol === 'mailto' ? raw : '';
}

function safeImageUrl(value) {
    const raw = normalizeMarkdownUrl(value);
    if (!raw) return '';
    if (raw.startsWith('organessonium-image://v1/') || raw.startsWith('organessonium-drive-image://')) return raw;
    const match = raw.match(/^([a-z][a-z0-9+.-]*):/i);
    if (!match) return '';
    const protocol = match[1].toLowerCase();
    return protocol === 'http' || protocol === 'https' ? raw : '';
}

function safeExternalUrl(value) {
    const raw = safeLinkUrl(value);
    if (!raw) return '';
    if (/^https?:\/\//i.test(raw)) {
        try {
            const parsed = new URL(raw);
            if ((parsed.protocol === 'http:' || parsed.protocol === 'https:') && parsed.hostname) return parsed.href;
        } catch (_) {
            return '';
        }
        return '';
    }
    return /^mailto:/i.test(raw) ? raw : '';
}

function markdownInline(text) {
    // Keep inline markup from interpreting punctuation inside URLs and attributes.
    const fragments = [];
    const protect = html => {
        fragments.push(html);
        return '\0' + (fragments.length - 1) + '\0';
    };
    const renderText = value => markdownEmphasis(esc(value)).replace(/\0(\d+)\0/g, (_, index) => fragments[index]);
    const unescapeLabel = value => value.replace(/\\([\\\]])/g, '$1');
    const plain = text.replace(/\0/g, '\uFFFD').replace(/`([^`]+)`|!\[((?:\\.|[^\\\]])*)\]\(([^)\s]+)\)/g,
        (_, code, alt, url) => protect(code !== undefined ? '<code>' + esc(code) + '</code>' : markdownImageHtml(url, unescapeLabel(alt))));
    return renderText(plain.replace(/\[((?:\\.|[^\\\]])+)\]\(([^)\s]+)\)/g, (_, label, url) => {
        const safe = safeLinkUrl(url);
        return safe
            ? protect('<a href="' + esc(safe) + '" rel="noopener noreferrer">' + renderText(unescapeLabel(label)) + '</a>')
            : renderText(unescapeLabel(label));
    }));
}

function markdownEmphasis(text) {
    return text.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>').replace(/__([^_]+)__/g, '<strong>$1</strong>')
        .replace(/\*([^*]+)\*/g, '<em>$1</em>').replace(/_([^_]+)_/g, '<em>$1</em>');
}

function markdownImageHtml(url, alt) {
    const safe = safeImageUrl(url);
    if (!safe) return esc(alt);
    const internal = safe.startsWith('organessonium-image://v1/') || safe.startsWith('organessonium-drive-image://');
    const source = internal ? 'data-organessonium-image' : 'src';
    return '<img ' + source + '="' + esc(safe) + '" alt="' + esc(alt) + '"' +
        (internal ? '' : ' referrerpolicy="no-referrer" loading="lazy"') + '>';
}

function setupMomentumScroll(el, options = {}) {
    el._stopMomentumScroll = () => {};
}

function marqueeSurfaceBounds() {
    const main = $('main-area');
    const mainRect = main.getBoundingClientRect();
    const headerRect = main.querySelector('.content-header')?.getBoundingClientRect();
    return {
        mainRect,
        left:mainRect.left,
        right:mainRect.right,
        top:Math.max(mainRect.top, headerRect?.bottom || mainRect.top),
        bottom:mainRect.bottom
    };
}

function setupMarqueeSelection() {
    const main = $('main-area');
    main.addEventListener('pointerdown', e => {
        if (e.button !== 0 || !e.isPrimary || e.pointerType === 'touch') return;
        if (previewOverlay && !previewOverlay.classList.contains('hidden')) return;
        if (e.target.closest('.file-card,.file-row,button,input,select,.modal-overlay,.settings-panel,.preview-overlay,.ctx-menu')) return;
        const surface = marqueeSurfaceBounds();
        if (e.clientX < surface.left || e.clientX > surface.right || e.clientY < surface.top || e.clientY > surface.bottom) return;
        stopMarqueeSelection();
        hideCtx();
        if (!e.ctrlKey && !e.metaKey && !e.shiftKey) clearSelection();
        const mainRect = surface.mainRect;
        marqueeState = {
            pointerId:e.pointerId,
            startClientX:e.clientX,
            startClientY:e.clientY,
            lastClientX:e.clientX,
            lastClientY:e.clientY,
            startX:e.clientX - mainRect.left + main.scrollLeft,
            startY:e.clientY - mainRect.top + main.scrollTop,
            additive:e.ctrlKey || e.metaKey || e.shiftKey,
            base:new Set(selectedKeys),
            active:false,
            frame:0,
            items:null
        };
        if (e.isTrusted) main.setPointerCapture(e.pointerId);
        e.preventDefault();
    });
    window.addEventListener('pointermove', onMarqueeMove, true);
    window.addEventListener('pointerup', e => {
        if (marqueeState?.pointerId !== e.pointerId) return;
        if (marqueeState.active) updateMarqueeFrame(marqueeState, false);
        stopMarqueeSelection();
    }, true);
    for (const eventName of ['pointercancel','lostpointercapture']) {
        main.addEventListener(eventName, e => {
            if (marqueeState?.pointerId === e.pointerId) stopMarqueeSelection();
        });
    }
    window.addEventListener('blur', stopWorkspacePointerGestures);
    document.addEventListener('visibilitychange', () => {
        if (document.hidden) stopWorkspacePointerGestures();
    });
    main.addEventListener('scroll', scheduleMarqueeFrame, { passive:true });
    const resize = new ResizeObserver(invalidateMarqueeGeometry);
    for (const element of [main, filesGrid, filesList]) resize.observe(element);
}

function onMarqueeMove(e) {
    const st = marqueeState;
    if (st?.pointerId !== e.pointerId) return;
    if (!(e.buttons & 1)) { stopMarqueeSelection(); return; }
    st.lastClientX = e.clientX;
    st.lastClientY = e.clientY;
    const moved = Math.abs(e.clientX - st.startClientX) + Math.abs(e.clientY - st.startClientY);
    if (!st.active && moved < 5) return;
    if (!st.active) {
        st.active = true;
        marqueeEl = document.createElement('div');
        marqueeEl.className = 'selection-rect';
        document.body.appendChild(marqueeEl);
    }
    scheduleMarqueeFrame();
    e.preventDefault();
}

function stopMarqueeSelection() {
    const st = marqueeState;
    if (!st) return;
    marqueeState = null;
    if (st.frame) cancelAnimationFrame(st.frame);
    marqueeEl?.remove();
    marqueeEl = null;
    const main = $('main-area');
    if (main.hasPointerCapture(st.pointerId)) main.releasePointerCapture(st.pointerId);
}

function stopWorkspacePointerGestures() {
    stopMarqueeSelection();
    if (itemDragState) cleanupInternalItemDrag();
}

function invalidateMarqueeGeometry() {
    if (marqueeState) marqueeState.items = null;
    scheduleMarqueeFrame();
}

function scheduleMarqueeFrame() {
    const st = marqueeState;
    if (!st?.active || st.frame) return;
    st.frame = requestAnimationFrame(() => {
        st.frame = 0;
        if (marqueeState === st) updateMarqueeFrame(st, true);
    });
}

function updateMarqueeFrame(st, scroll) {
    const main = $('main-area');
    const surface = marqueeSurfaceBounds();
    const mainRect = surface.mainRect;
    const previousScroll = main.scrollTop;
    const pointerY = Math.max(surface.top, Math.min(surface.bottom, st.lastClientY));
    const edge = 78;
    if (scroll) {
        if (pointerY < surface.top + edge) main.scrollTop -= Math.ceil((surface.top + edge - pointerY) / 3);
        else if (pointerY > surface.bottom - edge) main.scrollTop += Math.ceil((pointerY - surface.bottom + edge) / 3);
    }
    const offsetX = main.scrollLeft - mainRect.left;
    const offsetY = main.scrollTop - mainRect.top;
    const contentX = Math.max(surface.left, Math.min(surface.right, st.lastClientX)) + offsetX;
    const contentY = pointerY + offsetY;
    const rect = {
        left:Math.min(st.startX, contentX),
        top:Math.min(st.startY, contentY),
        right:Math.max(st.startX, contentX),
        bottom:Math.max(st.startY, contentY)
    };

    st.items ??= Array.from(main.querySelectorAll('.file-card[data-key],.file-row[data-key]'), el => {
        const bounds = el.getBoundingClientRect();
        return { key:el.dataset.key, left:bounds.left + offsetX, right:bounds.right + offsetX,
            top:bounds.top + offsetY, bottom:bounds.bottom + offsetY };
    });
    const next = new Set(st.additive ? st.base : []);
    for (const item of st.items) {
        if (item.right >= rect.left && item.left <= rect.right && item.bottom >= rect.top && item.top <= rect.bottom)
            next.add(item.key);
    }
    const left = Math.max(surface.left, Math.min(surface.right, rect.left - offsetX));
    const top = Math.max(surface.top, Math.min(surface.bottom, rect.top - offsetY));
    const right = Math.max(left, Math.min(surface.right, rect.right - offsetX));
    const bottom = Math.max(top, Math.min(surface.bottom, rect.bottom - offsetY));
    Object.assign(marqueeEl.style, { left:left + 'px', top:top + 'px', width:(right - left) + 'px', height:(bottom - top) + 'px' });
    if (selectedKeys.size !== next.size || [...next].some(key => !selectedKeys.has(key))) {
        selectedKeys = next;
        updateSelectionUI();
    }
    if (main.scrollTop !== previousScroll) scheduleMarqueeFrame();
}

function setupRootDropTarget() {
    const roots = [document.querySelector('.topbar-brand'), pathCrumbs, $('main-area')].filter(Boolean);
    roots.forEach(el => {
        el.addEventListener('dragover', e => {
            if (!dragMoveKeys.length || currentPath === '/') return;
            if (el.id === 'main-area' && e.target.closest('.file-card,.file-row,.preview-overlay,.modal-overlay,.settings-panel')) return;
            e.preventDefault();
            el.classList.add('root-drop-target');
        });
        el.addEventListener('dragleave', () => el.classList.remove('root-drop-target'));
        el.addEventListener('drop', e => {
            if (!dragMoveKeys.length || currentPath === '/') return;
            if (el.id === 'main-area' && e.target.closest('.file-card,.file-row,.preview-overlay,.modal-overlay,.settings-panel')) return;
            e.preventDefault();
            el.classList.remove('root-drop-target');
            moveIdsToPath(dragMoveKeys, '/');
        });
    });
}

function bindInternalItemDrag(el, app) {
    if (!el) return;
    el.draggable = false;
    el.addEventListener('dragstart', e => e.preventDefault());
    el.querySelectorAll('img').forEach(img => { img.draggable = false; });
    el.addEventListener('mousedown', e => beginInternalItemDrag(e, app, el));
}

function beginInternalItemDrag(e, app, sourceEl) {
    if (e.button !== 0 || !app || !app.metadataMessageId) return;
    if (isTrashApp(app)) return;
    if (e.target.closest('button,input,select,textarea,.btn-more,.btn-row-action')) return;
    if (previewOverlay && !previewOverlay.classList.contains('hidden')) return;
    hideCtx();
    itemDragState = {
        app,
        sourceEl,
        startX:e.clientX,
        startY:e.clientY,
        x:e.clientX,
        y:e.clientY,
        active:false,
        ids:[],
        ghost:null,
        targetPath:null,
        targetEl:null,
        autoScroll:0,
        autoScrollFrame:0
    };
    document.addEventListener('mousemove', onInternalItemDragMove, true);
    document.addEventListener('mouseup', onInternalItemDragUp, true);
}

function onInternalItemDragMove(e) {
    const st = itemDragState;
    if (!st) return;
    if (e.isTrusted && !(e.buttons & 1)) { cleanupInternalItemDrag(); return; }
    st.x = e.clientX;
    st.y = e.clientY;
    const moved = Math.abs(st.x - st.startX) + Math.abs(st.y - st.startY);
    if (!st.active && moved < 7) return;
    if (!st.active) activateInternalItemDrag(st);
    if (!st.active) return;
    updateInternalDragGhost(st);
    updateInternalDropTarget(st);
    updateInternalAutoScroll(st);
    e.preventDefault();
    e.stopPropagation();
}

function activateInternalItemDrag(st) {
    const key = itemKey(st.app);
    if (!selectedKeys.has(key)) {
        selectedKeys.clear();
        selectedKeys.add(key);
        updateSelectionUI();
    }
    const items = getSelectedApps();
    st.ids = items.map(a => a.metadataMessageId).filter(Boolean);
    if (!st.ids.length) return;
    dragMoveKeys = [...st.ids];
    st.active = true;
    document.body.classList.add('dragging-items');
    document.querySelectorAll('[data-key]').forEach(el => {
        if (selectedKeys.has(el.dataset.key)) el.classList.add('dragging-source');
    });
    st.ghost = makeDragGhost(items);
    st.ghost.classList.add('live-drag-ghost');
    document.body.appendChild(st.ghost);
    updateInternalDragGhost(st);
}

function updateInternalDragGhost(st) {
    if (!st.ghost) return;
    st.ghost.style.left = st.x + 'px';
    st.ghost.style.top = st.y + 'px';
}

function updateInternalDropTarget(st) {
    const target = findInternalDropTarget(st.x, st.y, st.ids);
    if (st.targetEl && (!target || target.el !== st.targetEl)) {
        st.targetEl.classList.remove('drop-target', 'root-drop-target');
    }
    st.targetPath = target ? target.path : null;
    st.targetEl = target ? target.el : null;
    if (target) target.el.classList.add(target.root ? 'root-drop-target' : 'drop-target');
}

function findInternalDropTarget(x, y, ids) {
    const el = document.elementFromPoint(x, y);
    if (!el) return null;
    const folderEl = el.closest('[data-drop-path]');
    if (folderEl && !folderEl.classList.contains('dragging-source')) {
        const path = folderEl.dataset.dropPath || '/';
        if (canMoveIdsToPath(ids, path)) return { path, el:folderEl, root:false };
    }
    if (currentPath !== '/') {
        const rootEl = el.closest('.topbar-brand,.path-crumbs,#main-area');
        const overItem = el.closest('.file-card,.file-row,.preview-overlay,.modal-overlay,.settings-panel,.ctx-menu');
        if (rootEl && !(rootEl.id === 'main-area' && overItem) && canMoveIdsToPath(ids, '/')) {
            return { path:'/', el:rootEl, root:true };
        }
    }
    return null;
}

function updateInternalAutoScroll(st) {
    const main = $('main-area');
    const rect = main.getBoundingClientRect();
    const margin = 74;
    let speed = 0;
    if (st.y < rect.top + margin) speed = -Math.ceil((rect.top + margin - st.y) / 3);
    else if (st.y > rect.bottom - margin) speed = Math.ceil((st.y - (rect.bottom - margin)) / 3);
    st.autoScroll = Math.max(-30, Math.min(30, speed));
    if (st.autoScroll && !st.autoScrollFrame) st.autoScrollFrame = requestAnimationFrame(stepInternalAutoScroll);
}

function stepInternalAutoScroll() {
    const st = itemDragState;
    if (!st || !st.active || !st.autoScroll) {
        if (st) st.autoScrollFrame = 0;
        return;
    }
    const main = $('main-area');
    const previous = main.scrollTop;
    main.scrollTop += st.autoScroll;
    st.autoScrollFrame = main.scrollTop === previous ? 0 : requestAnimationFrame(stepInternalAutoScroll);
}

function onInternalItemDragUp(e) {
    const st = itemDragState;
    if (!st) return;
    const wasActive = st.active;
    const ids = [...(st.ids || [])];
    const targetPath = st.targetPath;
    cleanupInternalItemDrag();
    if (!wasActive) return;
    dragSuppressClickUntil = Date.now() + 260;
    e.preventDefault();
    e.stopPropagation();
    if (targetPath) moveIdsToPath(ids, targetPath);
}

function cleanupInternalItemDrag() {
    const st = itemDragState;
    document.removeEventListener('mousemove', onInternalItemDragMove, true);
    document.removeEventListener('mouseup', onInternalItemDragUp, true);
    if (st) {
        if (st.autoScrollFrame) cancelAnimationFrame(st.autoScrollFrame);
        if (st.ghost) st.ghost.remove();
        if (st.targetEl) st.targetEl.classList.remove('drop-target', 'root-drop-target');
    }
    itemDragState = null;
    clearDragState();
}

function canMoveIdsToPath(ids, path) {
    if (!ids || !ids.length || !path) return false;
    return ids.some(id => {
        const app = allApps.find(a => a.metadataMessageId === id);
        if (!app) return false;
        const current = app.path || '/';
        if (current === path) return false;
        if (app.type === 'folder') {
            const source = (current === '/' ? '/' : current + '/') + app.name;
            if (path === source || path.startsWith(source + '/')) return false;
        }
        return true;
    });
}

function shouldSuppressItemClick(e) {
    if (Date.now() >= dragSuppressClickUntil) return false;
    e.preventDefault();
    e.stopPropagation();
    return true;
}

const PREVIEWABLE = new Set(['jpg','jpeg','png','gif','bmp','webp','tiff','tif','svg',
    'mp4','mkv','avi','mov','webm','mp3','flac','wav','ogg','aac','m4a','pdf',
    'odt','ods','odp','rtf',
    'txt','md','json','xml','yaml','yml','log','csv','js','ts','java','py',
    'html','css','sh','bat','ini','cfg','c','cpp','cs','go','rs','rb']);
function canPreview(name) { return !!name; }

function loadPreviewApp(app, showLoading) {
    if (ctxMode === 'preview') hideCtx();
    window.bridge.setPreviewVisible?.(true);
    stopVideoPlayback();
    pendingVideoQualitySwitch = null;
    pendingVideoMemoryRecovery = null;
    const previous = previewAppRef;
    if (previous && fileRequestId(previous) !== fileRequestId(app)) window.bridge.closePreview(fileRequestId(previous));
    previewAppRef = app;
    $('preview-filename').textContent = app.name;
    $('preview-filesize').textContent = fmtSize(app.sizeBytes);
    updatePreviewNav();
    if (showLoading || fileType(app.name) === 'video') window._onPreviewLoading();
    window.bridge.requestPreview(fileRequestId(app), app.name);
}

function openPreview(app, searchItems = null) {
    if (!settings.previewEnabled) return;
    if (isMarkdownFile(app.name)) { openMarkdownEditor(app); return; }
    previewFiles  = sorted(searchItems ?? (activeLibraryView === 'favorites'
        ? specialItems.filter(item => item.type !== 'folder')
        : filesAt(appsForActiveView(), currentPath))).filter(a => canPreview(a.name));
    previewIndex  = previewFiles.findIndex(a => fileRequestId(a) === fileRequestId(app));
    if (previewIndex < 0) previewIndex = 0;
    previewOverlay.classList.remove('hidden');
    stopWorkspacePointerGestures();
    syncWorkspaceFileInput();
    scheduleNativeTitleBarDragRegion(0);
    loadPreviewApp(app, false);
}

function isMarkdownFile(name) {
    const ext = String(name || '').split('.').pop().toLowerCase();
    return ext === 'md' || ext === 'markdown';
}

function closePreview() {
    if (ctxMode === 'preview') hideCtx();
    window.bridge.setPreviewVisible?.(false);
    stopVideoPlayback();
    disposeActiveImage();
    resetPdfPreviewState();
    pendingVideoQualitySwitch = null;
    pendingVideoMemoryRecovery = null;
    autoPlayNextVideoId = null;
    previewOverlay.classList.add('hidden');
    syncWorkspaceFileInput();
    clearTimeout(previewDownloadNoticeTimer);
    previewDownloadNotice.classList.add('hidden');
    if (previewDownloadNotice.parentElement !== previewOverlay) previewOverlay.appendChild(previewDownloadNotice);
    scheduleNativeTitleBarDragRegion(0);
    $('preview-body').innerHTML = `<div class="preview-load-state">
        <div class="preview-progress-ring" role="progressbar" aria-valuemin="0" aria-valuemax="100" aria-valuenow="0"></div>
    </div>`;
    if (previewAppRef) { window.bridge.closePreview(fileRequestId(previewAppRef)); previewAppRef = null; }
}
window._closePreviewFromHost = closePreview;

function previewPrev() {
    if (previewIndex <= 0) return; previewIndex--;
    loadPreviewApp(previewFiles[previewIndex], true);
}
function previewNext() {
    if (previewIndex >= previewFiles.length-1) return; previewIndex++;
    loadPreviewApp(previewFiles[previewIndex], true);
}
function updatePreviewNav() {
    $('preview-prev').disabled = previewIndex <= 0;
    $('preview-next').disabled = previewIndex >= previewFiles.length - 1;
    $('preview-position').textContent = previewFiles.length > 1 ? (previewIndex+1)+'/'+previewFiles.length : '';
}

// ─── Modal de mover ───────────────────────────────────────────────────────────
function openMoveModal(app) {
    moveTarget = Array.isArray(app) ? app : [app];
    moveSelectedPath = '/';
    buildMoveTree();
    moveOverlay.classList.remove('hidden');
}
function closeMoveModal() { moveOverlay.classList.add('hidden'); moveTarget = null; }
function confirmMove() {
    if (!moveTarget) return;
    const ids = moveTarget.map(a => a && a.metadataMessageId).filter(Boolean);
    moveIdsToPath(ids, moveSelectedPath);
    closeMoveModal();
}

function buildMoveTree() {
    moveTree.innerHTML = '';
    // Raiz
    const root = makeMoveItem('/', 'root', 0);
    moveTree.appendChild(root);
    // Pastas explícitas e derivadas
    const folders = getAllFolderPaths();
    folders.forEach(fp => {
        const depth = fp.split('/').filter(Boolean).length;
        const label = fp.split('/').filter(Boolean).pop() || fp;
        moveTree.appendChild(makeMoveItem(fp, label, depth));
    });
}

function getAllFolderPaths() {
    const s = new Set();
    // Pastas explícitas
    allApps.filter(a => a.type==='folder' && !isTrashApp(a)).forEach(a => {
        const fp = (a.path==='/' ? '' : a.path) + '/' + a.name;
        s.add(fp.startsWith('//') ? fp.slice(1) : fp);
    });
    // Derivadas dos arquivos
    allApps.filter(a => a.type!=='folder' && a.path && a.path !== '/' && !isTrashApp(a)).forEach(a => {
        const segs = a.path.split('/').filter(Boolean);
        let built = '';
        segs.forEach(seg => { built += '/' + seg; s.add(built); });
    });
    return [...s].sort();
}

function makeMoveItem(path, label, depth) {
    const el = document.createElement('div');
    el.className = 'move-tree-item' + (path === moveSelectedPath ? ' selected' : '');
    el.style.paddingLeft = (14 + depth * 18) + 'px';
    el.innerHTML = icon('folder', 17, DEFAULT_FOLDER_COLOR) + '<span>' + esc(label) + '</span>';
    el.addEventListener('click', () => {
        moveSelectedPath = path;
        moveTree.querySelectorAll('.move-tree-item').forEach(i => i.classList.remove('selected'));
        el.classList.add('selected');
    });
    return el;
}

// ─── Navegação ────────────────────────────────────────────────────────────────
function navigate(path, addHistory = true, folderId = '') {
    flushUploadPublications();
    if (path !== currentPath) resetWorkspaceSelection();
    setActiveLibraryView(path === '/@trash' || path.startsWith('/@trash/') ? 'trash'
        : path === '/@synchronized' || path.startsWith('/@synchronized/') ? 'devices' : 'files');
    if (addHistory && path !== currentPath) { historyBack.push({ path:currentPath, folderIds:[...currentFolderIds] }); historyForward = []; }
    currentPath = path; LibrarySearch.clear();
    const cacheOnly = path === '/@trash' && trashLoaded;
    folderLoadingPath = cacheOnly ? '' : path;
    const folderIds = path === '/'
        ? []
        : [...allApps, ...specialItems, ...deviceItems]
            .filter(app => isFolderApp(app) && folderPathForApp(app) === path && app.folderId)
            .map(app => app.folderId);
    const explicitIds = Array.isArray(folderId) ? folderId : folderId ? [folderId] : [];
    currentFolderIds = path === '/' ? ['root'] : path === '/@trash' ? ['trash'] : explicitIds.length ? explicitIds : folderIds;
    window.bridge.setCurrentPath(path, JSON.stringify(currentFolderIds), cacheOnly);
    updateNavButtons(); render(); requestVisibleThumbnails();
}

function refreshCurrentFolder() {
    refreshServerIndex(false);
}
function refreshServerIndex(rebuildSerials) {
    setStatus(t('serialReadRemote'), true);
    folderFileCounts.clear();
    requestedFolderStatistics.clear();
    if (window.bridge && typeof window.bridge.refreshServerIndex === 'function') {
        window.bridge.refreshServerIndex(Boolean(rebuildSerials));
        return;
    }
    if (window.bridge && typeof window.bridge.refreshCurrentFolder === 'function') window.bridge.refreshCurrentFolder();
    else window.bridge.loadApps();
}
function goBack() {
    if (isSettingsOpen()) { closeSettings(); return; }
    if (!historyBack.length) return;
    historyForward.push({ path:currentPath, folderIds:[...currentFolderIds] });
    const previous = historyBack.pop(); navigate(previous.path, false, previous.folderIds);
}
function goForward() {
    if (!historyForward.length) return;
    historyBack.push({ path:currentPath, folderIds:[...currentFolderIds] });
    const next = historyForward.pop(); navigate(next.path, false, next.folderIds);
}
function updateNavButtons() { btnBack.disabled = !isSettingsOpen() && !historyBack.length; btnForward.disabled = isSettingsOpen() || !historyForward.length; }

// ─── Modais simples ───────────────────────────────────────────────────────────
function openFolderModal()  { folderInput.value=''; folderOverlay.classList.remove('hidden'); setTimeout(()=>folderInput.focus(),50); }
function closeFolderModal() { folderOverlay.classList.add('hidden'); }
function confirmFolder()    { const n=folderInput.value.trim(); if(!n) return; setStatus(t('creatingFolder'), true); window.bridge.createFolder(n); closeFolderModal(); }

function toggleSidebarNewMenu() {
    const menu = $('sidebar-new-menu');
    if (!menu.classList.contains('hidden')) {
        closeSidebarNewMenu();
        return;
    }
    const button = $('btn-sidebar-new');
    const rect = button.getBoundingClientRect();
    const menuWidth = 224;
    const left = Math.max(8, Math.min(rect.left, window.innerWidth - menuWidth - 8));
    typeFilterMenu.classList.add('hidden');
    dateFilterMenu.classList.add('hidden');
    sortMenu.classList.add('hidden');
    hideCtx();
    menu.classList.remove('hidden');
    menu.style.left = left + 'px';
    menu.style.top = Math.min(rect.bottom + 8, window.innerHeight - menu.offsetHeight - 8) + 'px';
    button.setAttribute('aria-expanded', 'true');
    requestAnimationFrame(() => $('sidebar-new-folder').focus());
}

function closeSidebarNewMenu() {
    const menu = $('sidebar-new-menu');
    if (!menu) return;
    menu.classList.add('hidden');
    $('btn-sidebar-new')?.setAttribute('aria-expanded', 'false');
}

function createMarkdownDocument() {
    closePreview();
    setupWorkspaceTabs();
    showWorkspaceTabs();

    const baseName = t('newMarkdownDefault');
    const dot = baseName.lastIndexOf('.');
    const stem = dot > 0 ? baseName.slice(0, dot) : baseName;
    const extension = dot > 0 ? baseName.slice(dot) : '.md';
    const names = new Set(filesAt(allApps, currentPath).map(app => String(app.name || '').toLowerCase()));
    let name = baseName;
    for (let suffix = 2; names.has(name.toLowerCase()); suffix++) name = stem + ' (' + suffix + ')' + extension;

    const id = 'md-new-' + Date.now().toString(36);
    const app = { type:'file', name, path:currentPath, threadId:'', metadataMessageId:'' };
    const tab = document.createElement('button');
    tab.className = 'workspace-tab';
    tab.dataset.tabId = id;
    tab.innerHTML = `${icon('description',16)}<span data-tab-label>${esc(truncate(name, 24))}</span>
        <span class="tab-close" data-close-tab="${esc(id)}">${icon('close',14)}</span>`;
    workspaceTabs.appendChild(tab);

    const panel = document.createElement('section');
    panel.className = 'markdown-editor-tab';
    panel.dataset.tabId = id;
    editorArea.appendChild(panel);
    const entry = {
        id, app, tab, panel,
        editor:null, rawEditor:null, saveState:null, rawToggle:null, zoomLabel:null,
        toolbarWrapCleanup:null,
        rawMode:false, zoom:1,
        lastSavedMarkdown:null, savingMarkdown:null, saveTimer:0
    };
    markdownTabs.set(id, entry);
    panel.appendChild(createMarkdownEditor('', entry, name));
    activateWorkspaceTab(id);
    saveMarkdownNow(entry);
    requestAnimationFrame(() => entry.editor?.focus());
}

function normalizeHexColor(value) {
    const raw = String(value || '').trim().replace(/^#/, '');
    return /^[0-9a-f]{6}$/i.test(raw) ? '#' + raw.toUpperCase() : '';
}

function hexToRgb(value) {
    const hex = normalizeHexColor(value) || DEFAULT_FOLDER_COLOR;
    return { r:parseInt(hex.slice(1, 3), 16), g:parseInt(hex.slice(3, 5), 16), b:parseInt(hex.slice(5, 7), 16) };
}

function rgbToHex(r, g, b) {
    const channel = value => Math.max(0, Math.min(255, Number(value) || 0)).toString(16).padStart(2, '0');
    return ('#' + channel(r) + channel(g) + channel(b)).toUpperCase();
}

function syncCustomFolderColor(value, source) {
    let hex = '';
    if (source === 'rgb') {
        hex = rgbToHex($('folder-color-r').value, $('folder-color-g').value, $('folder-color-b').value);
    } else {
        hex = normalizeHexColor(value);
        $('folder-color-hex').classList.toggle('invalid', source === 'hex' && !hex);
        if (!hex) return;
    }
    const rgb = hexToRgb(hex);
    if (source !== 'hex') $('folder-color-hex').value = hex;
    if (source !== 'picker') $('folder-color-picker').value = hex;
    if (source !== 'rgb') {
        $('folder-color-r').value = rgb.r;
        $('folder-color-g').value = rgb.g;
        $('folder-color-b').value = rgb.b;
    }
}

function openCustomFolderColor(app) {
    if (!app || !app.metadataMessageId) return;
    customFolderColorTarget = app;
    const hex = normalizeHexColor(app.folderColor) || DEFAULT_FOLDER_COLOR;
    syncCustomFolderColor(hex, 'hex');
    $('folder-color-hex').value = hex;
    $('folder-color-hex').classList.remove('invalid');
    $('folder-color-overlay').classList.remove('hidden');
    setTimeout(() => $('folder-color-picker').focus(), 50);
}

function closeCustomFolderColor() {
    $('folder-color-overlay').classList.add('hidden');
    customFolderColorTarget = null;
}

function applyCustomFolderColor() {
    if (!customFolderColorTarget || !customFolderColorTarget.metadataMessageId) return;
    const hex = normalizeHexColor($('folder-color-hex').value);
    if (!hex) {
        $('folder-color-hex').classList.add('invalid');
        $('folder-color-hex').focus();
        return;
    }
    window.bridge.updateFolderColor(customFolderColorTarget.metadataMessageId, hex);
    closeCustomFolderColor();
}
function openRenameModal(app) {
    if (!app || !app.metadataMessageId) return;
    renameTarget = app;
    const input = $('rename-name-input');
    input.value = app.name || '';
    $('rename-overlay').classList.remove('hidden');
    setTimeout(() => {
        input.focus();
        const dot = input.value.lastIndexOf('.');
        if (dot > 0 && !isFolderApp(app)) input.setSelectionRange(0, dot);
        else input.select();
    }, 50);
}
function closeRenameModal() {
    $('rename-overlay').classList.add('hidden');
    renameTarget = null;
}
function confirmRename() {
    if (!renameTarget || !renameTarget.metadataMessageId) return;
    const name = $('rename-name-input').value.trim();
    if (!name || name === renameTarget.name) { closeRenameModal(); return; }
    setStatus(t('rename') + '...', true);
    window.bridge.renameItem(renameTarget.metadataMessageId, name);
    closeRenameModal();
}
window._onConfirmAppClose = background => {
    hideConfirm();
    askConfirm(t('closeAppTitle'), t(background ? 'closeAppBackground' : 'closeAppTransfers'),
        () => window.bridge.resolveAppClose(true), 'close', false, () => window.bridge.resolveAppClose(false));
};
function askConfirm(title, msg, onYes, confirmKey = 'delete', singleButton = false, onNo = null) {
    $('confirm-title').textContent=title; $('confirm-message').textContent=msg;
    $('confirm-ok').textContent=t(confirmKey);
    $('confirm-cancel').classList.toggle('hidden', singleButton);
    confirmCancelCb=onNo; confirmCb=()=>{confirmCancelCb=null;onYes?.();}; confirmOverlay.classList.remove('hidden'); setTimeout(()=>$('confirm-ok').focus(),50);
}
function hideConfirm() {
    const cancel=confirmCancelCb; confirmCancelCb=null;
    confirmOverlay.classList.add('hidden'); confirmCb=null; cancel?.();
    setTimeout(showNextNonfatalError, 0);
}

function openRecoveryPasswordDialog(mode, requestId = '') {
    recoveryPasswordMode = mode;
    recoveryPasswordRequestId = requestId;
    const overlay = $('recovery-password-overlay');
    if (!overlay) return;
    $('recovery-password-title').textContent = t(mode === 'export' ? 'recoveryPasswordExportTitle' : 'recoveryPasswordImportTitle');
    $('recovery-password-message').textContent = t(mode === 'export' ? 'recoveryPasswordExportMessage' : 'recoveryPasswordImportMessage');
    $('recovery-password-label').textContent = t('recoveryPasswordLabel');
    $('recovery-password-confirm-label').textContent = t('recoveryPasswordConfirmLabel');
    $('recovery-password-error').textContent = '';
    $('recovery-password-input').value = '';
    $('recovery-password-confirm').value = '';
    $('recovery-password-confirm-row').classList.toggle('hidden', mode !== 'export');
    overlay.classList.remove('hidden');
    setTimeout(() => $('recovery-password-input').focus(), 50);
}

function closeRecoveryPasswordDialog(cancelled = true) {
    const requestId = recoveryPasswordRequestId;
    const mode = recoveryPasswordMode;
    recoveryPasswordMode = '';
    recoveryPasswordRequestId = '';
    const overlay = $('recovery-password-overlay');
    if (overlay) overlay.classList.add('hidden');
    $('recovery-password-input').value = '';
    $('recovery-password-confirm').value = '';
    $('recovery-password-error').textContent = '';
    if (cancelled && mode === 'import' && requestId && window.bridge && window.bridge.provideRecoveryPassword) {
        window.bridge.provideRecoveryPassword(requestId, null);
    }
}

function confirmRecoveryPasswordDialog() {
    const password = $('recovery-password-input').value;
    const error = $('recovery-password-error');
    if (!password) {
        error.textContent = t('recoveryPasswordRequired');
        $('recovery-password-input').focus();
        return;
    }
    if (recoveryPasswordMode === 'export') {
        if (password.length < 8) {
            error.textContent = t('recoveryPasswordTooShort');
            $('recovery-password-input').focus();
            return;
        }
        if (password !== $('recovery-password-confirm').value) {
            error.textContent = t('recoveryPasswordMismatch');
            $('recovery-password-confirm').focus();
            return;
        }
        closeRecoveryPasswordDialog(false);
        window.bridge.exportCustomEncryptionKey(password);
        return;
    }
    if (recoveryPasswordMode === 'import') {
        const requestId = recoveryPasswordRequestId;
        closeRecoveryPasswordDialog(false);
        if (requestId) window.bridge.provideRecoveryPassword(requestId, password);
    }
}
function showNextNonfatalError() {
    if (!nonfatalMessages.length || !confirmOverlay.classList.contains('hidden')) return;
    askConfirm(t('errorPrefix').replace(/[:\s]+$/, ''), nonfatalMessages.shift(), () => {}, 'close', true);
}

function openUploadConflict(requestId, payload = {}) {
    if (!requestId || !uploadConflictOverlay) return;
    const path = uploadConflictDisplayPath(payload.path || '/');
    const existing = Number(payload.existingCount || 0);
    const batch = Number(payload.batchConflictCount || 0);
    uploadConflictState = { requestId };
    $('upload-conflict-title').textContent = t('uploadConflictTitle');
    $('upload-conflict-message').textContent = t('uploadConflictMessage', { name: payload.fileName || '', path });
    $('upload-conflict-detail').textContent = t('uploadConflictDetails', { existing, batch });
    $('upload-conflict-overwrite').textContent = t('uploadConflictOverwrite');
    $('upload-conflict-keep').textContent = t('uploadConflictKeepBoth');
    $('upload-conflict-skip').textContent = t(payload.singleFile ? 'uploadConflictCancel' : 'uploadConflictSkip');
    $('upload-conflict-apply-text').textContent = t('uploadConflictApplyAll');
    $('upload-conflict-apply').checked = false;
    $('upload-conflict-apply-wrap').classList.toggle('hidden', !payload.multipleConflicts);
    uploadConflictOverlay.classList.remove('hidden');
    setTimeout(() => $('upload-conflict-keep').focus(), 50);
}

function resolveUploadConflict(action) {
    if (!uploadConflictState) return;
    const requestId = uploadConflictState.requestId;
    const applyAll = !!$('upload-conflict-apply').checked;
    uploadConflictState = null;
    uploadConflictOverlay.classList.add('hidden');
    if (window.bridge && window.bridge.resolveUploadConflict) {
        window.bridge.resolveUploadConflict(requestId, action, applyAll);
    }
}

function uploadConflictDisplayPath(path) {
    const normalized = String(path || '/').trim();
    return !normalized || normalized === '/' ? 'root' : normalized;
}

function openEditorLinkDialog(entry) {
    const overlay = $('editor-link-overlay');
    if (!overlay || !entry) return;
    const selection = captureEditorInsertionState(entry, true);
    editorLinkState = { entry, selection };
    $('editor-link-text').value = selection.text || '';
    $('editor-link-url').value = '';
    overlay.classList.remove('hidden');
    setTimeout(() => (selection.text ? $('editor-link-url') : $('editor-link-text')).focus(), 50);
}

function closeEditorLinkDialog() {
    const overlay = $('editor-link-overlay');
    if (overlay) overlay.classList.add('hidden');
    editorLinkState = null;
}

function confirmEditorLinkDialog() {
    if (!editorLinkState) return;
    const url = $('editor-link-url').value.trim();
    const label = $('editor-link-text').value.trim() || editorLinkState.selection.text || url;
    if (!url || !label) return;
    const safe = safeLinkUrl(url);
    if (!safe) {
        setStatus(t('editorLinkInvalid'), false);
        $('editor-link-url').focus();
        return;
    }
    insertEditorLink(editorLinkState.entry, editorLinkState.selection, label, safe);
    closeEditorLinkDialog();
}

function openEditorImageDialog(entry) {
    const overlay = $('editor-image-overlay');
    if (!overlay || !entry) return;
    const selection = captureEditorInsertionState(entry, false);
    editorImageState = { entry, selection, tab:'local', driveThreadId:'' };
    $('editor-image-url').value = '';
    $('editor-image-alt').value = selection.text || '';
    $('editor-image-status').textContent = '';
    setEditorImageTab('local');
    renderEditorImageDriveList();
    overlay.classList.remove('hidden');
    setTimeout(() => $('editor-image-local-choose').focus(), 50);
}

function closeEditorImageDialog() {
    const overlay = $('editor-image-overlay');
    if (overlay) overlay.classList.add('hidden');
    editorImageState = null;
}

function setEditorImageTab(tab) {
    if (!editorImageState) return;
    editorImageState.tab = tab;
    document.querySelectorAll('[data-image-tab]').forEach(btn => btn.classList.toggle('active', btn.dataset.imageTab === tab));
    document.querySelectorAll('[data-image-pane]').forEach(pane => pane.classList.toggle('hidden', pane.dataset.imagePane !== tab));
    $('editor-image-confirm').classList.toggle('hidden', tab === 'local');
    if (tab === 'url') setTimeout(() => $('editor-image-url').focus(), 30);
}

function renderEditorImageDriveList() {
    const list = $('editor-image-drive-list');
    if (!list || !editorImageState) return;
    const images = allApps
        .filter(app => app && app.type !== 'folder' && fileType(app.name) === 'image' && app.threadId && (!app.sizeBytes || app.sizeBytes <= 10 * 1024 * 1024))
        .sort((a,b) => String(a.name || '').localeCompare(String(b.name || '')));
    list.innerHTML = '';
    if (!images.length) {
        list.innerHTML = '<div class="editor-image-empty">' + esc(t('editorNoImages')) + '</div>';
        return;
    }
    images.forEach(app => {
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'editor-image-drive-item';
        btn.dataset.threadId = fileRequestId(app);
        btn.innerHTML = icon('image', 18, TYPE_COLOR.image) + '<span><strong>' + esc(app.name || 'imagem') + '</strong><small>' + esc(app.path || '/') + ' · ' + esc(fmtSize(app.sizeBytes || 0)) + '</small></span>';
        btn.addEventListener('click', () => {
            editorImageState.driveThreadId = fileRequestId(app);
            $('editor-image-alt').value = $('editor-image-alt').value || (app.name || '').replace(/\.[^.]+$/, '');
            list.querySelectorAll('.editor-image-drive-item').forEach(item => item.classList.remove('selected'));
            btn.classList.add('selected');
        });
        list.appendChild(btn);
    });
}

function confirmEditorImageDialog() {
    if (!editorImageState) return;
    const tab = editorImageState.tab;
    if (tab === 'local') {
        chooseLocalMarkdownImage();
    } else if (tab === 'drive') {
        if (!editorImageState.driveThreadId) return;
        $('editor-image-status').textContent = t('loading');
        window.bridge.resolveMarkdownImage(editorImageState.entry.id, editorImageState.driveThreadId);
    } else {
        const url = $('editor-image-url').value.trim();
        if (!url) return;
        const safe = safeImageUrl(url);
        if (!safe) {
            $('editor-image-status').textContent = t('editorImageInvalid');
            $('editor-image-url').focus();
            return;
        }
        insertEditorImage(editorImageState.entry, editorImageState.selection, safe, $('editor-image-alt').value.trim());
        closeEditorImageDialog();
    }
}

function chooseLocalMarkdownImage() {
    if (!editorImageState) return;
    $('editor-image-status').textContent = t('editorUploadingImage');
    window.bridge.uploadMarkdownImage(editorImageState.entry.id, fileRequestId(editorImageState.entry.app));
}

function captureEditorInsertionState(entry, expandWord) {
    if (entry.rawMode && entry.rawEditor) {
        const textarea = entry.rawEditor;
        let start = textarea.selectionStart, end = textarea.selectionEnd;
        if (expandWord && start === end) {
            const expanded = expandTextareaWord(textarea.value, start);
            start = expanded.start; end = expanded.end;
            textarea.setSelectionRange(start, end);
        }
        return { raw:true, start, end, text:textarea.value.slice(start, end) };
    }

    const selection = window.getSelection();
    let range = null;
    if (selection && selection.rangeCount && entry.editor && entry.editor.contains(selection.anchorNode)) {
        range = selection.getRangeAt(0).cloneRange();
        if (expandWord && range.collapsed) range = expandContentEditableWord(range, entry.editor);
    }
    return { raw:false, range, text:range ? range.toString() : '' };
}

function expandTextareaWord(value, offset) {
    let start = offset, end = offset;
    while (start > 0 && /[^\s()[\]{}<>]/.test(value[start - 1])) start--;
    while (end < value.length && /[^\s()[\]{}<>]/.test(value[end])) end++;
    return { start, end };
}

function expandContentEditableWord(range, root) {
    const node = range.startContainer;
    if (!node || node.nodeType !== Node.TEXT_NODE || !root.contains(node)) return range;
    const value = node.nodeValue || '';
    const expanded = expandTextareaWord(value, range.startOffset);
    const next = range.cloneRange();
    next.setStart(node, expanded.start);
    next.setEnd(node, expanded.end);
    return next;
}

function restoreEditorInsertionState(entry, state) {
    if (!entry || !state) return;
    if (state.raw && entry.rawEditor) {
        entry.rawEditor.focus();
        entry.rawEditor.setSelectionRange(state.start, state.end);
    } else if (entry.editor && state.range) {
        entry.editor.focus();
        const selection = window.getSelection();
        selection.removeAllRanges();
        selection.addRange(state.range);
    } else if (entry.editor) {
        entry.editor.focus();
    }
}

function insertEditorLink(entry, state, label, url) {
    if (!entry) return;
    const safe = safeLinkUrl(url);
    if (!safe) return;
    url = safe;
    if (state.raw && entry.rawEditor) {
        const textarea = entry.rawEditor;
        const text = '[' + escapeMarkdownLabel(label) + '](' + escapeMarkdownUrl(url) + ')';
        replaceTextareaRange(textarea, state.start, state.end, text);
        textarea.dispatchEvent(new Event('input', { bubbles:true }));
        return;
    }
    restoreEditorInsertionState(entry, state);
    document.execCommand('insertHTML', false, '<a href="' + esc(url) + '">' + esc(label) + '</a>');
    normalizeEditorDom(entry.editor);
    refreshEditorToolbarState(entry);
    entry.editor.dispatchEvent(new Event('input', { bubbles:true }));
}

function insertEditorImage(entry, state, url, alt) {
    if (!entry) return;
    const safe = safeImageUrl(url);
    if (!safe) return;
    url = safe;
    const safeAlt = alt || '';
    if (state.raw && entry.rawEditor) {
        const text = '![' + escapeMarkdownLabel(safeAlt) + '](' + escapeMarkdownUrl(url) + ')';
        replaceTextareaRange(entry.rawEditor, state.start, state.end, text);
        entry.rawEditor.dispatchEvent(new Event('input', { bubbles:true }));
        return;
    }
    restoreEditorInsertionState(entry, state);
    document.execCommand('insertHTML', false, markdownImageHtml(url, safeAlt));
    normalizeEditorDom(entry.editor);
    prepareEditorMedia(entry);
    refreshEditorToolbarState(entry);
    entry.editor.dispatchEvent(new Event('input', { bubbles:true }));
}

function openEditorTableDialog(entry) {
    editorTableState = { entry, selection:captureEditorInsertionState(entry, false) };
    $('editor-table-rows').value = '3';
    $('editor-table-columns').value = '3';
    $('editor-table-overlay').classList.remove('hidden');
    $('editor-table-rows').select();
}

function closeEditorTableDialog() {
    $('editor-table-overlay').classList.add('hidden');
    if (editorTableState) restoreEditorInsertionState(editorTableState.entry, editorTableState.selection);
    editorTableState = null;
}

function insertMarkdownTable(entry, state, rowCount, columnCount) {
    const label = resolveLanguage() === 'en' ? 'Column' : 'Coluna';
    const header = Array.from({ length:columnCount }, (_, index) => label + ' ' + (index + 1));
    const rows = [header, ...Array.from({ length:rowCount - 1 }, () => header.map(() => ''))];
    const markdown = formatMarkdownTable(rows, header.map(() => '---'));
    if (state.raw) {
        const prefix = state.start ? '\n\n' : '';
        insertTextareaText(entry.rawEditor, prefix + markdown + '\n\n');
        entry.rawEditor.dispatchEvent(new Event('input', { bubbles:true }));
        return;
    }
    const editor = entry.editor;
    let range = state.range;
    let block = range?.endContainer;
    while (block && block !== editor && block.parentNode !== editor) block = block.parentNode;
    const isTextBlock = (block?.nodeName === 'P' || block?.nodeName === 'DIV') && block.contains(range.startContainer) && !block.querySelector('table');
    if (!isTextBlock) {
        // Give Chromium a caret outside cells and lists before inserting a block.
        const anchor = document.createElement('p');
        anchor.appendChild(document.createElement('br'));
        if (block === editor) editor.insertBefore(anchor, editor.childNodes[range.endOffset] || null);
        else if (block) block.after(anchor);
        else editor.appendChild(anchor);
        range = document.createRange();
        range.setStart(anchor, 0);
    }
    restoreEditorInsertionState(entry, { raw:false, range });
    document.execCommand('insertHTML', false, markdownToHtml(markdown) + '<p><br></p>');
    normalizeEditorDom(entry.editor);
    refreshEditorToolbarState(entry);
    entry.editor.dispatchEvent(new Event('input', { bubbles:true }));
}

function replaceTextareaRange(textarea, start, end, text) {
    textarea.value = textarea.value.slice(0, start) + text + textarea.value.slice(end);
    textarea.setSelectionRange(start + text.length, start + text.length);
}

function escapeMarkdownLabel(text) {
    return String(text || '').replace(/[\\\]]/g, '\\$&');
}

function escapeMarkdownUrl(url) {
    return String(url || '').replace(/\)/g, '%29').replace(/\s/g, '%20');
}

// ─── Settings ─────────────────────────────────────────────────────────────────
function loadSettings() {
    try {
        if (window.bridge && window.bridge.getSystemPreferences) {
            systemPreferences = { ...systemPreferences, ...JSON.parse(window.bridge.getSystemPreferences()) };
        }
    } catch(e){}
    try { const s=JSON.parse(window.bridge.getSettings()); settings={...settings,...s}; } catch(e){}
    settings.language = ['system', 'pt-BR', 'en'].includes(settings.language) ? settings.language : 'system';
    settings.theme = ['system', 'dark', 'light'].includes(settings.theme) ? settings.theme : 'system';
    settings.videoPreviewQuality = settings.videoPreviewQuality === 'original' ? 'original' : 'low';
    settings.cardSize = CARD_SIZES[settings.cardSize] ? settings.cardSize : 'medium';
    settings.uploadThreads = Math.max(1, Math.min(16, Number(settings.uploadThreads) || 4));
    settings.forceUploadParallelism = settings.forceUploadParallelism === true;
    settings.previewThreads = Math.max(1, Math.min(16, Number(settings.previewThreads) || 4));
    settings.videoPrefetchChunks = Math.max(0, Math.min(6, Number.isFinite(Number(settings.videoPrefetchChunks)) ? Number(settings.videoPrefetchChunks) : 1));
    settings.maxParallelUploads = Math.max(1, Math.min(16, Number(settings.maxParallelUploads) || 3));
    settings.encryptionMode = settings.encryptionMode === 'custom' ? 'custom' : 'standard';
    settings.customKeyAvailable = settings.customKeyAvailable === true;
    encryptionSelection = settings.encryptionMode;
    settings.accentColorMode = ['system','preset','custom'].includes(settings.accentColorMode) ? settings.accentColorMode : 'system';
    settings.accentColor = normalizeAccentColor(settings.accentColor);
    applyTheme(settings.theme); applyCardSize(settings.cardSize); syncAccentControls();
    syncDownloadSettings();
    $('setting-upload-files').value=settings.maxParallelUploads; $('upload-files-val').textContent=settings.maxParallelUploads;
    syncUploadSettings();
    $('setting-preview-threads').value=settings.previewThreads; $('preview-thr-val').textContent=settings.previewThreads;
    $('setting-video-prefetch').value=settings.videoPrefetchChunks; $('video-prefetch-val').textContent=settings.videoPrefetchChunks;
    $('setting-dlpath').value=settings.downloadPath||''; $('setting-datapath').value=settings.dataPath||'';
    $('setting-preview').checked=settings.previewEnabled!==false;
    $('setting-generate-video-previews').checked=settings.generateVideoPreviews!==false;
    $('setting-animations').checked=settings.animationsEnabled!==false;
    $('setting-hardware').checked=settings.hardwareAcceleration!==false;
    loadProxySettings();
    syncEncryptionSettings();
    document.querySelectorAll('.theme-btn[data-theme-value]').forEach(b=>b.classList.toggle('active',b.dataset.themeValue===settings.theme));
    document.querySelectorAll('.card-size-btn[data-size]').forEach(b=>b.classList.toggle('active',b.dataset.size===(settings.cardSize||'medium')));
    document.querySelectorAll('.video-quality-btn').forEach(b=>b.classList.toggle('active',b.dataset.videoQuality===(settings.videoPreviewQuality||'low')));
    syncMotionPreference();
    applyI18n();
    syncAccentControls();
}
function syncDownloadSettings() {
    const forced = settings.forceDownloadParallelism === true;
    const threads = forced ? 16 : settings.downloadThreads;
    $('setting-threads').value = threads;
    $('setting-threads').disabled = forced;
    $('thr-val').textContent = threads;
    const toggle = $('setting-force-download');
    toggle.classList.toggle('active', forced);
    toggle.setAttribute('aria-pressed', String(forced));
}

function syncUploadSettings() {
    const forced = settings.forceUploadParallelism === true;
    const workers = forced ? 16 : settings.uploadThreads;
    $('setting-upload-threads').value = workers;
    $('setting-upload-threads').disabled = forced;
    $('upload-thr-val').textContent = workers;
    $('setting-force-upload').classList.toggle('active', forced);
    $('setting-force-upload').setAttribute('aria-pressed', String(forced));
    $('setting-force-upload').dataset.stateLabel = t(forced ? 'settingEnabled' : 'settingDisabled');
}
function syncEncryptionSettings() {
    const actualCustom = settings.encryptionMode === 'custom';
    const customAvailable = settings.customKeyAvailable === true;
    const selectedCustom = (encryptionSelection || settings.encryptionMode) === 'custom';
    $('setting-custom-key').classList.toggle('hidden', !selectedCustom);
    ['standard', 'custom'].forEach(mode => {
        const selected = mode === (selectedCustom ? 'custom' : 'standard');
        const button = $('btn-encryption-' + mode);
        button.classList.toggle('active', selected);
        button.setAttribute('aria-checked', String(selected));
        $('encryption-' + mode + '-state').classList.toggle('hidden', mode !== settings.encryptionMode);
        $('encryption-' + mode + '-state').textContent = t('encryptionInUse');
    });
    const missing = actualCustom && !customAvailable;
    $('encryption-current-title').textContent = t(missing ? 'encryptionMissingKey' : actualCustom ? 'encryptionCustomActive' : 'encryptionStandardActive');
    $('encryption-current-detail').textContent = t(missing ? 'encryptionMissingDetail' : actualCustom ? 'encryptionCustomDetail' : 'encryptionStandardDetail');
    $('encryption-current-badge').textContent = t(missing ? 'encryptionNeedsSetup' : 'encryptionActive');
    $('encryption-current-badge').classList.toggle('needs-setup', missing);
    $('encryption-key-availability').textContent = t(customAvailable ? 'encryptionKeySaved' : 'encryptionKeyAbsent');
    $('btn-export-custom-key').disabled = !customAvailable;
    $('setting-custom-passphrase-row').classList.toggle('hidden', customAvailable);
    if (customAvailable) $('setting-custom-passphrase').value = '';
    const hasPassphrase = $('setting-custom-passphrase').value.length > 0;
    const alreadyActive = actualCustom && customAvailable;
    const activate = $('btn-configure-custom-key');
    activate.disabled = alreadyActive || (!customAvailable && !hasPassphrase);
    activate.textContent = t(alreadyActive ? 'encryptionKeyIsActive' : hasPassphrase && customAvailable ? 'encryptionKeyApply' : customAvailable ? 'encryptionKeyUse' : 'encryptionActivate');
    $('setting-custom-key-status').textContent = t(customAvailable ? 'encryptionReady' : 'encryptionNotReady');
}
function loadProxySettings() {
    const proxy = settings.proxy || {};
    $('setting-proxy-mode').value = ['automatic', 'disabled', 'manual'].includes(proxy.proxyMode) ? proxy.proxyMode : 'automatic';
    $('setting-proxy-host').value = typeof proxy.proxyHost === 'string' ? proxy.proxyHost : '';
    $('setting-proxy-port').value = proxy.proxyPort ? String(proxy.proxyPort) : '';
    $('setting-proxy-protocol').value = ['auto', 'http', 'https', 'socks5', 'socks4a', 'socks4'].includes(proxy.proxyProtocol) ? proxy.proxyProtocol : 'auto';
    $('setting-proxy-auth').checked = proxy.proxyAuthenticationEnabled === true;
    $('setting-proxy-user').value = typeof proxy.proxyUsername === 'string' ? proxy.proxyUsername : '';
    $('setting-proxy-pass').value = '';
    settings.proxy.proxyPassword = '';
    settingsProxyPasswordDirty = false;
    $('setting-proxy-pass').placeholder = proxy.proxyPasswordConfigured === true ? t('proxyPasswordSaved') : '';
    applyProxySettingsVisibility();
}

function applyProxySettingsVisibility() {
    const manual = $('setting-proxy-mode').value === 'manual';
    $('setting-proxy-manual').classList.toggle('hidden', !manual);
    $('setting-proxy-auth-fields').classList.toggle('hidden', !$('setting-proxy-auth').checked);
}

function bindPathSetting(inputId, settingKey) {
    const input = $(inputId);
    if (!input) return;
    const commit = () => {
        settings[settingKey] = input.value.trim();
        queueSettingsSave();
    };
    input.addEventListener('change', commit);
    input.addEventListener('blur', commit);
    input.addEventListener('keydown', e => {
        if (e.key === 'Enter') {
            e.preventDefault();
            commit();
            input.blur();
        }
    });
}
function queueSettingsSave() {
    if (!window.bridge || !window.bridge.saveSettings) return;
    clearTimeout(settingsSaveTimer);
    settingsSaveTimer = setTimeout(() => saveSettings(false), 220);
}
function updatePreviewCacheSize(bytes) {
    const el = $('setting-cache-size');
    if (!el) return;
    el.textContent = t('cacheSize', { size:fmtSize(Number(bytes) || 0) });
}
function saveSettings(showStatus = true) {
    clearTimeout(settingsSaveTimer);
    settingsSaveTimer = 0;
    window.bridge.saveSettings(
        settings.cardSize||'medium',
        settings.downloadThreads,
        settings.theme||'system',
        settings.downloadPath,
        '', // Reserved slot for the retired temporary-folder setting.
        settings.previewEnabled!==false,
        settings.language||'system',
        settings.animationsEnabled!==false,
        settings.hardwareAcceleration!==false,
        settings.videoPreviewQuality === 'original' ? 'original' : 'low',
        settings.dataPath || '',
        settings.uploadThreads,
        settings.maxParallelUploads,
        settings.proxy.proxyMode || 'automatic',
        settings.proxy.proxyHost || '',
        settings.proxy.proxyPort || 0,
        settings.proxy.proxyProtocol || 'auto',
        settings.proxy.proxyAuthenticationEnabled === true,
        settings.proxy.proxyUsername || '',
        settingsProxyPasswordDirty ? (settings.proxy.proxyPassword || '') : null,
        settings.previewThreads,
        settings.videoPrefetchChunks,
        settings.forceUploadParallelism === true,
        settings.accentColorMode,
        settings.accentColor,
        settings.generateVideoPreviews !== false,
        settings.forceDownloadParallelism === true
    );
    settingsProxyPasswordDirty = false;
    try { localStorage.setItem('organessonium.lang', settings.language||'system'); } catch (_) {}
    if (showStatus) setStatus(t('settingsSaved'), false);
}
function flushLibraryReconciliation() {
    if (!libraryReconciliationPending) return;
    libraryReconciliationPending = false;
    render(); refreshSidebarSummary(); scheduleVisibleThumbnails();
}
function isSettingsOpen() { return settingsPanel.getAttribute('aria-hidden') === 'false'; }
function syncSettingsPageLanguage() {
    document.querySelectorAll('[data-settings-text]').forEach(node => node.textContent = t(node.dataset.settingsText));
    document.querySelector('.settings-categories')?.setAttribute('aria-label', t('settingsCategories'));
    $('about-version').textContent = settings.appVersion ? t('aboutVersion', { version:settings.appVersion }) : '';
    $('about-build').textContent = Number.isInteger(settings.appBuild) ? 'Build ' + settings.appBuild : '';
    $('about-profile').setAttribute('aria-label', t('aboutProfile'));
    $('about-profile').title = t('aboutProfile');
    syncEncryptionSettings();
    syncUploadSettings();
    if (typeof syncSettingsSelects === 'function') syncSettingsSelects();
}
function selectSettingsCategory(category, focus = false) {
    if (typeof closeSettingsSelect === 'function') closeSettingsSelect();
    const button = settingsPanel.querySelector('[data-settings-category="' + category + '"]');
    if (!button) return;
    if (activeSettingsCategory === category) {
        if (focus) button.focus({ preventScroll:true });
        return;
    }
    activeSettingsCategory = category;
    settingsPanel.querySelectorAll('[data-settings-category]').forEach(tab => {
        const active = tab === button;
        tab.classList.toggle('active', active);
        tab.setAttribute('aria-selected', String(active));
        tab.tabIndex = active ? 0 : -1;
    });
    settingsPanel.querySelectorAll('[data-settings-pane]').forEach(pane => pane.classList.toggle('hidden', pane.dataset.settingsPane !== category));
    settingsPanel.querySelector('.settings-body').scrollTop = 0;
    closeLanguageMenu();
    animateWorkspaceContent($('settings-pane-' + category));
    button.scrollIntoView({ block:'nearest', inline:'nearest' });
    if (focus) button.focus({ preventScroll:true });
}
function setupSettingsCategories() {
    const tabs = [...settingsPanel.querySelectorAll('[data-settings-category]')];
    tabs.forEach((tab, index) => {
        tab.addEventListener('click', () => selectSettingsCategory(tab.dataset.settingsCategory));
        tab.addEventListener('keydown', event => {
            if (!['ArrowLeft','ArrowRight','Home','End'].includes(event.key)) return;
            event.preventDefault();
            const next = event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : (index + (event.key === 'ArrowRight' ? 1 : -1) + tabs.length) % tabs.length;
            selectSettingsCategory(tabs[next].dataset.settingsCategory, true);
        });
    });
}
function openSettings() {
    if (isSettingsOpen()) return;
    resetWorkspaceSelection();
    settingsPanel.classList.remove('hidden');
    settingsPanel.classList.add('open');
    settingsPanel.setAttribute('aria-hidden', 'false');
    document.body.classList.add('settings-view');
    $('main-area').classList.add('hidden');
    syncWorkspaceFileInput();
    editorArea?.classList.add('hidden');
    $('btn-sidebar-new').disabled = true;
    $('btn-sidebar-new').setAttribute('aria-disabled', 'true');
    closeSidebarNewMenu(); hideCtx();
    animateWorkspaceContent($('settings-pane-' + activeSettingsCategory));
    syncSidebarSelection(); updateNavButtons();
    if (window.bridge?.getPreviewCacheSize) window.bridge.getPreviewCacheSize();
    scheduleNativeTitleBarDragRegion(0);
    requestAnimationFrame(() => settingsPanel.querySelector('[aria-selected="true"]')?.focus());
}
function closeSettings(restoreWorkspace = true) {
    if (!isSettingsOpen() || $('btn-logout')?.disabled) return;
    if (settingsSaveTimer) { clearTimeout(settingsSaveTimer); settingsSaveTimer = 0; saveSettings(false); }
    settingsPanel.classList.remove('open');
    settingsPanel.classList.add('hidden');
    settingsPanel.setAttribute('aria-hidden', 'true');
    document.body.classList.remove('settings-view');
    closeLanguageMenu();
    if (typeof closeSettingsSelect === 'function') closeSettingsSelect();
    const create = $('btn-sidebar-new');
    create.disabled = activeLibraryView !== 'files';
    create.setAttribute('aria-disabled', String(create.disabled));
    if (restoreWorkspace) {
        $('main-area').classList.toggle('hidden', activeWorkspaceTab !== 'files');
        syncWorkspaceFileInput();
        editorArea?.classList.toggle('hidden', activeWorkspaceTab === 'files');
        if (activeWorkspaceTab === 'files') flushLibraryReconciliation();
    }
    syncSidebarSelection(); updateNavButtons();
    scheduleNativeTitleBarDragRegion(0);
}
function applyTheme(t) {
    const theme = resolveTheme(t);
    document.documentElement.setAttribute('data-theme', theme);
    document.documentElement.setAttribute('data-theme-setting', t || 'system');
    if (typeof applyAccentColor === 'function') applyAccentColor();
    try { if (window.bridge && window.bridge.applyWindowTheme) window.bridge.applyWindowTheme(t || 'system'); } catch (_) {}
}
function applyCardSize(s) {
    const size = CARD_SIZES[s] || CARD_SIZES.medium;
    document.documentElement.style.setProperty('--card-min', size);
    document.documentElement.style.setProperty('--card-preview-size', size);
    scheduleCardPreviewSync();
}

function scheduleCardPreviewSync() {
    if (!cardPreviewFrame) cardPreviewFrame = requestAnimationFrame(syncCardPreviewSize);
}

function syncCardPreviewSize() {
    cardPreviewFrame = 0;
    document.querySelectorAll('.cards-grid').forEach(grid => {
        const card = grid.querySelector('.file-card:not(.folder-card)');
        if (!card) return;
        const rect = card.getBoundingClientRect();
        const size = Math.max(104, Math.min(360, Math.round(rect.width)));
        grid.style.setProperty('--card-preview-size', size + 'px');
    });
    const previewElement = document.querySelector('.cards-grid [data-thumb]');
    const card = previewElement?.closest('.file-card');
    if (!card) return;
    const bounds = card.getBoundingClientRect();
    const preview = previewElement.getBoundingClientRect();
    const height = Math.ceil(bounds.height + (parseFloat(getComputedStyle(card.parentElement).rowGap) || 0)
        + Math.max(0, preview.top - bounds.top) + preview.height * .01);
    if (height <= 0 || height === thumbnailPrefetchBelow) return;
    thumbnailPrefetchBelow = height;
    if (thumbnailObserver) thumbnailObserver.disconnect();
    thumbnailObserver = null;
    const observer = ensureThumbnailObserver();
    document.querySelectorAll('[data-thumb]').forEach(element => observer.observe(element));
}

// ─── Context menu ─────────────────────────────────────────────────────────────
function showCtx(e, app, mode = 'item') {
    e.preventDefault?.();
    e.stopPropagation?.();
    const fromPreview = mode === 'preview';
    ctxTarget = app;
    ctxMode = mode;
    ctxTabTarget = null;
    if (fromPreview) {
        previewOverlay.appendChild(ctxMenu);
        $('preview-more').setAttribute('aria-expanded', 'true');
    } else if (app && app.metadataMessageId && !selectedKeys.has(itemKey(app))) {
        clearSelection();
        selectedKeys.add(itemKey(app));
        updateSelectionUI();
    }
    configureContextMenu(mode, app);
    const r = e.currentTarget ? e.currentTarget.getBoundingClientRect() : null;
    const x = fromPreview ? r.right : e.clientX || (r ? r.right - 160 : 12);
    const y = fromPreview ? r.bottom + 4 : e.clientY || (r ? r.bottom + 4 : 12);
    positionContextMenu(x, y, true, fromPreview);
    if (fromPreview && e.detail === 0) ctxMenu.querySelector('.ctx-item:not(.hidden)')?.focus();
    if (!isFolderApp(app) && app.metadataMessageId) requestFileInformation(app, info => {
        if (ctxTarget !== app || ctxMode !== mode || ctxMenu.classList.contains('hidden')) return;
        app.versions = info.entry.versions || [];
        configureContextMenu(mode, app);
        positionContextMenu(x, y, false, fromPreview);
    });
}

function showBackgroundCtx(e) {
    const target = e.target && e.target.closest ? e.target : null;
    if (target && !$('main-area').contains(target)) return;
    if (target && target.closest('.file-card,.file-row,.preview-overlay,.modal-overlay,.settings-panel,.ctx-menu,button,input,textarea,select')) return;
    e.preventDefault();
    ctxTarget = null;
    ctxMode = 'background';
    ctxTabTarget = null;
    configureContextMenu('background');
    positionContextMenu(e.clientX, e.clientY, true);
}

window._selectAllFilesFromNative = () => {
    if ($('main-area').classList.contains('hidden')) return false;
    if (!canUseGlobalShortcut({ target: document.activeElement })) return false;
    selectAllCurrentView();
    return true;
};

window._showContextAt = (x, y) => {
    if ($('main-area').classList.contains('hidden')) return false;
    const px = Number(x) || 0;
    const py = Number(y) || 0;
    const el = document.elementFromPoint(px, py);
    if (!el || !$('main-area').contains(el)) return false;

    const itemEl = el.closest('[data-key]');
    if (itemEl) {
        const app = allApps.find(a => itemKey(a) === itemEl.dataset.key);
        if (app) {
            showCtx({
                preventDefault(){},
                stopPropagation(){},
                clientX:px,
                clientY:py,
                currentTarget:itemEl
            }, app);
            return true;
        }
    }

    showBackgroundCtx({
        target:el,
        preventDefault(){},
        clientX:px,
        clientY:py
    });
    return !ctxMenu.classList.contains('hidden');
};

function showTabCtx(e, tabId) {
    e.preventDefault();
    e.stopPropagation();
    ctxTarget = null;
    ctxMode = 'tab';
    ctxTabTarget = tabId || 'files';
    configureContextMenu(tabId === 'files' ? 'files-tab' : 'tab');
    positionContextMenu(e.clientX, e.clientY, true);
}

function configureContextMenu(mode, app = null) {
    const isItem = (mode === 'item' || mode === 'preview') && !!app;
    const isFolder = isItem && isFolderApp(app);
    const inTrash = isItem && isTrashApp(app);
    const hasSelection = selectedKeys.size > 0;
    const isTab = mode === 'tab';
    const isFilesTab = mode === 'files-tab';
    const hasOtherTabs = markdownTabs.size > (ctxTabTarget && ctxTabTarget !== 'files' ? 1 : 0);

    showCtxPart('ctx-copy', isItem && !isFolder && !inTrash && !!app.metadataMessageId);
    showCtxPart('ctx-copy-clipboard', isItem && !isFolder && !inTrash && !!app.metadataMessageId);
    showCtxPart('ctx-info', isItem && !!app.metadataMessageId);
    showCtxPart('ctx-versions', isItem && !isFolder && Array.isArray(app.versions) && app.versions.length > 0);
    showCtxPart('ctx-download', mode === 'item' && !!app?.threadId && !app.pendingCreation);
    showCtxPart('ctx-move', isItem && !inTrash && !!app.metadataMessageId);
    showCtxPart('ctx-rename', isItem && !inTrash && !!app.metadataMessageId);
    showCtxPart('ctx-favorite', isItem && !inTrash && !!app.metadataMessageId);
    showCtxPart('ctx-folder-colors', isItem && !inTrash && isFolder && !!app.metadataMessageId);
    showCtxPart('ctx-restore', inTrash && !!app.metadataMessageId);
    showCtxPart('ctx-delete', isItem && !!app.metadataMessageId);
    const pending = isFolder && (app.pendingCreation || (!app.metadataMessageId && !app.threadId));
    showCtxPart('ctx-item-sep', isItem && !pending);
    showCtxPart('ctx-pending', pending);
    if (pending) $('ctx-pending').textContent = t('folderPending');

    const fileActions = canUseWorkspaceFileInput() && (mode === 'background' || isFilesTab);
    showCtxPart('ctx-paste-clipboard', fileActions && !!libraryClipboard);
    showCtxPart('ctx-new-folder', fileActions);
    showCtxPart('ctx-upload', fileActions);
    showCtxPart('ctx-upload-folder', fileActions);
    showCtxPart('ctx-refresh', mode === 'background' || isFilesTab);
    showCtxPart('ctx-view-sep', mode === 'background' || isFilesTab);
    showCtxPart('ctx-grid', mode === 'background' || isFilesTab);
    showCtxPart('ctx-list', mode === 'background' || isFilesTab);
    showCtxPart('ctx-clear', (mode === 'background' || isFilesTab) && hasSelection);
    showCtxPart('ctx-settings', mode === 'background' || isFilesTab);

    showCtxPart('ctx-close-tab', isTab);
    showCtxPart('ctx-close-others', isTab && hasOtherTabs);

    if (isItem) {
        $('ctx-delete-text').textContent = t(inTrash ? 'permanentDelete' : 'moveToTrash');
        $('ctx-dl-label').textContent = t('makeDownload');
        $('ctx-favorite-text').textContent = t(app.favorite ? 'removeStarred' : 'addStarred');
        $('ctx-favorite-icon').innerHTML = icon(app.favorite ? 'star' : 'star_border', 17);
    }
}

function showCtxPart(id, visible) {
    const el = $(id);
    if (el) el.classList.toggle('hidden', !visible);
}

function positionContextMenu(x, y, animate = false, alignRight = false) {
    ctxMenu.style.left = '0px';
    ctxMenu.style.top = '0px';
    ctxMenu.classList.remove('hidden');
    const w = ctxMenu.offsetWidth || 180;
    const h = ctxMenu.offsetHeight || 120;
    const px = Math.max(4, Math.min(window.innerWidth - w - 4, alignRight ? x - w : x));
    const py = Math.max(4, Math.min(window.innerHeight - h - 4, y));
    ctxMenu.style.left = px + 'px';
    ctxMenu.style.top = py + 'px';
    ctxMenu.style.transformOrigin = `${x-px}px ${y-py}px`;
    ctxMenu.style.setProperty('--menu-inset', py < y ? '52% 0 0 0' : '0 0 52% 0');
    if (animate) {
        ctxMenu.classList.remove('ctx-menu-enter');
        void ctxMenu.offsetWidth;
        ctxMenu.classList.add('ctx-menu-enter');
    }
}

function hideCtx() {
    ctxMenu.classList.add('hidden');
    ctxMenu.classList.remove('ctx-menu-enter');
    if (ctxMode === 'preview') {
        document.body.appendChild(ctxMenu);
        $('preview-more').setAttribute('aria-expanded', 'false');
    }
    ctxTarget = null;
    ctxTabTarget = null;
    ctxMode = 'item';
}

function contextActionItems() {
    if (!ctxTarget) return [];
    return ctxMode !== 'preview' && selectedKeys.has(itemKey(ctxTarget)) ? getSelectedApps() : [ctxTarget];
}

function isFolderApp(app) {
    return !!app && (app.type === 'folder' || (app.threadId && app.threadId.startsWith('folder_')));
}

function folderPathForApp(app) {
    const base = (app && app.path) || currentPath || '/';
    return base === '/' ? '/' + app.name : base + '/' + app.name;
}

function deleteContextTarget() {
    if (!ctxTarget || !ctxTarget.metadataMessageId) {
        hideCtx();
        return;
    }
    const targets = contextActionItems();
    const items = targets.length ? targets : [ctxTarget];
    hideCtx();
    requestDelete(items, items.some(isTrashApp));
}

function deleteConfirmTitle(items) {
    return items.length === 1 && isFolderApp(items[0]) ? t('deleteFolderTitle') : t('deleteFilesTitle');
}

function deleteConfirmMessage(items) {
    if (items.length === 1 && isFolderApp(items[0])) return t('deleteFolderMessage', { name:items[0].name || '' });
    return t('deleteFilesMessage', { count:items.length });
}

function closeOtherMarkdownTabs(keepId) {
    [...markdownTabs.keys()].forEach(id => {
        if (id !== keepId) closeMarkdownTab(id);
    });
}
function setView(m) { viewMode=m; $('btn-grid').classList.toggle('active',m==='grid'); $('btn-list').classList.toggle('active',m==='list'); render(); }
function setStatus(msg, loading) { statusText.textContent=msg; statusLoader.classList.toggle('hidden',!loading); }

// ─── Pastas e arquivos ────────────────────────────────────────────────────────
function childFolders(apps, path) {
    const s = new Set();
    apps.filter(a=>a.type==='folder'&&belongsToPath(a, path)).forEach(a=>{
        if (path === '/' && String(a.folderId || '').toLowerCase() === 'synchronized') return;
        s.add(a.name);
    });
    apps.filter(a=>a.type!=='folder' && (path !== '/' || !a.parentFolderId || a.parentFolderId === 'root')).forEach(a=>{
        const p=a.path||'/';
        const ok=path==='/'?(p!=='/'&&p.startsWith('/')):(p.startsWith(path+'/'));
        if(!ok) return;
        const rest=path==='/'?p.slice(1):p.slice(path.length+1);
        const seg=rest.split('/')[0];
        if(path==='/'&&seg.toLowerCase()==='@synchronized') return;
        if(seg) s.add(seg);
    });
    return [...s].sort((a,b)=>a.localeCompare(b));
}
function belongsToPath(app, path) {
    return (app.path || '/') === path &&
        (path !== currentPath || !currentFolderIds.length || !app.parentFolderId || currentFolderIds.includes(app.parentFolderId)) &&
        (path !== '/' || !app.parentFolderId || app.parentFolderId === 'root');
}
function filesAt(apps, path) { return apps.filter(a=>a.type!=='folder'&&belongsToPath(a, path)); }
function matchesTypeFilter(app) {
    if (typeFilter === 'all' || typeFilter === 'folders') return true;
    const type = fileType(app && app.name);
    if (typeFilter === 'images') return type === 'image';
    if (typeFilter === 'videos') return type === 'video';
    if (typeFilter === 'audio') return type === 'audio';
    if (typeFilter === 'documents') return ['pdf','markdown','document','spreadsheet','presentation','code'].includes(type);
    if (typeFilter === 'archives') return type === 'archive';
    if (typeFilter === 'other') return !['image','video','audio','pdf','markdown','document','spreadsheet','presentation','code','archive'].includes(type);
    return true;
}
function matchesDateFilter(app) {
    if (dateFilter === 'all') return true;
    const timestamp = Date.parse(String(app && app.uploadedAt || ''));
    if (!Number.isFinite(timestamp)) return false;
    const date = new Date(timestamp);
    const now = new Date();
    if (dateFilter === 'today') {
        return date.getFullYear() === now.getFullYear() && date.getMonth() === now.getMonth() && date.getDate() === now.getDate();
    }
    const days = Number(dateFilter);
    return Number.isFinite(days) && timestamp >= Date.now() - days * 24 * 60 * 60 * 1000;
}
function sorted(arr) {
    const s=[...arr];
    switch(sortMode){
        case 'name-asc':  return s.sort((a,b)=>(a.name||'').localeCompare(b.name||''));
        case 'name-desc': return s.sort((a,b)=>(b.name||'').localeCompare(a.name||''));
        case 'size-asc':  return s.sort((a,b)=>(a.sizeBytes||0)-(b.sizeBytes||0));
        case 'size-desc': return s.sort((a,b)=>(b.sizeBytes||0)-(a.sizeBytes||0));
        case 'date-asc':  return s.sort((a,b)=>(a.uploadedAt||'').localeCompare(b.uploadedAt||''));
        case 'date-desc': return s.sort((a,b)=>(b.uploadedAt||'').localeCompare(a.uploadedAt||''));
    } return s;
}

// ─── Render ───────────────────────────────────────────────────────────────────
function syncRenderedItems(container, items, kind, create) {
    const existing = new Map([...container.children].map(node => [node.dataset.renderKey, node]));
    let position = 0;
    for (const item of items) {
        const key = kind + ':' + (typeof item === 'string' ? currentPath + '/' + item : itemKey(item));
        const source = typeof item === 'string'
            ? allApps.filter(app => app.type === 'folder' && (app.path || '/') === currentPath && app.name === item)
            : item;
        const signature = JSON.stringify([resolveLanguage(), currentPath, source]);
        let node = existing.get(key);
        existing.delete(key);
        if (!node || node.dataset.renderSignature !== signature) {
            const previous = node ? safeParseJson(node.dataset.renderSignature, [])[2] : null;
            const changedSalt = previous?.encryption?.salt && source?.encryption?.salt && previous.encryption.salt !== source.encryption.salt;
            const changedThumbnail = previous?.thumbnailRef && source?.storage?.mode === 'shared' &&
                JSON.stringify(previous.thumbnailRef) !== JSON.stringify(source.thumbnailRef);
            if ((changedSalt || changedThumbnail) && window._thumbs) delete window._thumbs[fileRequestId(source)];
            const replacement = create(item);
            const oldPreview = node?.querySelector('[data-thumb]'), nextPreview = replacement.querySelector('[data-thumb]');
            const previousImage = oldPreview?.querySelector('img');
            if (!changedSalt && !changedThumbnail && previousImage && oldPreview.dataset.thumb === nextPreview?.dataset.thumb)
                nextPreview.replaceChildren(previousImage);
            replacement.dataset.renderKey = key;
            replacement.dataset.renderSignature = signature;
            if (node) node.replaceWith(replacement);
            node = replacement;
        }
        if (container.children[position] !== node) container.insertBefore(node, container.children[position] || null);
        position++;
    }
    existing.forEach(node => node.remove());
}

function render() {
    flushUploadPublications();
    const trashRootView = activeLibraryView === 'trash' && currentPath === '/@trash';
    $('btn-empty-trash').classList.toggle('hidden', !trashRootView);
    $('btn-restore-trash').classList.toggle('hidden', !trashRootView);
    $('btn-restore-trash').disabled = !allApps.some(app => app.parentFolderId === 'trash');
    const viewApps = appsForActiveView();
    const favoritesView = activeLibraryView === 'favorites';
    const devicesRootView = activeLibraryView === 'devices' && currentPath === '/@synchronized';
    const favoriteSource = favoritesView ? viewApps : [];
    const specialSource = devicesRootView
        ? deviceItems
        : trashRootView ? viewApps.filter(app => (app.path || '/') === currentPath) : favoriteSource;
    const specialRootView = favoritesView || devicesRootView || trashRootView;
    let folders = specialRootView
        ? (typeFilter === 'all' || typeFilter === 'folders' ? sorted(specialSource.filter(app => app.type === 'folder')) : [])
        : (typeFilter === 'all' || typeFilter === 'folders' ? childFolders(viewApps, currentPath) : []);
    let files = typeFilter === 'folders' ? [] : sorted(specialRootView ? specialSource.filter(app => app.type !== 'folder') : filesAt(viewApps, currentPath));
    files = files.filter(app => matchesTypeFilter(app) && matchesDateFilter(app));

    const total=folders.length+files.length;
    const pageKey = JSON.stringify([activeLibraryView, currentPath, currentFolderIds, typeFilter, dateFilter, sortMode]);
    if (libraryPageKey !== pageKey) {
        libraryPageKey = pageKey;
        libraryVisibleLimit = libraryPageSize;
        $('main-area').scrollTop = 0;
    }
    libraryItemCount = total;
    folders = folders.slice(0, libraryVisibleLimit);
    files = files.slice(0, Math.max(0, libraryVisibleLimit - folders.length));
    const loadingFolder = (favoritesView
        ? folderLoadingPath === '/@favorites' : folderLoadingPath === currentPath);
    const signature = JSON.stringify([pageKey, viewMode, resolveLanguage(), settings.previewEnabled,
        !total && loadingFolder,
        folders.map(folder => typeof folder === 'string'
            ? [folder, allApps.filter(app => app.type === 'folder' && (app.path || '/') === currentPath && app.name === folder)] : folder), files]);
    if (signature === libraryRenderSignature) { updateSelectionUI(); return; }
    libraryRenderSignature = signature;
    invalidateMarqueeGeometry();
    resetThumbnailViewport();
    renderPathCrumbs();
    if (!total) {
        filesGrid.replaceChildren(); filesList.replaceChildren();
        emptyState.classList.remove('hidden');
        emptyState.classList.toggle('folder-loading', loadingFolder);
        const filtered = !loadingFolder && (typeFilter !== 'all' || dateFilter !== 'all');
        const trashView = activeLibraryView === 'trash';
        $('empty-library-icon').classList.toggle('hidden', filtered || trashView);
        $('empty-trash-icon').classList.toggle('hidden', filtered || !trashView);
        $('empty-filter-icon').classList.toggle('hidden', !filtered);
        $('reset-empty-filters').classList.toggle('hidden', !filtered);
        $('reset-empty-filters').textContent = t('resetFilters');
        $('empty-title').textContent = loadingFolder ? t('loading') : t(filtered ? 'noMatches' : trashView ? 'trashEmptyTitle' : 'emptyTitle');
        $('empty-help').textContent = loadingFolder ? '' : filtered ? t('filterHint') :
            trashView ? t('trashEmptyHelp') : activeLibraryView === 'files' ? t('emptyHelp') : '';
        clearSelection();
        return;
    }
    emptyState.classList.add('hidden');
    emptyState.classList.remove('folder-loading');

    if (viewMode==='grid') {
        filesList.replaceChildren();
        filesGrid.classList.remove('hidden'); filesList.classList.add('hidden');
        for (const [className, items, kind, create] of [
            ['folders-grid', folders, specialRootView ? 'special-folder' : 'folder', specialRootView ? makeSpecialFolderCard : makeDriveFolderCard],
            ['cards-grid', files, 'file', makeDriveFileCard]
        ]) {
            let wrap = filesGrid.querySelector('.' + className);
            if (!items.length) { wrap?.remove(); continue; }
            if (!wrap) { wrap = document.createElement('div'); wrap.className = className; filesGrid.appendChild(wrap); }
            syncRenderedItems(wrap, items, kind, create);
        }
        const foldersWrap = filesGrid.querySelector('.folders-grid');
        if (foldersWrap && filesGrid.firstElementChild !== foldersWrap) filesGrid.prepend(foldersWrap);
    } else {
        filesGrid.replaceChildren();
        filesGrid.classList.add('hidden'); filesList.classList.remove('hidden');
        let header = filesList.querySelector('.list-header');
        if (!header || header.dataset.renderLanguage !== resolveLanguage()) {
            const replacement = makeListHeader(); replacement.dataset.renderLanguage = resolveLanguage();
            if (header) header.replaceWith(replacement); else filesList.prepend(replacement);
        }
        for (const [className, items, kind, create] of [
            ['file-list-folders', folders, specialRootView ? 'special-folder-row' : 'folder-row', specialRootView ? makeSpecialFolderRow : makeFolderRow],
            ['file-list-files', files, 'file-row', makeFileRow]
        ]) {
            let wrap = filesList.querySelector('.' + className);
            if (!items.length) { wrap?.remove(); continue; }
            if (!wrap) { wrap = document.createElement('div'); wrap.className = className; filesList.appendChild(wrap); }
            syncRenderedItems(wrap, items, kind, create);
        }
        const foldersWrap = filesList.querySelector('.file-list-folders');
        if (foldersWrap && filesList.children[1] !== foldersWrap) filesList.insertBefore(foldersWrap, filesList.children[1] || null);
    }
    updateSelectionUI();
    document.querySelectorAll('[data-thumb]').forEach(el => ensureThumbnailObserver().observe(el));
    scheduleCardPreviewSync();
}

function renderPathCrumbs() {
    pathCrumbs.innerHTML='';
    if (activeLibraryView === 'favorites') {
        if (currentFolderName) currentFolderName.textContent = t('sidebarFavorites');
        if (currentFolderTitle) currentFolderTitle.title = t('sidebarFavorites');
        pathCrumbs.classList.add('empty');
        return;
    }
    const isRoot = currentPath === '/';
    const trashPath = currentPath === '/@trash' || currentPath.startsWith('/@trash/');
    const devicesPath = currentPath === '/@synchronized' || currentPath.startsWith('/@synchronized/');
    const technicalPath = trashPath || devicesPath;
    const segs = currentPath.split('/').filter(Boolean).filter(segment => segment !== '@synchronized' && segment !== '@trash');
    const currentName = technicalPath && segs.length === 0 ? t(trashPath ? 'sidebarTrash' : 'sidebarDevices') : isRoot ? t('filesTab') : segs[segs.length - 1];
    if (currentFolderName) currentFolderName.textContent = currentName;
    if (currentFolderTitle) {
        currentFolderTitle.title = [t(trashPath ? 'sidebarTrash' : devicesPath ? 'sidebarDevices' : 'filesTab'), ...segs].join(' / ');
    }
    pathCrumbs.classList.toggle('empty', isRoot || (technicalPath && segs.length === 0));
    if (isRoot || (technicalPath && segs.length === 0)) return;
    const root = document.createElement('button');
    root.className = 'p-crumb p-crumb-root';
    root.textContent = trashPath ? t('sidebarTrash') : devicesPath ? t('sidebarDevices') : 'root';
    root.title = root.textContent;
    root.addEventListener('click', () => trashPath ? showTrashWorkspace() : devicesPath ? showDevicesWorkspace() : navigate('/'));
    pathCrumbs.appendChild(root);
    segs.slice(0, -1).forEach((seg,i)=>{
        const sep=document.createElement('span'); sep.className='p-crumb-sep'; sep.textContent='/';
        pathCrumbs.appendChild(sep);
        const btn=document.createElement('button');
        btn.className='p-crumb';
        btn.textContent=seg; btn.title=seg;
        btn.addEventListener('click',()=>navigate((trashPath ? '/@trash/' : devicesPath ? '/@synchronized/' : '/')+segs.slice(0,i+1).join('/')));
        pathCrumbs.appendChild(btn);
    });
    const sep=document.createElement('span'); sep.className='p-crumb-sep'; sep.textContent='/';
    pathCrumbs.appendChild(sep);
}

// ─── Cards ────────────────────────────────────────────────────────────────────
function makeFolderCard(name) {
    const fp=currentPath==='/'?'/'+name:currentPath+'/'+name;
    const count=allApps.filter(a=>a.type!=='folder'&&((a.path||'/')===fp||(a.path||'/').startsWith(fp+'/'))).length;
    const explicit=allApps.find(a=>a.type==='folder'&&(a.path||'/')=== currentPath&&a.name===name);
    const card=document.createElement('div');
    card.className='file-card folder-card'; card.setAttribute('role','listitem'); card.setAttribute('tabindex','0');
    card.innerHTML=`<div class="card-preview">${icon('folder',52,TYPE_COLOR.folder)}</div>
        <div class="card-footer">
            <span class="card-name" title="${esc(name)}">${esc(truncate(name,22))}</span>
            <button class="btn-more" aria-label="Opções">${icon('more_vert',16)}</button>
        </div>`;
    card.addEventListener('click', e=>{ if(!e.target.closest('.btn-more')) navigate(fp); });
    card.addEventListener('keydown', e=>{ if(e.key==='Enter') navigate(fp); });
    const folderObj=explicit||{name,threadId:'folder_implicit_'+name,type:'folder',path:currentPath};
    card.querySelector('.btn-more').addEventListener('click',e=>{ e.stopPropagation(); showCtx(e,folderObj); });
    card.addEventListener('contextmenu', e => showCtx(e, folderObj));
    return card;
}

function makeFileCard(app) {
    const type=fileType(app.name), clr=TYPE_COLOR[type]||TYPE_COLOR.generic;
    const card=document.createElement('div'); card.className='file-card'; card.setAttribute('role','listitem');
    const isThumbable=type==='image' || type==='video';

    card.innerHTML=(isThumbable
            ?`<div class="card-preview" data-thumb="${esc(fileRequestId(app))}">${icon(fileIcon(type),48,clr)}</div>`
            :`<div class="card-preview">${icon(fileIcon(type),48,clr)}</div>`)
        +`<div class="card-footer">
            <span class="card-name" title="${esc(app.name)}">${esc(truncate(app.name,22))}</span>
            <button class="btn-more" aria-label="Opções">${icon('more_vert',16)}</button>
        </div>`;

    if (isThumbable) bindThumbnailPreview(card, app, type, clr);
    card.addEventListener('click', e=>{
        if (e.target.closest('.btn-more')) return;
        if (settings.previewEnabled && canPreview(app.name)) openPreview(app);
    });
    card.querySelector('.btn-more').addEventListener('click',e=>{ e.stopPropagation(); showCtx(e,app); });
    card.addEventListener('contextmenu', e => showCtx(e, app));
    return card;
}

function openSpecialFolder(app) {
    navigate(folderPathForApp(app), true, app.folderId);
}

function makeSpecialFolderCard(app) {
    const color = app.folderColor || TYPE_COLOR.folder;
    const card = document.createElement('div');
    card.className = 'file-card folder-card';
    card.setAttribute('role', 'button');
    card.setAttribute('tabindex', '0');
    card.dataset.key = itemKey(app);
    const deviceIcon = app.deviceType === 'phone' ? 'smartphone' : app.deviceType === 'pc' ? 'computer' : 'folder';
    card.innerHTML = `<div class="folder-icon">${icon(deviceIcon,25,color)}</div>
        <span class="folder-name" title="${esc(app.name)}">${esc(truncate(app.name,34))}</span>
        ${app.favorite ? `<span class="item-favorite" title="${esc(t('removeFavorite'))}">${icon('star',16)}</span>` : ''}
        <button class="btn-more" aria-label="${esc(t('options'))}">${icon('more_vert',16)}</button>`;
    card.addEventListener('click', event => {
        if (event.target.closest('.btn-more')) return;
        if (activeLibraryView === 'trash' && (event.ctrlKey || event.metaKey || event.shiftKey)) toggleSelection(app);
        else openSpecialFolder(app);
    });
    card.addEventListener('keydown', event => {
        if (event.key === 'Enter') openSpecialFolder(app);
        if (event.key === ' ' && activeLibraryView === 'trash') { event.preventDefault(); toggleSelection(app); }
    });
    card.querySelector('.btn-more').addEventListener('click', event => { event.stopPropagation(); showCtx(event, app); });
    card.addEventListener('contextmenu', event => showCtx(event, app));
    return card;
}

function makeSpecialFolderRow(app) {
    const row = document.createElement('div');
    row.className = 'file-row folder-row';
    row.dataset.key = itemKey(app);
    const deviceIcon = app.deviceType === 'phone' ? 'smartphone' : app.deviceType === 'pc' ? 'computer' : 'folder';
    row.innerHTML = `<div class="row-icon">${icon(deviceIcon,21,app.folderColor || TYPE_COLOR.folder)}</div>
        <div class="row-name">${esc(app.name)}</div><div class="row-date">${esc(app.uploadedAt || '')}</div><div class="row-size">${app.favorite ? icon('star',16) : ''}</div>
        <div class="row-actions"><button class="btn-row-action btn-more" title="${esc(t('options'))}">${icon('more_vert',17)}</button></div>`;
    row.addEventListener('dblclick', () => openSpecialFolder(app));
    row.addEventListener('click', event => {
        if (activeLibraryView === 'trash' && !event.target.closest('.btn-row-action')) toggleSelection(app);
    });
    row.querySelector('.btn-more').addEventListener('click', event => { event.stopPropagation(); showCtx(event, app); });
    row.addEventListener('contextmenu', event => showCtx(event, app));
    return row;
}

function makeDriveFolderCard(name) {
    const fp = currentPath==='/' ? '/' + name : currentPath + '/' + name;
    const explicitFolders = allApps.filter(a => a.type === 'folder' && (a.path||'/') === currentPath && a.name === name);
    const explicit = explicitFolders[0];
    const folderObj = explicit || { name, threadId:'folder_implicit_' + name, type:'folder', path:currentPath, folderColor:TYPE_COLOR.folder };
    const color = folderObj.folderColor || TYPE_COLOR.folder;
    const card = document.createElement('div');
    card.className = 'file-card folder-card';
    card.setAttribute('role','button');
    card.setAttribute('tabindex','0');
    card.setAttribute('aria-label', t('openFolder', { name }));
    card.dataset.path = fp;
    card.dataset.dropPath = fp;
    card.draggable = false;
    if (folderObj.metadataMessageId) {
        card.dataset.key = itemKey(folderObj);
        card.setAttribute('aria-selected', selectedKeys.has(itemKey(folderObj)) ? 'true' : 'false');
        card.classList.toggle('selected', selectedKeys.has(itemKey(folderObj)));
    }
    card.style.setProperty('--folder-color', color);
    const folderIcon = folderObj.deviceType === 'phone' ? 'smartphone' : folderObj.deviceType === 'pc' ? 'computer' : 'folder';
    card.innerHTML = `<div class="folder-icon">${icon(folderIcon,25,color)}</div>
        <span class="folder-name" title="${esc(name)}">${esc(truncate(name,34))}</span>
        ${folderObj.favorite ? `<span class="item-favorite" title="${esc(t('removeFavorite'))}">${icon('star',16)}</span>` : ''}
        <button class="btn-more" aria-label="${esc(t('options'))}">${icon('more_vert',16)}</button>`;
    card.addEventListener('click', e => {
        if (shouldSuppressItemClick(e)) return;
        if (e.target.closest('.btn-more')) return;
        if ((e.ctrlKey || e.metaKey || e.shiftKey) && folderObj.metadataMessageId) { toggleSelection(folderObj); return; }
        navigate(fp);
    });
    card.addEventListener('keydown', e => {
        if (e.key === ' ') { e.preventDefault(); if (folderObj.metadataMessageId) toggleSelection(folderObj); return; }
        if (e.key === 'Enter') { e.preventDefault(); navigate(fp); }
    });
    card.querySelector('.btn-more').addEventListener('click', e => { e.stopPropagation(); showCtx(e, folderObj); });
    card.addEventListener('contextmenu', e => showCtx(e, folderObj));
    bindInternalItemDrag(card, folderObj);
    card.addEventListener('dragover', e => {
        if (!dragMoveKeys.length) return;
        e.preventDefault();
        card.classList.add('drop-target');
    });
    card.addEventListener('dragleave', () => card.classList.remove('drop-target'));
    card.addEventListener('drop', e => {
        e.preventDefault();
        card.classList.remove('drop-target');
        const ids = dragMoveKeys.length ? dragMoveKeys : safeParseJson(e.dataTransfer.getData('text/plain'), []);
        moveIdsToPath(ids, fp);
    });
    return card;
}

function makeDriveFileCard(app) {
    const type = fileType(app.name), clr = TYPE_COLOR[type] || TYPE_COLOR.generic;
    const card = document.createElement('div');
    card.className = 'file-card';
    card.setAttribute('role','option');
    card.setAttribute('tabindex','0');
    card.setAttribute('aria-selected', selectedKeys.has(itemKey(app)) ? 'true' : 'false');
    card.setAttribute('aria-label', t('openPreview', { name:app.name }) + ', ' + fmtSize(app.sizeBytes));
    card.dataset.key = itemKey(app);
    card.draggable = false;
    card.classList.toggle('selected', selectedKeys.has(itemKey(app)));
    const isThumbable = type === 'image' || type === 'video';

    card.innerHTML = `<div class="card-file-header">
            <span class="card-file-type">${icon(fileIcon(type),17,clr)}</span>
            <span class="card-name" title="${esc(app.name)}">${esc(app.name)}</span>
            <button class="btn-more" aria-label="${esc(t('options'))}">${icon('more_vert',16)}</button>
        </div>
        <div class="card-media">
            ${isThumbable
                ? `<div class="card-preview" data-thumb="${esc(fileRequestId(app))}">${icon(fileIcon(type),48,clr)}</div>`
                : `<div class="card-preview">${icon(fileIcon(type),48,clr)}</div>`}
            ${app.favorite ? `<span class="item-favorite card-favorite" title="${esc(t('removeFavorite'))}">${icon('star',18)}</span>` : ''}
        </div>`;

    if (isThumbable) bindThumbnailPreview(card, app, type, clr);
    card.addEventListener('click', e => {
        if (shouldSuppressItemClick(e)) return;
        if (e.target.closest('.btn-more')) return;
        toggleSelection(app);
    });
    card.addEventListener('dblclick', e => {
        if (shouldSuppressItemClick(e)) return;
        if (e.target.closest('.btn-more')) return;
        if (settings.previewEnabled && canPreview(app.name)) openPreview(app);
    });
    card.addEventListener('keydown', e => {
        if (e.target.closest('.btn-more')) return;
        if (e.key === ' ') { e.preventDefault(); toggleSelection(app); }
        if (e.key === 'Enter' && settings.previewEnabled && canPreview(app.name)) openPreview(app);
    });
    bindInternalItemDrag(card, app);
    card.querySelector('.btn-more').addEventListener('click', e => { e.stopPropagation(); showCtx(e, app); });
    card.addEventListener('contextmenu', e => showCtx(e, app));
    return card;
}

function makeListHeader() {
    const h=document.createElement('div'); h.className='list-header';
    h.innerHTML=`<div></div><div>Nome</div><div>Data</div><div>Tamanho</div><div></div>`; return h;
}
function makeFolderRow(name) {
    const fp=currentPath==='/'?'/'+name:currentPath+'/'+name;
    const explicit=allApps.find(a=>a.type==='folder'&&(a.path||'/')=== currentPath&&a.name===name);
    const folderColor=(explicit&&explicit.folderColor)||TYPE_COLOR.folder;
    const row=document.createElement('div'); row.className='file-row folder-row';
    row.style.setProperty('--folder-color', folderColor);
    row.dataset.dropPath = fp;
    row.draggable = false;
    row.setAttribute('tabindex','0');
    row.setAttribute('role','button');
    row.setAttribute('aria-label', t('openFolder', { name }));
    const folderObj=explicit||{name,threadId:'folder_implicit_'+name,type:'folder',path:currentPath};
    if (explicit) {
        row.dataset.key = itemKey(explicit);
        row.setAttribute('aria-selected', selectedKeys.has(itemKey(explicit)) ? 'true' : 'false');
        row.classList.toggle('selected', selectedKeys.has(itemKey(explicit)));
    }
    row.innerHTML=`<div class="row-icon">${icon('folder',21,folderColor)}</div>
        <div class="row-name" title="${esc(name)}">${esc(name)}</div>
        <div class="row-date">—</div><div class="row-size">—</div>
        <div class="row-actions">
            <button class="btn-row-action" title="Baixar">${icon('download',17)}</button>
            <button class="btn-row-action" title="Mover">${icon('drive_file_move',17)}</button>
            ${explicit?`<button class="btn-row-action btn-danger-sm" title="Apagar">${icon('delete',17)}</button>`:''}
        </div>`;
    row.addEventListener('click', e=>{
        if (shouldSuppressItemClick(e)) return;
        if(e.target.closest('.btn-row-action')) return;
        if ((e.ctrlKey || e.metaKey || e.shiftKey) && explicit) { toggleSelection(explicit); return; }
        navigate(fp);
    });
    row.addEventListener('keydown', e=>{
        if(e.key===' '){ e.preventDefault(); if (explicit) toggleSelection(explicit); return; }
        if(e.key==='Enter'){ e.preventDefault(); navigate(fp); }
    });
    const [dlBtn, mvBtn] = row.querySelectorAll('.btn-row-action');
    bindInternalItemDrag(row, folderObj);
    row.addEventListener('dragover', e => {
        if (!dragMoveKeys.length) return;
        e.preventDefault();
        row.classList.add('drop-target');
    });
    row.addEventListener('dragleave', () => row.classList.remove('drop-target'));
    row.addEventListener('drop', e => {
        e.preventDefault();
        row.classList.remove('drop-target');
        const ids = dragMoveKeys.length ? dragMoveKeys : safeParseJson(e.dataTransfer.getData('text/plain'), []);
        moveIdsToPath(ids, fp);
    });
    dlBtn.addEventListener('click',e=>{ e.stopPropagation(); window.bridge.startDownload(folderObj.threadId,folderObj.name); });
    mvBtn.addEventListener('click',e=>{ e.stopPropagation(); if(explicit) openMoveModal(explicit); });
    mvBtn.classList.toggle('hidden', !!explicit && isTrashApp(explicit));
    row.addEventListener('contextmenu', e => showCtx(e, folderObj));
    if (explicit) {
        const delBtn=row.querySelectorAll('.btn-row-action')[2];
        if (delBtn) delBtn.addEventListener('click',e=>{ e.stopPropagation();
            requestDelete([explicit], isTrashApp(explicit));
        });
    }
    return row;
}
function makeFileRow(app) {
    const type=fileType(app.name), clr=TYPE_COLOR[type]||TYPE_COLOR.generic;
    const row=document.createElement('div'); row.className='file-row';
    row.setAttribute('tabindex','0');
    row.setAttribute('role','option');
    row.setAttribute('aria-selected', selectedKeys.has(itemKey(app)) ? 'true' : 'false');
    row.setAttribute('aria-label', t('openPreview', { name:app.name }) + ', ' + fmtSize(app.sizeBytes));
    row.dataset.key = itemKey(app);
    row.draggable = false;
    row.classList.toggle('selected', selectedKeys.has(itemKey(app)));
    row.innerHTML=`<div class="row-icon">${icon(fileIcon(type),21,clr)}</div>
        <div class="row-name" title="${esc(app.name)}">${esc(app.name)}</div>
        <div class="row-date">${esc(app.uploadedAt||'—')}</div>
        <div class="row-size">${fmtSize(app.sizeBytes)}</div>
        <div class="row-actions">
            <button class="btn-row-action" title="Baixar">${icon('download',17)}</button>
            <button class="btn-row-action" title="Mover">${icon('drive_file_move',17)}</button>
            <button class="btn-row-action btn-danger-sm" title="Apagar">${icon('delete',17)}</button>
        </div>`;
    row.addEventListener('click', e=>{
        if (shouldSuppressItemClick(e)) return;
        if (e.target.closest('.btn-row-action')) return;
        toggleSelection(app);
    });
    row.addEventListener('dblclick', e=>{
        if (shouldSuppressItemClick(e)) return;
        if (e.target.closest('.btn-row-action')) return;
        if (settings.previewEnabled && canPreview(app.name)) openPreview(app);
    });
    row.addEventListener('keydown', e=>{
        if (e.target.closest('.btn-row-action')) return;
        if (e.key===' ') { e.preventDefault(); toggleSelection(app); }
        if (e.key==='Enter' && settings.previewEnabled && canPreview(app.name)) openPreview(app);
    });
    bindInternalItemDrag(row, app);
    const [dl,mv,del]=row.querySelectorAll('.btn-row-action');
    mv.classList.toggle('hidden', isTrashApp(app));
    del.title = t(isTrashApp(app) ? 'permanentDelete' : 'moveToTrash');
    dl.addEventListener('click',  e=>{ e.stopPropagation(); window.bridge.startDownload(fileRequestId(app),app.name); });
    mv.addEventListener('click',  e=>{ e.stopPropagation(); openMoveModal(app); });
    del.addEventListener('click', e=>{ e.stopPropagation();
        requestDelete([app], isTrashApp(app));
    });
    row.addEventListener('contextmenu', e => showCtx(e, app));
    return row;
}

// ─── Tipos e ícones ───────────────────────────────────────────────────────────
function itemKey(app) { return app && (app.metadataMessageId || app.fileId || app.folderId || app.threadId || app.name); }
function appsForActiveView() {
    if (activeLibraryView === 'favorites') return specialItems.filter(app => !isTrashApp(app));
    if (activeLibraryView === 'devices' && currentPath === '/@synchronized') return deviceItems;
    return allApps.filter(app => isTrashApp(app) === (activeLibraryView === 'trash'));
}
function isTrashApp(app) {
    const path = app.path || '/';
    if (path === '/@trash' || path.startsWith('/@trash/')) return true;
    if (trashParentSource !== allApps) {
        trashParentSource = allApps;
        trashFolderParents = new Map(allApps.filter(entry => entry.type === 'folder' && entry.folderId)
            .map(entry => [entry.folderId, entry.parentFolderId]));
    }
    let parent = app.parentFolderId;
    const visited = new Set();
    while (parent && !visited.has(parent)) {
        if (parent === 'trash') return true;
        visited.add(parent);
        parent = trashFolderParents.get(parent);
    }
    return false;
}
function getSelectedApps() {
    if (!selectedKeys.size) return [];
    selectionEntries ??= new Map(appsForActiveView().filter(app => app.metadataMessageId).map(app => [itemKey(app), app]));
    return [...selectedKeys].map(key => selectionEntries.get(key)).filter(Boolean);
}
function focusedFileApp() {
    const focused = document.activeElement && document.activeElement.closest
        ? document.activeElement.closest('[data-key]')
        : null;
    if (!focused) return null;
    return appsForActiveView().find(a => itemKey(a) === focused.dataset.key && a.metadataMessageId) || null;
}
function updateSelectionUI() {
    const selectedApps = getSelectedApps();
    if (selectedApps.length !== selectedKeys.size) selectedKeys = new Set(selectedApps.map(itemKey));
    $('main-area').querySelectorAll('[data-key]').forEach(el => {
        const selected = selectedKeys.has(el.dataset.key);
        el.classList.toggle('selected', selected);
        const value = String(selected);
        if (el.hasAttribute('aria-selected') && el.getAttribute('aria-selected') !== value)
            el.setAttribute('aria-selected', value);
    });
    const bar = $('selection-bar');
    const count = selectedApps.length;
    bar.classList.toggle('hidden', count === 0);
    $('selection-count').textContent = t('selectedCount', { count });
    $('sel-delete-text').textContent = t(activeLibraryView === 'trash' ? 'permanentDelete' : 'moveToTrash');
    $('sel-restore').classList.toggle('hidden', !count || selectedApps.some(app => !isTrashApp(app)));
}
function clearSelection() {
    selectedKeys.clear();
    updateSelectionUI();
}

function resetWorkspaceSelection() {
    stopWorkspacePointerGestures();
    selectionEntries = null;
    clearSelection();
}
function toggleSelection(app) {
    const key = itemKey(app);
    if (!key || !app.metadataMessageId) return;
    if (selectedKeys.has(key)) selectedKeys.delete(key);
    else selectedKeys.add(key);
    updateSelectionUI();
}
function canUseGlobalShortcut(e) {
    const target = e.target || document.activeElement;
    if (target && target.id === 'search-input' && !target.value && !$('main-area').classList.contains('hidden')) return true;
    return !target || !target.closest('input,textarea,select,[contenteditable="true"],.markdown-editor-page,.markdown-raw-editor,.preview-pdf-doc,.pdfjs-text-layer');
}
function selectableAppsInCurrentView() {
    const source = appsForActiveView();
    if (activeLibraryView === 'favorites' || (activeLibraryView === 'devices' && currentPath === '/@synchronized')) {
        return source.filter(a => a.metadataMessageId);
    }
    const files = filesAt(source, currentPath).filter(a => a.metadataMessageId);
    const folders = source.filter(a => a.metadataMessageId && a.type === 'folder' && belongsToPath(a, currentPath));
    return [...folders, ...files];
}
function selectAllCurrentView() {
    selectableAppsInCurrentView().forEach(app => {
        const key = itemKey(app);
        if (key) selectedKeys.add(key);
    });
    updateSelectionUI();
}
function startCardDrag(e, app) {
    if (isTrashApp(app)) { e.preventDefault(); return; }
    if (!app.metadataMessageId) { e.preventDefault(); return; }
    const key = itemKey(app);
    if (!selectedKeys.has(key)) {
        selectedKeys.clear();
        selectedKeys.add(key);
        updateSelectionUI();
    }
    const items = getSelectedApps();
    dragMoveKeys = items.map(a => a.metadataMessageId);
    e.dataTransfer.effectAllowed = 'move';
    e.dataTransfer.setData('text/plain', JSON.stringify(dragMoveKeys));
    document.body.classList.add('dragging-items');
    document.querySelectorAll('[data-key]').forEach(el => {
        if (selectedKeys.has(el.dataset.key)) el.classList.add('dragging-source');
    });
    const ghost = makeDragGhost(items);
    document.body.appendChild(ghost);
    if (e.dataTransfer.setDragImage) e.dataTransfer.setDragImage(ghost, 28, 24);
    setTimeout(() => ghost.remove(), 0);
}
function makeDragGhost(items) {
    const first = items[0] || {};
    const type = fileType(first.name || '');
    const clr = first.type === 'folder' ? (first.folderColor || TYPE_COLOR.folder) : (TYPE_COLOR[type] || TYPE_COLOR.generic);
    const label = items.length > 1 ? t('selectedCount', { count:items.length }) : truncate(first.name || '', 30);
    const ghost = document.createElement('div');
    ghost.className = 'drag-ghost';
    ghost.innerHTML = `<span class="drag-ghost-icon">${icon(first.type === 'folder' ? 'folder' : fileIcon(type), 19, clr)}</span>
        <span class="drag-ghost-name">${esc(label)}</span>
        ${items.length > 1 ? `<span class="drag-ghost-count">${items.length}</span>` : ''}`;
    ghost.style.position = 'fixed';
    ghost.style.left = '-1200px';
    ghost.style.top = '-1200px';
    return ghost;
}
function clearDragState() {
    dragMoveKeys = [];
    document.body.classList.remove('dragging-items');
    document.querySelectorAll('.drop-target').forEach(el => el.classList.remove('drop-target'));
    document.querySelectorAll('.root-drop-target').forEach(el => el.classList.remove('root-drop-target'));
    document.querySelectorAll('.dragging-source').forEach(el => el.classList.remove('dragging-source'));
}
function moveIdsToPath(ids, path) {
    if (path === '/@trash' || path.startsWith('/@trash/')) return;
    const cleanIds = (ids || []).filter(Boolean).filter(id => {
        const app = allApps.find(a => a.metadataMessageId === id);
        if (!app || isTrashApp(app) || (app.path || '/') === path) return false;
        if (app.type !== 'folder') return true;
        const source = (app.path === '/' ? '/' : app.path + '/') + app.name;
        return path !== source && !path.startsWith(source + '/');
    });
    if (!cleanIds.length) return;
    window.bridge.moveItems(JSON.stringify(cleanIds), path);
    clearDragState();
    clearSelection();
}
function downloadSelected() {
    getSelectedApps().forEach(app => window.bridge.startDownload(fileRequestId(app), app.name));
    clearSelection();
}
function deleteSelected(permanently = false) {
    const items = getSelectedApps();
    requestDelete(items, permanently === true);
}
function requestDelete(items, permanently = false) {
    if (!items.length) return;
    if (!permanently && items.some(isTrashApp)) { setStatus(t('alreadyTrashed'), false); return; }
    askConfirm(permanently ? deleteConfirmTitle(items) : t('trashConfirmTitle'),
        permanently ? deleteConfirmMessage(items) : t('trashConfirmMessage', { count:items.length }),
        () => {
            window.bridge.deleteItems(JSON.stringify(items.map(app => app.metadataMessageId).filter(Boolean)), permanently);
            clearSelection();
        }, permanently ? 'permanentDelete' : 'moveToTrash');
}
function restoreItems(items) {
    const ids = items.filter(app => isTrashApp(app) && app.metadataMessageId).map(app => app.metadataMessageId);
    if (!ids.length) return;
    window.bridge.restoreItems(JSON.stringify(ids));
    clearSelection();
}
function safeParseJson(text, fallback) {
    try { return JSON.parse(text); } catch (_) { return fallback; }
}

function renderMarkdownPreview(markdown) {
    const wrap = document.createElement('div');
    wrap.className = 'markdown-preview-doc';
    const page = document.createElement('article');
    page.className = 'markdown-preview-page';
    const source = String(markdown || '');
    const excerpt = source.split(/\r?\n/).slice(0, 40).join('\n').slice(0, 6000);
    page.innerHTML = markdownToHtml(excerpt) || '<p></p>';
    wrap.appendChild(page);
    const actions = document.createElement('div');
    actions.className = 'markdown-preview-actions';
    const more = document.createElement('button');
    more.type = 'button';
    more.className = 'btn-primary markdown-preview-more';
    more.innerHTML = icon('edit_note', 17) + '<span>' + esc(t('markdownSeeMore')) + '</span>';
    more.addEventListener('click', () => {
        const app = previewAppRef;
        if (app) openMarkdownEditor(app);
    });
    actions.appendChild(more);
    wrap.appendChild(actions);
    return wrap;
}

function renderDocumentPreview(data) {
    const model = safeParseJson(data, null);
    if (model && Array.isArray(model.pages)) {
        const wrap = document.createElement('div');
        wrap.className = 'document-preview-pages';
        const formatClass = 'document-page-' + String(model.format || 'document').toLowerCase().replace(/[^a-z0-9_-]/g, '');
        model.pages.forEach((html, index) => {
            const page = document.createElement('article');
            page.className = 'document-page';
            page.classList.add(formatClass);
            page.dataset.page = String(index + 1);
            page.innerHTML = html || '<p></p>';
            wrap.appendChild(page);
        });
        return wrap;
    }
    const doc = document.createElement('div');
    doc.className = 'preview-document';
    doc.textContent = data;
    return doc;
}

function renderArchivePreview(data, archiveName = '') {
    const model = safeParseJson(data, {});
    const archiveRootName = archiveName || model.name || t('archiveTitle');
    const wrap = document.createElement('div');
    wrap.className = 'preview-archive';

    const header = document.createElement('div');
    header.className = 'archive-header';
    const format = (model.format || 'ZIP').toString().toUpperCase();
    header.innerHTML = `<div class="archive-title">${icon('folder_zip', 34, TYPE_COLOR.archive)}<div>
            <strong>${esc(t('archiveTitle'))}</strong>
            <span>${esc(format)}${model.engine ? ' / ' + esc(String(model.engine).toUpperCase()) : ''}</span>
        </div></div>
        <div class="archive-chips">
            <span>${esc(fmtSize(model.sizeBytes || 0))}</span>
            <span>${esc(t('archiveItems', { count:model.total || 0 }))}</span>
        </div>`;
    wrap.appendChild(header);

    if (model.tooLarge) {
        const msg = document.createElement('p');
        msg.className = 'archive-message';
        msg.textContent = t('archiveTooLarge', { size:fmtSize(model.sizeBytes || 0) });
        wrap.appendChild(msg);
        return wrap;
    }
    if (model.unsupportedArchive) {
        const msg = document.createElement('p');
        msg.className = 'archive-message';
        msg.textContent = t('archiveUnsupported');
        wrap.appendChild(msg);
        return wrap;
    }
    if (model.error) {
        const msg = document.createElement('p');
        msg.className = 'archive-message';
        msg.textContent = model.error;
        wrap.appendChild(msg);
        return wrap;
    }

    const entries = Array.isArray(model.entries) ? model.entries : [];
    const tree = buildArchiveTree(entries);
    let folderPath = [];

    const body = document.createElement('div');
    body.className = 'archive-body';
    setupMomentumScroll(body, { multiplier:1.08, friction:0.88, maxVelocity:150 });
    const crumbs = document.createElement('div');
    crumbs.className = 'archive-breadcrumbs';
    const summary = document.createElement('div');
    summary.className = 'archive-summary';
    const list = document.createElement('div');
    list.className = 'archive-list';

    body.appendChild(crumbs);
    body.appendChild(summary);
    body.appendChild(list);
    wrap.appendChild(body);

    const renderFolder = () => {
        const node = archiveNodeAt(tree, folderPath);
        const children = archiveChildren(node);
        renderArchiveBreadcrumbs(crumbs, folderPath, archiveRootName, nextPath => {
            folderPath = nextPath;
            renderFolder();
            if (body._stopMomentumScroll) body._stopMomentumScroll();
            body.scrollTop = 0;
        });
        summary.textContent = children.length
            ? t('archiveShowing', { shown:children.length, total:children.length })
            : t('archiveEmpty');
        list.innerHTML = '';
        children.forEach(entry => {
            list.appendChild(makeArchiveRow(entry, nextPath => {
                folderPath = nextPath;
                renderFolder();
                if (body._stopMomentumScroll) body._stopMomentumScroll();
                body.scrollTop = 0;
            }));
        });
    };
    renderFolder();
    return wrap;
}

function makeArchiveRow(entry, onOpenFolder) {
        const row = document.createElement('div');
        row.className = 'archive-row' + (entry.directory ? ' archive-folder' : '');
        row.setAttribute('role', entry.directory ? 'button' : 'listitem');
        row.setAttribute('tabindex', entry.directory ? '0' : '-1');
        const type = entry.directory ? 'folder' : fileType(entry.name || '');
        const clr = entry.directory ? TYPE_COLOR.folder : (TYPE_COLOR[type] || TYPE_COLOR.generic);
        row.innerHTML = `<span class="archive-row-icon">${icon(entry.directory ? 'folder' : fileIcon(type), 18, clr)}</span>
            <span class="archive-row-name" title="${esc(entry.path || entry.name || '')}">
                <span class="archive-base-name">${esc(entry.name || '')}</span>
            </span>
            <span class="archive-row-size">${entry.directory ? '' : fmtSize(entry.size)}</span>`;
        if (entry.directory) {
            const open = () => onOpenFolder(entry.path.split('/').filter(Boolean));
            row.addEventListener('click', open);
            row.addEventListener('keydown', e => {
                if (e.key === 'Enter' || e.key === ' ') {
                    e.preventDefault();
                    open();
                }
            });
        }
        return row;
}

function buildArchiveTree(entries) {
    const root = archiveNode('', '', true);
    entries.forEach(entry => {
        const clean = normalizeArchivePath(entry && entry.name);
        if (!clean) return;
        const parts = clean.split('/').filter(Boolean);
        let node = root;
        parts.forEach((part, index) => {
            const last = index === parts.length - 1;
            const isDirectory = !last || !!entry.directory;
            const path = node.path ? node.path + '/' + part : part;
            let child = node.children.get(part);
            if (!child) {
                child = archiveNode(part, path, isDirectory);
                node.children.set(part, child);
            }
            if (isDirectory) {
                child.directory = true;
            } else {
                if (!child.children.size) child.directory = false;
                child.size = Number(entry.size) || 0;
            }
            node = child;
        });
    });
    return root;
}

function archiveNode(name, path, directory) {
    return { name, path, directory, size:0, children:new Map() };
}

function archiveNodeAt(root, pathParts) {
    let node = root;
    pathParts.forEach(part => {
        if (node.children.has(part)) node = node.children.get(part);
    });
    return node;
}

function archiveChildren(node) {
    return Array.from(node.children.values()).sort((a, b) => {
        if (a.directory !== b.directory) return a.directory ? -1 : 1;
        return a.name.localeCompare(b.name, undefined, { numeric:true, sensitivity:'base' });
    });
}

function normalizeArchivePath(path) {
    return String(path || '').replace(/\\/g, '/').replace(/^\/+/g, '').replace(/\/+$/g, '');
}

function renderArchiveBreadcrumbs(el, pathParts, archiveName, onNavigate) {
    el.innerHTML = '';
    const root = document.createElement('button');
    root.className = 'archive-crumb archive-crumb-root' + (!pathParts.length ? ' active' : '');
    root.textContent = archiveName || t('archiveTitle');
    root.title = archiveName || t('archiveTitle');
    root.addEventListener('click', () => onNavigate([]));
    el.appendChild(root);
    pathParts.forEach((part, index) => {
        const sep = document.createElement('span');
        sep.className = 'archive-crumb-sep';
        sep.textContent = '/';
        el.appendChild(sep);
        const btn = document.createElement('button');
        btn.className = 'archive-crumb' + (index === pathParts.length - 1 ? ' active' : '');
        btn.textContent = part;
        btn.title = part;
        btn.addEventListener('click', () => onNavigate(pathParts.slice(0, index + 1)));
        el.appendChild(btn);
    });
}

function fileType(name) {
    if(!name) return 'generic';
    const e=name.split('.').pop().toLowerCase();
    if(['jpg','jpeg','jpe','jfif','png','gif','bmp','dib','webp','wbmp','tiff','tif','svg','heic','heif','avif','jxl','ico','cur','tga'].includes(e)) return 'image';
    if(['mp4','m4v','mov','qt','webm','mkv','avi','3gp','3g2','wmv','flv','mpg','mpeg','mpe','m2v','vob','mts','m2ts','ogv'].includes(e))  return 'video';
    if(['mp3','flac','wav','ogg','aac','m4a'].includes(e))                     return 'audio';
    if(e==='pdf')                                                              return 'pdf';
    if(['md','markdown'].includes(e))                                          return 'markdown';
    if(['doc','docx','odt','rtf','txt'].includes(e))                           return 'document';
    if(['xls','xlsx','ods','csv'].includes(e))                                 return 'spreadsheet';
    if(['ppt','pptx','odp'].includes(e))                                       return 'presentation';
    if(['zip','zipx','jar','war','ear','apk','cbz','epub','xpi','7z','rar','tar','gz','tgz','bz2','bzip2','xz','txz','zst','lzma','cab','iso','arj','lzh','wim','dmg','deb','rpm'].includes(e)) return 'archive';
    if(['js','ts','jsx','tsx','html','css','py','java','cpp','c','cs','go',
        'rs','php','rb','swift','kt','json','xml','yaml','yml','sh','bat','ini','cfg'].includes(e)) return 'code';
    return 'generic';
}
function fileIcon(t) {
    return {image:'image',video:'movie',audio:'audio_file',pdf:'picture_as_pdf',
        markdown:'edit_note',document:'description',spreadsheet:'grid_on',presentation:'slideshow',
        archive:'folder_zip',code:'code',generic:'insert_drive_file'}[t]||'insert_drive_file';
}
function fmtSize(b) {
    b=Number(b); if(!Number.isFinite(b)||b<=0) return '0 B'; if(b<1024) return b+' B';
    if(b<1048576) return (b/1024).toFixed(0)+' KB';
    if(b<1073741824) return (b/1048576).toFixed(1)+' MB';
    if(b<1099511627776) return (b/1073741824).toFixed(2)+' GB';
    return (b/1099511627776).toFixed(2)+' TB';
}
function truncate(s,n){ return s&&s.length>n?s.slice(0,n)+'…':s; }
function esc(s){
    if(!s) return '';
    return String(s).replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;').replace(/'/g,'&#39;');
}







