# Changelog

Todas as mudanças notáveis do Organessônium Desktop são registradas neste arquivo.

O formato segue os princípios de [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/).
A versão pública segue [Semantic Versioning](https://semver.org/lang/pt-BR/), com um
número de build independente. A fonte única dos dois valores é `Version.props`.

## [1.1.3] - 2026-12-30

### Build 43

- A regressão de upload dedicado mede os bytes do arquivo grande separadamente dos arquivos pequenos enviados anteriormente.

### Build 42

- A regressão de recuperação da sincronização valida cada chunk publicado e confirma que nenhum byte foi reenviado, considerando a formação de lotes parciais no armazenamento compartilhado.

### Build 41

- O download preserva a causa da falha quando o cancelamento de workers ocorre durante a descoberta de um anexo ausente ou inválido.
- Workflows do GitHub Actions atualizados para versões com Node.js 24, mantendo as dependências fixadas por commit.

### Build 40

- Consolidação das alterações das builds 34 a 39 para a versão estável 1.1.3.

### Build 39

- A leitura dos chunks preparados preserva o acesso ao buffer em RAM e o envio HTTP continua registrando progresso e inatividade. As regressões de transferências e vídeo foram alinhadas ao estado atual da retomada, do SHA-256 incremental, do orçamento de memória e do fechamento para a bandeja.

### Build 38

- O teste de renderização nativa do PDF no CI Linux utiliza X11 em Xvfb com renderização por software e repete capturas temporariamente indisponíveis.

### Build 37

- Pausa e recuperação de rede na mesma sessão preservam o SHA-256 incremental dos uploads e downloads, inclusive após hibernação. Downloads reaproveitam o prefixo durável local e consultam somente os chunks ainda necessários. O painel indica a espera de rede sem perder o progresso; requisições usam prazos de inatividade e retomada automática.

- Verificação de integridade na tela de informações de arquivos, com leitura dos chunks em RAM, conferência de hashes e autenticação, progresso, cancelamento e indicação da parte que falhar. Arquivos legados sem checksums distinguem autenticação de simples disponibilidade.

- Desenvolvimento e regressões Electron nativos em Linux/macOS, com runner Bash, configuração do .NET instalado por usuário e pipeline Linux reutilizando os testes portáveis.
- Correção dos testes JavaScript de separação da biblioteca e do smoke gráfico Electron em Wayland.
- A receita AVS2 aplica a baseline de CPU e corrige o alinhamento da pilha x64 em DAVS2/XAVS2, mantendo o despacho de SIMD. A instalação de novos ativos exige regressão real de codificação/decodificação sem AVX.
- README reorganizado, com os contratos avançados e detalhes de distribuição Windows preservados em documentos separados. Registro do teste bem-sucedido do mantenedor em Intel Core i5-650, sem perda perceptível de desempenho.

### Build 36

- Tipos MIME conhecidos, como ZIP, RAR, 7z e documentos, são registrados nos novos uploads e identificados localmente nas informações de arquivos anteriores.
- Chaves de recuperação passam a ser exportadas com extensão `.orgkey`, mantendo a importação da extensão anterior e o mesmo formato criptográfico.
- Padrões de concorrência e memória consideram hardware com poucos núcleos e 4 GiB de RAM; verificações de criptografia, transferências e mídia exercitam caminhos compatíveis com CPUs antigas.
- A receita de construção de mídia elimina os requisitos globais de AVX/SSE4a dos codecs AVS2. A correção do binário AVS2 depende de reconstrução e publicação dos ativos de mídia verificados.
- Instaladores Windows verificam a versão mínima do sistema e o auxiliar nativo Electron utiliza baseline SSE2.

### Build 35

- Downloads calculam o SHA-256 integral durante o recebimento e reutilizam os bytes da conferência de partes salvas ao retomar. A sincronização reaproveita o digest verificado.
- Uploads adicionados durante uma transferência compartilham os limites de concorrência e uma lista com progresso e velocidade agregados.
- Fechar para a área de notificação mantém as transferências sem solicitar confirmação; sair do aplicativo exige confirmação quando há transferências.
- A prévia de PDF usa o visualizador nativo do WebView2 ou Electron.
- A distribuição Linux inclui RPM, Pacman e tar.gz além de DEB e AppImage.

### Build 34

- Uploads calculam o SHA-256 completo e os checksums dos chunks durante a leitura dos bytes enviados, com preparação sequencial da origem e memória limitada. Elimina a varredura integral paralela que competia com os envios em HDDs.

## [1.1.2] - 2026-12-19

### Build 33

- O teste do pipeline de uploads confere cada parte enviada e aceita lotes parciais após a liberação dos metadados.

### Build 32

- A suíte rápida valida a publicação dos seriais com uma base confirmada e cobre a retomada quando a abertura de uma thread apagada retorna 404.

### Build 31

- A edição Electron no Windows guarda o perfil Chromium em `OrganessoniumData\WebView\Electron` e reaproveita a preferência de aceleração gráfica do perfil anterior.

### Build 30

- A edição WebView2 oculta o endereço que aparecia no rodapé ao passar o mouse sobre links.

### Builds 26 a 29

- Na primeira abertura sem o WebView2 Runtime, o app baixa o instalador Evergreen, verifica a assinatura da Microsoft e exibe o progresso da instalação. A configuração do token abre quando o runtime fica disponível.
- A moldura WPF no Windows 10 integra os controles da janela ao tema do app, incluindo a configuração inicial.

### Builds 24 e 25

- Uploads da biblioteca dispensam a leitura do histórico do diário técnico. A conferência de duplicatas usa a base local e consulta o registro específico ao confirmar uma substituição ou retomada.
- Os seriais de pastas somam os bytes confirmados à base local. Quando a base está incompleta, a atualização fica pendente no índice local.

### Builds 22 e 23

- Miniaturas de imagens e vídeos preservam o enquadramento inteiro e a proporção da fonte. Os cards continuam exibindo o centro.
- Os instaladores MSI e Electron para Windows permitem escolher a pasta, os atalhos e a abertura ao concluir.
- O Electron abre com a janela maximizada.
- Novas configurações reproduzem vídeos na qualidade original e deixam desligada a geração de prévias 480p.
- O ZIP Windows Source passa a ser usado apenas na verificação interna da build. As fontes correspondentes do FFmpeg continuam na distribuição.

## [1.1.1] - 2026-12-13

### Build 21

- Configurações ganha a categoria Sobre, com versão e build, política de privacidade e links do GitHub.
- A auditoria preserva a separação entre as raízes técnicas e as pastas da biblioteca ao reconciliar seriais.

### Build 20

- O resumo lateral acumula itens e armazenamento na mesma linha durante a leitura dos seriais em paralelo, incluindo Dispositivos.
- Aplicativo mostra a verificação de metadados e permite refazê-la. Seriais divergentes são corrigidos com base nas entradas confirmadas.
- Miniaturas aparecem conforme ficam prontas, com até 16 carregamentos simultâneos.
- A prévia tem um menu de opções ao lado do zoom e um botão dedicado para baixar o arquivo aberto.
- O título do armazenamento permanece visível durante a conferência dos seriais remotos.

## [1.1.0] - 2026-12-13

### Build 19

- A quantidade de partes simultâneas do download é aplicada às transferências da instância em uso, incluindo os downloads da sincronização.
- O CI no macOS Intel usa FFmpeg pré-compilado. A release inclui os pacotes Electron dos três sistemas e a distribuição WebView2.

### Builds 17 e 18

- Colagem e arraste de arquivos do sistema na aba Arquivos. Arquivos da biblioteca também podem ser copiados e colados em outra pasta.
- Conflitos de upload de arquivo único oferecem Cancelar. Prévia em tela cheia exibe a confirmação de download.
- A configuração inicial avança com Enter e usa os canais padrão para campos personalizados vazios.
- Uploads e downloads compartilham um orçamento de 512 MiB, ampliado para 1 GiB em modo forçado. Mudar de modo ajusta as próximas partes sem interromper as que já estão em execução.
- Progresso circular preservado ao pausar e retomar uploads e mensagem dedicada para a Lixeira vazia.
- Seleção por arraste encerrada ao perder foco ou soltar o ponteiro, com o painel de transferências à frente.
- Menos trabalho na interface ao receber muitas confirmações de upload.
- Menus com abertura animada, filtros sem resultado com opção de limpeza e progresso de criação de pastas.
- Reutilização de pastas no upload, estimativa mais estável em lotes grandes e atualização gradual dos totais durante a exclusão.

### Build 16

- O Electron abre com o splash e usa fonte e símbolo consistentes. Os controles nativos acompanham a superfície da janela. O Linux usa o nome `organessonium` com entrada e ícone compatíveis com o dock, e o backend do pacote Windows roda como auxiliar do mesmo executável.
- A biblioteca calcula os totais em segundo plano quando o cache está frio, sem exibir um zero provisório. O player carrega sob demanda e as miniaturas são liberadas fora da área próxima à visualização.

### Build 15

- Edição Electron para Windows, Linux e macOS com a mesma interface e os mesmos serviços C# da edição WebView2. Os workflows testam e geram instaladores para essas plataformas.
- Os controles nativos da janela acompanham a cor da barra de prévia no Electron. No Windows, o backend em segundo plano usa o ícone e a identidade do aplicativo.
- Exclusões em lote reaproveitam páginas do índice e a prova de referências. Mover, renomear e excluir voltaram a mostrar progresso, com uma etapa para a liberação dos anexos solicitada pelo usuário.
- A abertura deixa de aguardar a varredura de miniaturas e prévias. A exclusão permanente evita leituras repetidas de metadados e atualiza o resumo lateral assim que os seriais confirmam a remoção.
- Entrar em uma pasta mantém o título, os filtros e os cards alinhados. Uploads de pastas mostram o avanço da preparação antes de enviar os arquivos.
- Downloads mostram os bytes lidos do disco na retomada e o progresso da verificação final. Envios e recebimentos simultâneos exibem as duas velocidades. Falhas de download podem ser removidas pelo painel.
- Uploads conferem conflitos por destino no índice e no diário locais. A publicação dos seriais afetados sobrevive ao fechamento e a falhas de conexão.

- A retomada de um upload já indexado confirma a entrada existente. O painel monta apenas as linhas à vista e limita a frequência das amostras de velocidade.
- Downloads grandes gravam o checkpoint em UTF-8 diretamente no disco, agrupam a sincronização de novas partes e reutilizam o buffer que verifica as partes já baixadas.
- Confirmações HTTP incompletas deixam de travar a publicação de arquivos. O cliente limita a espera pela resposta e repete uma confirmação de upload protegida contra duplicatas.
- Fechar o aplicativo preserva a fila de upload e as partes enviadas para a próxima sessão.
- Uploads retomam a partir dos checkpoints e dos metadados do destino. Arquivos confirmados entram no índice sem esperar a leitura do histórico do armazenamento.
- Os metadados necessários à retomada seguem junto com os anexos. Downloads e reprodução deixam de enviar registros técnicos, e a biblioteca deixa de fazer auditorias automáticas.
- Miniaturas novas de imagens preservam o enquadramento inteiro em resolução reduzida. Os cards continuam mostrando o centro.

## [1.0.1] - 2026-11-25

Build 14 do Organessônium Desktop. Esta versão atualiza o reprodutor de vídeo, a busca da biblioteca e a proteção das credenciais locais.

### Reprodução de vídeo

- Novo reprodutor com Video.js embarcado, buffer por faixa, atalhos, navegação quadro a quadro, mini player, legendas e estatísticas de streaming.
- Miniaturas na linha do tempo aproveitam o cache em RAM. A troca entre original e 480p preserva posição e estado de reprodução.
- Tela cheia ocupa todo o monitor atual. A janela pode ser minimizada, e a prévia normal usa a área entre os botões de navegação.

### Interface da biblioteca

- A caixa de busca local mostra arquivos e pastas de toda a biblioteca indexada, com a pasta de origem.
- O campo de token tem um menu com Colar, Recortar e Selecionar tudo. O resumo lateral alinha armazenamento, contagem e ícones.

### Sincronização da biblioteca

- Operações pendentes de mover, renomear, restaurar e enviar à Lixeira podem ser retomadas em outro Desktop pelo serial cifrado. A entrada pendente é removida ao concluir.
- A publicação de metadados verifica a pasta de destino. A reconciliação preserva referências confirmadas quando um índice está temporariamente vazio.

### Segurança

- O token do bot e a senha do proxy passam a ser protegidos com DPAPI no escopo do usuário
  atual. Valores em texto simples são migrados automaticamente e as chaves legadas são
  removidas; a interface recebe apenas indicadores de configuração.
- O arquivo de recuperação passou ao formato `OEK2`, protegido por senha do usuário com
  PBKDF2-SHA256 e AES-GCM. Arquivos `OEK1` continuam importáveis como formato legado.
- Mensagens do WebView2 são validadas por origem, allowlist de comandos, limite de tamanho
  e estrutura antes de chegar ao código C#. Navegação externa é bloqueada e links
  legítimos são abertos no navegador do sistema.
- As páginas receberam CSP restritiva. Markdown, imagens e o editor removem scripts,
  eventos, estilos não permitidos e esquemas de URL inseguros.
- A senha de proxy salva é preservada quando o campo não é alterado e continua disponível
  para o teste de conexão autenticado.
- A migração de credenciais usa exclusão segura no SQLite e mantém valores protegidos
  indisponíveis ao salvar outras preferências. Respostas de erro do servidor não são
  reproduzidas integralmente na interface.
- A autenticação do bot fica restrita às requisições da API do Discord e não é enviada
  junto aos downloads de anexos.
- A política do WebView2 valida os tipos dos argumentos e preserva a leitura de PDFs.
  Os workflows fixam ações externas por commit.
- Tokens em INIs legados são retirados após migração ou protegidos com DPAPI. O logout
  elimina os tokens desses arquivos para impedir a reimportação.
- Downloads de anexos conferem o destino HTTPS do CDN a cada redirecionamento.
- A importação aceita `ORGKEY` legado e conserva as chaves anteriores no Desktop.
  Novos arquivos personalizados gravam o mesmo `keyId` reconhecido no Android.

## [1.0.0] - 2026-11-19

Primeira versão estável do Organessônium Desktop, com biblioteca armazenada no Discord,
índice serial por pasta, uploads e downloads retomáveis, prévias de mídia, armazenamento
compartilhado V2 e sincronização entre dispositivos.

### Adicionado

- Distribuição em executáveis portáteis e instaladores MSI para x86, x64 e arm64.
- Infraestrutura de versionamento centralizada em `Version.props` e `Directory.Build.props`,
  com versão pública SemVer e número de build independente.
- Validação automatizada da estrutura do repositório, da versão e de possíveis segredos.
- Workflow de integração contínua para compilação Release e testes rápidos em pushes e
  pull requests para `main`.
- Workflow manual de compilação completa, sem publicação automática, com download
  verificado dos ativos de mídia, validação de artefatos, checksums SHA-256 e retenção
  dos resultados para análise.
- Workflow manual de release com ambiente protegido, validação de tag anotada, notas
  revisadas do changelog, publicação em rascunho e recuperação segura.
- Scripts auxiliares para incremento de build, execução de testes, verificação de
  metadados de versão, download de mídia, validação de artefatos e publicação.
- Documentação de Git, versionamento, contribuição, segurança, assinatura digital e
  configuração manual do GitHub.
- Regras de `.gitignore` para artefatos de build, testes, pacotes, certificados,
  configurações locais e arquivos de sistema.
- Dependabot para dependências NuGet e GitHub Actions.
- Opção `-SkipStorePackages` em `release/Build-Releases.ps1` e
  `release/Test-ReleaseArtifacts.ps1` para compilar e validar apenas portáteis, MSIs,
  fontes e metadados, sem MSIX nem MSIXBundle.

### Alterado

- `release/Build-Releases.ps1` passou a usar exclusivamente a versão de `Version.props`.
- `release/release-settings.json` não contém mais a versão pública.
- O ZIP de código-fonte passou a incluir `Version.props`, `Directory.Build.props`,
  `global.json` e `NuGet.config`, permitindo compilação em uma extração limpa.
- Executáveis portáteis também podem ser assinados quando um certificado é configurado.
- Workspace de desenvolvimento limpo: builds de teste, revisões, `media-build` e caches
  foram removidos; apenas `artifacts/releases` permanece como destino local de
  publicações.
- Regras de higiene do workspace documentadas em `AGENTS.md` e `git.md`, incluindo o
  fluxo de sincronização com o GitHub por `git push`.
- Branch `main` publicada no remoto `origin`, com tracking configurado.
- `build.yml` compila portáteis e MSIs por padrão; os pacotes da Store são opcionais por
  `include_store_packages`. `release.yml` usa o mesmo controle.
- `build.yml` publica os artefatos antes dos testes rápidos. Uma falha de teste deixa o
  job vermelho, mas não impede a análise dos portáteis e instaladores gerados.

### Corrigido

- Mover, renomear, enviar à Lixeira e restaurar podem ser retomados por outro Desktop
  através de uma operação cifrada no canal de seriais. A fila remove a mensagem após a conclusão.
- Uploads Desktop recuperam lotes pelo plano e pelos anexos confirmados. A confirmação
  em mensagem separada e a republicação de referências em mudanças apenas de localização ou nome foram eliminadas.
- O Desktop valida o identificador da pasta antes de publicar metadados no Discord.
  A auditoria em segundo plano registra duplicatas, referências ausentes e divergências
  entre seriais e metadados. A varredura periódica atualiza a biblioteca local sem republicar seriais.
- Threads de índice e localizadores de seriais exibem o nome da pasta. Renomear uma
  pasta atualiza o título da thread, preservando o identificador usado para o roteamento.
- A reconstrução do serial de favoritos aguarda a publicação de seriais, evitando falhas
  de autenticação durante atualizações concorrentes de miniaturas.
- O download de anexos múltiplos preserva o erro original ao encontrar uma parte inválida,
  em vez de encapsulá-lo.
- A compilação do projeto de testes não exige mais os ativos de mídia; a verificação do
  runtime FFmpeg ocorre apenas na publicação.
- Os workflows montam parâmetros nomeados com hashtable; switches como
  `-SkipStorePackages` não são mais atribuídos ao parâmetro `-Version`.

### Segurança

- Verificação de segredos, chaves privadas, caminhos locais e arquivos proibidos nos
  arquivos rastreados, com opção de varredura do histórico Git.
- Workflows usam permissões mínimas, não utilizam `pull_request_target` e não expõem
  segredos a pull requests de forks.
- Certificados de assinatura são temporários no runner e removidos ao final.

### Limitações conhecidas

- A suíte rápida não executa testes que dependem de FFmpeg, WebView2 visível ou de
  arquivos de mídia não versionados.
- A compilação de distribuição depende dos ativos `runtime-package.zip` e
  `ffmpeg-corresponding-source.zip`, publicados separadamente em uma release de mídia.
- A publicação no GitHub usa o ambiente protegido `release` e exige autorização
  explícita do mantenedor.
- O projeto ainda não possui licença de uso e redistribuição definida.
