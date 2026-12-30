using Microsoft.Web.WebView2.Core;
using Organessonium.Bridge;
using Organessonium.Services;
using System.Diagnostics;
using System.Text.Json;

namespace Organessonium.NetworkTests;

internal static partial class Program
{
    private static Task<TestOutcome> UploadCardsHiddenBrowserAsync() => OnHiddenDispatcherAsync(async () =>
    {
        var directory = Directory.CreateTempSubdirectory("organessonium-upload-cards-");
        var host = CreateWindowEx(0, "STATIC", "", 0, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        CoreWebView2Controller? controller = null;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, directory.CreateSubdirectory("browser").FullName);
            controller = await environment.CreateCoreWebView2ControllerAsync(host);
            controller.IsVisible = true;
            controller.Bounds = new System.Drawing.Rectangle(0, 0, 1280, 800);
            var web = directory.CreateSubdirectory("web");
            var assembly = typeof(AppRegistry).Assembly;
            foreach (var resource in assembly.GetManifestResourceNames().Where(name => name.StartsWith("web/", StringComparison.Ordinal)))
            {
                var path = Path.Combine(web.FullName, resource[4..].Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var input = assembly.GetManifestResourceStream(resource)!;
                await using var output = File.Create(path); await input.CopyToAsync(output);
            }
            var view = controller.CoreWebView2;
            view.SetVirtualHostNameToFolderMapping("organessonium.local", web.FullName, CoreWebView2HostResourceAccessKind.Allow);
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            view.NavigationCompleted += (_, _) => loaded.TrySetResult();
            view.Navigate("https://organessonium.local/index.html");
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await view.ExecuteScriptAsync("""
                window.__errors=[];window.addEventListener('error',e=>window.__errors.push(e.message));
                window.__organessoniumSettings={previewEnabled:true,theme:'dark',animationsEnabled:false,language:'pt-BR'};
                window.onBridgeReady();
                window.__items=Array.from({length:24},(_,i)=>({name:'Foto-'+String(i).padStart(2,'0')+'.jpg',
                    fileId:'file-'+i,threadId:'thread-'+i,metadataMessageId:'meta-'+i,type:'file',sizeBytes:4096,path:'/',parentFolderId:'root'}));
                window.__items.push({name:'Fotos',folderId:'photos',type:'folder',path:'/',parentFolderId:'root'});
                window.__items.push({name:'Dentro.jpg',fileId:'inside',threadId:'inside',metadataMessageId:'inside-meta',type:'file',sizeBytes:1024,path:'/Fotos',parentFolderId:'photos'});
                window.__items[0].name='Foto-00.HEIC';window.__items[1].name='Video-01.MOV';window.__items[2].name='Foto-02.AVIF';
                window._thumbs={'thread-0':'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a9r8AAAAASUVORK5CYII='};
                window._onAppsLoaded(window.__items);
                window._onLibraryStatistics({fileCount:25,folderCount:1,totalBytes:99328});
                window.__summary=[document.getElementById('storage-used')?.textContent,serverItemCount.textContent,storageDisp.textContent];
                window._opsUploadBatch('media-types',['Foto.HEIC','Video.MOV','Foto.AVIF'],[1,1,1]);
                """);
            // Wait for initial image decoding and the first viewport observer notification.
            await Task.Delay(200);
            await view.ExecuteScriptAsync("""
                window.__card=document.querySelector('[data-key="meta-0"]');
                window.__folder=document.querySelector('.folders-grid .folder-card');
                window.__image=window.__card.querySelector('img');window.__card.click();
                window.__removals=0;
                window.__observer=new MutationObserver(records=>records.forEach(r=>r.removedNodes.forEach(n=>{
                    if(n===window.__card||n.contains?.(window.__card))window.__removals++;
                })));
                window.__observer.observe(document.getElementById('files-grid'),{childList:true,subtree:true});
                for(let i=0;i<20;i++){
                    window.__items.push({name:'Novo-'+i+'.bin',fileId:'new-'+i,threadId:'new-'+i,metadataMessageId:'new-meta-'+i,type:'file',sizeBytes:1,path:'/',parentFolderId:'root'});
                    window._onAppsBatch(JSON.parse(JSON.stringify(window.__items)));
                }
                window._onAppsBatch(window.__items.slice(0,26)); // A late completion snapshot must not remove newer cards.
                """);
            await Task.Delay(150);
            async Task Check(string script, string message) => RequireSync(await view.ExecuteScriptAsync(script) == "true", message);
            Console.WriteLine("Upload summary continuity: " + await view.ExecuteScriptAsync("JSON.stringify({files:document.querySelectorAll('#files-grid .file-card:not(.folder-card)').length,items:serverItemCount.textContent,bytes:storageDisp.textContent,previous:window.__summary})"));
            await Check("serverItemCount.textContent===window.__summary[1]&&storageDisp.textContent===window.__summary[2]&&document.querySelectorAll('#files-grid .file-card:not(.folder-card)').length===44",
                "uma conclusão atrasada removeu cards ou zerou o armazenamento/contagem durante o upload");
            await Check("['HEIC','HEIF','AVIF','JXL','TIFF','JFIF','ICO'].every(ext=>fileType('photo.'+ext)==='image')&&['MOV','MTS','M2TS','WMV','OGV','3G2','MPEG'].every(ext=>fileType('video.'+ext)==='video')&&document.querySelector('#op-file-media-types-0 .op-file-icon .transfer-default-icon').textContent==='image'&&document.querySelector('#op-file-media-types-1 .op-file-icon .transfer-default-icon').textContent==='movie'",
                "a interface não classificou as imagens/vídeos ou manteve ícones genéricos nas transferências");
            Console.WriteLine("Upload card continuity: " + await view.ExecuteScriptAsync("JSON.stringify({removals:window.__removals,card:window.__card===document.querySelector('[data-key=\"meta-0\"]'),folder:window.__folder===document.querySelector('.folders-grid .folder-card'),selected:window.__card.classList.contains('selected'),image:window.__image===window.__card.querySelector('img'),decoded:!!window.__image?.naturalWidth,errors:window.__errors})"));
            await Check("window.__removals===0&&window.__card===document.querySelector('[data-key=\"meta-0\"]')&&window.__folder===document.querySelector('.folders-grid .folder-card')&&window.__card.classList.contains('selected')&&window.__image===window.__card.querySelector('img')&&window.__image.complete&&window.__image.naturalWidth>0",
                "atualizar o lote removeu/recriou o card, miniatura, pasta ou seleção");
            await view.ExecuteScriptAsync("setView('list');window.__row=document.querySelector('[data-key=\"meta-0\"]');window._onLocalAppsChanged(JSON.parse(JSON.stringify(window.__items)));");
            await Check("window.__row===document.querySelector('[data-key=\"meta-0\"]')&&window.__row.classList.contains('selected')&&document.querySelectorAll('.file-row').length===45&&document.getElementById('files-grid').children.length===0",
                "a lista perdeu linhas/seleção ou deixou cards duplicados na área oculta");
            await Check("serverItemCount.textContent===window.__summary[1]&&storageDisp.textContent===window.__summary[2]", "uma alteração local zerou o resumo lateral");
            await view.ExecuteScriptAsync("window._onLibraryStatistics({fileCount:45,folderCount:1,totalBytes:99348});");
            await Check("serverItemCount.textContent==='46'&&storageDisp.textContent===fmtSize(99348)", "o resumo não aceitou o agregado atualizado após concluir o lote");
            await view.ExecuteScriptAsync("window.__items=window.__items.filter(a=>a.metadataMessageId!=='new-meta-0');window.__items.find(a=>a.metadataMessageId==='meta-1').name='Renomeada.jpg';window._onAppsLoaded(window.__items);setView('grid');");
            await Check("!document.querySelector('[data-key=\"new-meta-0\"]')&&document.querySelector('[data-key=\"meta-1\"] .card-name').textContent==='Renomeada.jpg'",
                "reconciliação deixou um arquivo removido ou ignorou rename");
            await view.ExecuteScriptAsync("navigate('/Fotos',true,'photos');window._onAppsLoaded(window.__items);window._onFolderLoadState('/Fotos',false);");
            await Check("document.querySelectorAll('.cards-grid .file-card').length===1&&document.querySelector('.card-name').textContent==='Dentro.jpg'&&document.getElementById('empty-state').classList.contains('hidden')",
                "a pasta navegada ficou vazia após atualização");
            await Check("window.__errors.length===0", "erro JavaScript durante atualização da biblioteca");
            await view.ExecuteScriptAsync("window.__items[0].sha256='" + new string('a', 64) + "';openFileDetails(window.__items[0],false);window._onFileInformation(fileDetailsRequest,{entry:window.__items[0],chunkCount:1,storageBytes:4096});");
            await Check("document.querySelector('#file-details-content').textContent.includes('SHA-256')&&document.querySelector('#file-details-content').textContent.includes('" + new string('a', 64) + "')",
                "o checksum não apareceu nas informações do arquivo");
            await view.ExecuteScriptAsync("closeFileDetails();navigate('/Drive/Lembranças de 2024/8ª Mostra Cultural');");
            await Check("Array.from(document.querySelectorAll('#path-crumbs .p-crumb')).every(el=>el.scrollWidth<=el.clientWidth+1)&&document.getElementById('current-folder-name').scrollWidth<=document.getElementById('current-folder-name').clientWidth+1", "o caminho foi reduzido apesar da largura disponível");
            await Check("""
                (() => {
                    const positions=()=>['#current-folder-name','.content-filter-row','#files-grid']
                        .map(selector=>document.querySelector(selector).getBoundingClientRect().top);
                    navigate('/',false,'root'); window._onFolderLoadState('/',false); const root=positions();
                    navigate('/Fotos',false,'photos'); window._onFolderLoadState('/Fotos',false);
                    return root.every((top,index)=>Math.abs(top-positions()[index])<0.01);
                })()
                """, "o título, os filtros ou os cards mudaram de altura ao entrar na pasta");
            await view.ExecuteScriptAsync("""
                window._opsRemove('media-types');
                window._opsAdd('preparing','folder-preparation','Fotos');
                window._opsFolderProgress('preparing',1,4);
                """);
            await Check("$('op-percent-preparing').textContent==='25%'&&$('op-msg-preparing').textContent==='1/4 pastas preparadas'",
                "o painel não mostrou as pastas preparadas antes do envio");
            await view.ExecuteScriptAsync("""
                window._opsRemove('preparing');
                window._opsAdd('failed','download','legado.zip'); window._opsTransferFailure('failed','saved-failure','Falha no metadata');
                window._opsAdd('receiving','download','arquivo.zip');
                window._opsDownloadCheck('receiving','resume',0,6*1024**3,false);
                window._opsDownloadCheck('receiving','resume',3*1024**3,6*1024**3,false);
                """);
            await Check("$('op-check-receiving').textContent==='Partes salvas no disco · 3.00 GB / 6.00 GB lidos'&&!$('op-check-receiving').classList.contains('hidden')&&$('op-speed-receiving').classList.contains('hidden')",
                "a retomada não distinguiu a leitura local dos bytes recebidos pela rede");
            await view.ExecuteScriptAsync("""
                window._opsDownloadCheck('receiving','resume',6*1024**3,6*1024**3,true);
                window._opsTransferMetrics('receiving','download',0,1,6*1024**3+1,12*1024**3,null,1);
                """);
            await Task.Delay(1150);
            await view.ExecuteScriptAsync("window._opsTransferMetrics('receiving','download',0,1,6*1024**3+50*1024**2,12*1024**3,null,50*1024**2);");
            await Check("$('ops-title').textContent.includes('MB/s')&&!$('op-speed-receiving').classList.contains('hidden')&&$('op-check-receiving').classList.contains('hidden')",
                "a linha com falha ocultou a velocidade do download retomado");
            await view.ExecuteScriptAsync("""
                window._opsUploadBatch('sending',['foto.jpg'],[10*1024**2]);
                window._opsTransferMetrics('sending','upload',0,1,0,10*1024**2,0);
                window._opsTransferMetrics('sending','upload',0,1,4*1024**2,10*1024**2,2);
                window._opsAdd('move-ui','move',''); window._opsLibraryProgress('move-ui','move',2,4);
                window._opsAdd('rename-ui','rename','Fotos'); window._opsLibraryProgress('rename-ui','metadata',0,0);
                """);
            await Check("$('ops-title').textContent.includes('↑')&&$('ops-title').textContent.includes('↓')&&$('ops-title').textContent.split('MB/s').length===3", "a transferência simultânea ocultou uma das taxas de rede");
            await Check("$('op-percent-move-ui').textContent==='50%'&&$('op-msg-move-ui').textContent.endsWith('2/4')&&$('op-rename-ui').classList.contains('op-library-indeterminate')", "mover ou renomear não exibiu seu progresso");
            await view.ExecuteScriptAsync("window._opsLibraryProgress('rename-ui','done',0,0);");
            await Check("$('op-percent-rename-ui').textContent==='100%'&&$('op-rename-ui').dataset.opStatus==='done'", "renomear não registrou a confirmação");
            await view.ExecuteScriptAsync("window._opsDownloadCheck('receiving','final',6*1024**3,12*1024**3,false);");
            await Check("$('op-percent-receiving').textContent==='50%'&&$('op-check-receiving').textContent==='6.00 GB / 12.00 GB verificados'&&$('op-eta-receiving').classList.contains('hidden')&&$('op-speed-receiving').classList.contains('hidden')",
                "a conferência final não mostrou seu percentual ou manteve estimativas da rede");
            await view.ExecuteScriptAsync("""
                window.__discarded=[]; window.bridge.discardFailedTransfer=(...args)=>window.__discarded.push(args);
                document.querySelector('#op-failed .op-dismiss').click(); $('confirm-ok').click();
                """);
            await Check("window.__discarded.length===1&&window.__discarded[0].join('/')==='failed/saved-failure'", "o botão da falha não solicitou a remoção confirmada");
            await view.ExecuteScriptAsync("['failed','receiving','sending','move-ui','rename-ui'].forEach(window._opsRemove);");
            await view.ExecuteScriptAsync("""
                window._opsUploadBatch('before-append',['completed.bin','paused.bin'],[1024,1024]);
                window._opsUploadFileProgress('before-append',0,'done',100,'Concluído');
                window._opsUploadFileProgress('before-append',1,'paused',50,'Pausado');
                window._opsUploadBatch('after-append',['new.bin'],[10*1024**2]);
                window._opsTransferMetrics('after-append','upload',0,1,0,10*1024**2,0,0);
                window._opsUploadFileProgress('after-append',0,'active',40,'Enviando');
                window._opsTransferMetrics('after-append','upload',0,1,4*1024**2,10*1024**2,2,4*1024**2);
                """);
            await Check("""
                (() => {const group=$('upload-transfer-group');return group.querySelectorAll('.op-batch').length===2 &&
                    [...group.querySelectorAll('.op-batch-summary')].filter(summary=>getComputedStyle(summary).display!=='none').length===1 &&
                    group.querySelector('[data-upload-count]').textContent==='1/3 concluídos' &&
                    $('ops-title').textContent.startsWith('Enviando 1/3 (2') && $('ops-title').textContent.includes('MB/s');})()
                """, "um novo envio separou a lista ou apagou a velocidade do upload");
            await view.ExecuteScriptAsync("['before-append','after-append'].forEach(window._opsRemove);");
            using (var browserControl = new Microsoft.Web.WebView2.Wpf.WebView2())
            {
                var settingsStore = new SettingsStore(directory.CreateSubdirectory("close-data"));
                var bridge = new WebMessageBridge(browserControl, async script => { await view.ExecuteScriptAsync(script); });
                await using var app = new AppController(new System.Windows.Window(), settingsStore, bridge, _ => Task.CompletedTask);
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(AppController).GetMethod("BeginTransferOperation", flags)!.Invoke(app, ["tray-transfer"]);
                try
                {
                    RequireSync(await app.ConfirmCloseAsync(true).WaitAsync(TimeSpan.FromSeconds(2)) && app.HasTransfersInProgress,
                        "fechar para a bandeja bloqueou ou interrompeu uma transferência ativa");
                    await Check("$('confirm-overlay').classList.contains('hidden')", "fechar para a bandeja exibiu a confirmação");
                    var closing = app.ConfirmCloseAsync(false);
                    await Check("!$('confirm-overlay').classList.contains('hidden')", "o encerramento real perdeu a confirmação");
                    await app.HandleJsonMessageAsync(JsonSerializer.Serialize(new { method = "resolveAppClose", args = new[] { false } }));
                    RequireSync(!await closing.WaitAsync(TimeSpan.FromSeconds(2)), "cancelar a confirmação permitiu encerrar");
                    await view.ExecuteScriptAsync("hideConfirm()");
                }
                finally { typeof(AppController).GetMethod("EndTransferOperation", flags)!.Invoke(app, ["tray-transfer"]); }
            }
            await view.ExecuteScriptAsync("window.__pauseCalls=[];window.bridge.toggleTransferPause=(...args)=>window.__pauseCalls.push(args);window._opsUploadBatch('pause-ui',['foto.jpg']);document.querySelector('#op-file-pause-ui-0 .transfer-pause-toggle').click();window._opsUploadFileProgress('pause-ui',0,'paused',55,'Pausado');window._opsAdd('download-ui','download','foto.jpg');window._opsUpdate('download-ui','paused','Pausado');");
            await Check("window.__pauseCalls.length===1&&document.querySelector('#op-file-pause-ui-0 .transfer-pause-toggle').textContent==='play_arrow'&&document.querySelector('#op-download-ui .transfer-pause-toggle').textContent==='play_arrow'&&document.querySelector('#op-file-pause-ui-0 .transfer-pause-toggle').getAttribute('aria-label').includes('Retomar')", "o controle no ícone não pausou ou não exibiu a retomada");
            await view.ExecuteScriptAsync("window._opsTransferResumed('pause-ui',0)");
            await Check("document.querySelector('#op-file-pause-ui-0').dataset.fileStatus==='queued'&&$('op-file-detail-pause-ui-0').textContent==='Aguardando upload'&&!document.querySelector('#op-file-pause-ui-0 .op-file-progress').classList.contains('active')", "a retomada marcou o arquivo como ativo antes de receber uma vaga");
            await view.ExecuteScriptAsync("window._opsUploadFileProgress('pause-ui',0,'active',56,'Retomando');window._opsTransferResumed('download-ui');window._opsUpdate('download-ui','active','Retomando');");
            await Check("document.querySelector('#op-file-pause-ui-0 .transfer-pause-toggle').textContent==='pause'&&document.querySelector('#op-download-ui .transfer-pause-toggle').textContent==='pause'", "o controle não voltou a permitir pausa");
            await Check("""
                (() => {
                    const pause=document.querySelector('#op-file-pause-ui-0 .transfer-pause-toggle').getBoundingClientRect();
                    const cancel=document.querySelector('#op-file-pause-ui-0 .op-file-cancel').getBoundingClientRect();
                    return pause.width===pause.height&&pause.width===cancel.width;
                })()
                """, "o botão de pausa não é circular como o de cancelar");
            await view.ExecuteScriptAsync("window._opsUploadFileProgress('pause-ui',0,'finalizing',99,'Verificando a versão no servidor...');");
            await Check("document.querySelector('#op-file-pause-ui-0').dataset.fileStatus==='finalizing'&&$('op-file-detail-pause-ui-0').textContent==='Verificando a versão no servidor...'",
                "o painel deve mostrar a conferência da versão depois do envio");
            await view.ExecuteScriptAsync("window._opsUploadFileProgress('pause-ui',0,'waiting',-1,'Aguardando rede...');window._opsUpdate('download-ui','waiting','Aguardando rede...');");
            await Check("document.querySelector('#op-file-pause-ui-0').dataset.fileStatus==='waiting'&&$('op-file-detail-pause-ui-0').textContent==='Aguardando rede...'&&document.querySelector('#op-file-pause-ui-0 .op-file-percent').textContent==='99%'&&$('op-msg-download-ui').textContent==='Aguardando rede...'&&$('op-download-ui').dataset.opStatus==='waiting'",
                "a perda da rede ficou escondida durante a finalização ou apagou o progresso");
            await view.ExecuteScriptAsync("window._opsUploadFileProgress('pause-ui',0,'active',-1,'Retomando upload...');window._opsUpdate('download-ui','active','Retomando download...');");
            await Check("document.querySelector('#op-file-pause-ui-0').dataset.fileStatus==='finalizing'&&$('op-download-ui').dataset.opStatus==='active'",
                "a retomada de rede perdeu a etapa de confirmação do upload ou não reativou o download");
            await view.ExecuteScriptAsync("$('btn-sidebar-new').click()");
            await Check("['sidebar-new-text','sidebar-new-folder-text','sidebar-new-markdown-text','sidebar-upload-files-text','sidebar-upload-folder-text'].map(id=>$(id).textContent).join('|')==='Novo|Pasta|Arquivo de texto (.md)|Upload de arquivos|Upload de pastas'", "o menu Novo não exibiu os nomes solicitados");
            await view.ExecuteScriptAsync("closeSidebarNewMenu();$('preview-overlay').classList.remove('hidden')");
            await Check("""
                (() => ['btn-back','btn-grid','preview-close','preview-dl','ops-toggle','ops-close'].every(id => {
                    const button=$(id), icon=button?.querySelector('.svg-icon');
                    if (!icon) return false;
                    const b=button.getBoundingClientRect(), i=icon.getBoundingClientRect();
                    return b.width>0&&i.width>0&&Math.abs(b.x+b.width/2-i.x-i.width/2)<1&&Math.abs(b.y+b.height/2-i.y-i.height/2)<1;
                }))()
                """, "os ícones da navegação, da prévia ou das transferências ficaram fora do centro");
            await view.ExecuteScriptAsync("$('preview-overlay').classList.add('hidden')");
            await view.ExecuteScriptAsync("navigate('/',false,'root');typeFilter='all';dateFilter='all';sortMode='name-asc';window.__large=Array.from({length:6653},(_,i)=>({type:'file',fileId:'large-'+i,metadataMessageId:'large-meta-'+i,threadId:'large-thread-'+i,name:'Image-'+String(i).padStart(4,'0')+'.jpg',path:'/',parentFolderId:'root',sizeBytes:3000000}));_onAppsLoaded(window.__large);window.__retained=document.querySelector('.cards-grid .file-card');window.__retained.click();window.__burstStart=performance.now();for(let i=0;i<40;i++)_onAppsBatch([{type:'file',fileId:'burst-'+i,metadataMessageId:'burst-meta-'+i,threadId:'burst-thread-'+i,name:'000-new-'+i+'.jpg',path:'/',parentFolderId:'root',sizeBytes:3000000}]);window.__burstMilliseconds=performance.now()-window.__burstStart;");
            await Task.Delay(250);
            await Check("allApps.length===6693&&document.querySelectorAll('.cards-grid .file-card').length===100&&document.querySelectorAll('.cards-grid [data-key^=\"burst-meta-\"]').length===40&&window.__retained.isConnected&&window.__retained.classList.contains('selected')&&window.__burstMilliseconds<1000", "o lote grande bloqueou a interface, não apareceu ou recriou a seleção existente");
            Console.WriteLine("UPLOAD_RENDER_RESULT " + await view.ExecuteScriptAsync("JSON.stringify({files:allApps.length,burstMilliseconds:window.__burstMilliseconds,visibleCards:document.querySelectorAll('.cards-grid .file-card').length})"));
            await view.ExecuteScriptAsync("""
                _opsUploadBatch('interaction',Array(914).fill('image.jpg'));clearSelection();
                window.__main=document.getElementById('main-area');window.__surface=marqueeSurfaceBounds();
                window.__first=document.querySelector('.cards-grid .file-card').getBoundingClientRect();
                __main.dispatchEvent(new PointerEvent('pointerdown',{pointerId:1,isPrimary:true,buttons:1,bubbles:true,button:0,clientX:__surface.left+3,clientY:__surface.top+3}));
                window.__moveStarted=performance.now();
                for(let i=0;i<20;i++){
                    _opsUploadFileProgress('interaction',i%16,'active',i+1,'Enviando');
                    document.dispatchEvent(new PointerEvent('pointermove',{pointerId:1,isPrimary:true,buttons:1,bubbles:true,clientX:__first.right-2,clientY:__first.bottom-2}));
                }
                window.__moveMs=performance.now()-__moveStarted;
                """);
            await Task.Delay(80);
            await Check("window.__moveMs<500&&document.querySelector('.selection-rect').getBoundingClientRect().width>100&&selectedKeys.size>0", "a seleção atrasou durante o upload ou não alcançou os cards");
            Console.WriteLine("SELECTION_RESULT " + await view.ExecuteScriptAsync("JSON.stringify({moveMilliseconds:__moveMs,selected:selectedKeys.size,files:allApps.length})"));
            await view.ExecuteScriptAsync("""
                document.dispatchEvent(new PointerEvent('pointerup',{pointerId:1,isPrimary:true,bubbles:true}));
                window.__navigation=[];window.bridge.setCurrentPath=(...args)=>__navigation.push(args);
                showTrashWorkspace();_onAppsLoaded(allApps);showFilesWorkspace();showTrashWorkspace();
                """);
            await Check("activeLibraryView==='trash'&&trashLoaded&&folderLoadingPath===''&&__navigation.at(-1)[2]===true&&document.querySelectorAll('.file-card').length===0", "a Lixeira vazia perdeu o cache ao voltar para a aba");
            await view.ExecuteScriptAsync("_onFolderIndexReconciled('trash',[{type:'file',fileId:'trash-new',metadataMessageId:'trash-new',name:'Recuperado.jpg',path:'/@trash',parentFolderId:'trash'}])");
            await Check("document.querySelectorAll('.file-card').length===1&&document.querySelector('.file-card').textContent.includes('Recuperado.jpg')", "a reconciliação silenciosa não atualizou a Lixeira aberta");
            await view.ExecuteScriptAsync("_onFolderIndexReconciled('trash',[])");
            await Check("document.querySelectorAll('.file-card').length===0", "a Lixeira conservou um card removido na reconciliação");
            await view.ExecuteScriptAsync("_onDragOver()");
            await Check("dragOverlay.getAttribute('aria-hidden')==='true'&&!dragOverlay.classList.contains('drag-active')", "a Lixeira aceitou arraste de arquivos");
            await view.ExecuteScriptAsync("showFilesWorkspace();_onDragOver()");
            await Check("dragOverlay.getAttribute('aria-hidden')==='false'&&dragOverlay.classList.contains('drag-active')", "o indicador de arquivos arrastados não apareceu");
            await view.ExecuteScriptAsync("_onDragLeave()");
            await Task.Delay(250);
            await Check("dragOverlay.getAttribute('aria-hidden')==='true'&&getComputedStyle(dragOverlay).visibility==='hidden'", "o indicador de arrastar não saiu da tela");

            async Task LogRendererAsync(string phase)
            {
                await view.CallDevToolsProtocolMethodAsync("HeapProfiler.collectGarbage", "{}");
                var dom = await view.CallDevToolsProtocolMethodAsync("Memory.getDOMCounters", "{}");
                var heap = await view.CallDevToolsProtocolMethodAsync("Runtime.getHeapUsage", "{}");
                long privateBytes = 0;
                foreach (var process in environment.GetProcessInfos().Where(info => info.Kind == CoreWebView2ProcessKind.Renderer))
                {
                    using var renderer = Process.GetProcessById(process.ProcessId);
                    privateBytes += renderer.PrivateMemorySize64;
                }
                Console.WriteLine($"TRANSFER_RENDERER {phase} privateBytes={privateBytes} dom={dom} heap={heap}");
            }
            await LogRendererAsync("before");
            await view.ExecuteScriptAsync("""
                window.__transferCount=6244;
                _opsUploadBatch('long-run',Array.from({length:__transferCount},(_,i)=>'File-'+i+'.jpg'));
                const start=performance.now();
                for(let i=0;i<128;i++) _opsUploadFileProgress('long-run',i,'done',100,'Concluído');
                window.__transferUpdatesMs=performance.now()-start;
                """);
            view.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                kind = "transferProgress", functionName = "_opsUploadFileProgress",
                args = new object[] { "long-run", 6243, "paused", 73, "Pausado" }
            }));
            await view.ExecuteScriptAsync("""
                $('ops-body').scrollTop=$('ops-body').scrollHeight;
                $('ops-body').dispatchEvent(new Event('scroll'));
                """);
            var deadline = Stopwatch.StartNew();
            const string readPanel = """
                JSON.stringify({rows:document.querySelectorAll('#op-long-run .op-file-row').length,
                    ms:__transferUpdatesMs, done:$('op-long-run').dataset.batchCompleted,
                    end:$('op-file-long-run-'+(__transferCount-1))?.dataset.fileStatus,
                    percent:$('op-file-percent-long-run-'+(__transferCount-1))?.textContent})
                """;
            string panel;
            while (true)
            {
                panel = await view.ExecuteScriptAsync(readPanel);
                using var frame = JsonDocument.Parse(JsonSerializer.Deserialize<string>(panel)!);
                if ((frame.RootElement.TryGetProperty("end", out var state) && state.GetString() == "paused") ||
                    deadline.Elapsed >= TimeSpan.FromSeconds(3)) break;
                await Task.Delay(50);
            }
            Console.WriteLine("TRANSFER_PANEL " + panel);
            await LogRendererAsync("after");
            using var measured = JsonDocument.Parse(JsonSerializer.Deserialize<string>(panel)!);
            var sample = measured.RootElement;
            RequireSync(sample.GetProperty("rows").GetInt32() < 32 && sample.GetProperty("done").GetString() == "128" &&
                sample.TryGetProperty("end", out var status) && status.GetString() == "paused" &&
                sample.TryGetProperty("percent", out var percent) && percent.GetString() == "73%",
                "o painel manteve milhares de linhas ou perdeu o progresso de uma linha fora da tela");
            RequireSync(!IsWindowVisible(host), "o teste exibiu uma janela");
            return TestOutcome.Pass();
        }
        finally
        {
            controller?.Close(); DestroyWindow(host);
            try { directory.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    });
}
