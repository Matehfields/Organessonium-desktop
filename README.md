# Organessônium Desktop

Aplicativo desktop para organizar arquivos, pastas, versões, prévias e sincronização entre computadores, utilizando o Discord como armazenamento remoto. A biblioteca é apresentada como uma árvore de arquivos, enquanto os serviços de transferência cuidam da fragmentação, criptografia, integridade e reconstrução do conteúdo.

O projeto possui duas edições que compartilham o backend C#, a interface HTML/CSS/JavaScript e os contratos de dados:

| Edição | Sistemas | Interface |
| --- | --- | --- |
| WebView2 | Windows 10 2004 (build 19041) ou posterior, Windows 11 | WPF, WebView2 e Windows App SDK |
| Electron | Windows 10/11, Linux x64 e macOS Intel/Apple Silicon | Electron e Chromium, com backend .NET separado |

As duas edições Windows usam a mesma biblioteca e os mesmos dados locais. Uma instância ativa impede a abertura simultânea da outra sobre o mesmo banco. O Electron não substitui os serviços C# por uma implementação JavaScript.

## Desenvolvimento local

### Requisitos

- Git e .NET SDK 10.0.401 (ou patch compatível da mesma faixa, conforme `global.json`).
- Node.js 24 e npm para a edição Electron. As dependências estão fixadas em `desktop-electron/package-lock.json`.
- Windows: WebView2 Runtime Evergreen e Windows App SDK para WPF. Windows SDK e ferramentas C++/Python são necessários apenas para os respectivos empacotamentos Windows.
- Linux: bibliotecas de execução do Electron, sessão gráfica e chaveiro Secret Service ou KWallet desbloqueado. macOS: chaveiro do sistema.
- Linux/macOS: FFmpeg do sistema para miniaturas e prévias de vídeo; `7z` ou `7zz` para prévias de arquivos 7z. Sem FFmpeg é possível compilar e executar os testes que não dependem de mídia.

A restauração .NET usa o feed oficial definido em `NuGet.config`. Os arquivos de mídia Windows de distribuição não ficam no Git e não são necessários para compilar o código.

### Electron no Linux, macOS ou Windows

Execute na raiz do repositório:

```sh
dotnet build Organessonium/Organessonium.ElectronBackend -c Release
npm --prefix desktop-electron ci
npm --prefix desktop-electron start
```

Se o SDK foi instalado manualmente com `dotnet-install.sh` em Linux/macOS, configure o ambiente antes de executar os comandos (exemplo em Bash):

```bash
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$PATH"
```

Em Fish, use `set -gx DOTNET_ROOT $HOME/.dotnet` e `fish_add_path $DOTNET_ROOT`.

O Electron de desenvolvimento inicia o executável auxiliar da build Release. Para outra configuração, defina `ORGANESSONIUM_ELECTRON_BACKEND` com o caminho do executável do backend correspondente. Use um checkout em sistema de arquivos que preserve permissões e links simbólicos; se o projeto estiver em volume compartilhado com Windows, mantenha os caches do NuGet em um diretório nativo do Linux (por exemplo, `NUGET_HTTP_CACHE_PATH="$HOME/.cache/NuGet/http-cache"` em Bash). Ao alternar entre os sistemas no mesmo checkout, restaure novamente os projetos .NET e execute `npm ci` para evitar reaproveitar dependências e saídas nativas do outro sistema.

### WebView2 no Windows

```powershell
dotnet restore Organessonium/Organessonium.slnx
dotnet build Organessonium/Organessonium.slnx -c Release
dotnet run --project Organessonium/Organessonium/Organessonium.csproj
```

A instalação inicial do WebView2, quando necessário, usa o bootstrapper Evergreen oficial e verifica sua assinatura. A solução WPF não é o alvo de compilação no Linux/macOS: use o projeto ElectronBackend diretamente.

## Testes locais

Linux e macOS:

```bash
bash tools/run-tests.sh
bash tools/run-tests.sh --skip-media
bash tools/run-tests.sh --restricted-cpu --include-ui
```

O runner compila e testa o backend nativo, executa os testes JavaScript e, por padrão, verifica mídia com FFmpeg. `--skip-media` exclui as verificações de mídia; `--configuration Debug` seleciona Debug; `--no-restore` e `--no-build` reaproveitam saídas existentes. `--restricted-cpu` desativa os intrínsecos .NET e ReadyToRun na regressão gerenciada, mas não emula uma CPU antiga. `--include-ui` requer as dependências npm instaladas e uma sessão gráfica; valida abertura, navegação, PDF e encerramento usando dados isolados.

Windows:

```powershell
pwsh ./tools/run-tests.ps1 -Configuration Release -SkipMedia
pwsh ./tools/run-tests.ps1 -Configuration Release -SkipMedia -IncludeUi
```

Essa suíte testa a aplicação WPF e seus serviços. Os testes completos de mídia Windows podem exigir o runtime embutido e `ffprobe.exe`; veja [git.md](git.md#5-testes). A suíte Electron compartilhada não equivale a todos os testes específicos de WPF. Nenhum desses comandos usa credenciais ou arquivos da biblioteca real.

## Arquitetura e estrutura

| Diretório | Responsabilidade |
| --- | --- |
| `Organessonium/Organessonium/` | Aplicativo WPF, código C# compartilhado e recursos |
| `Services/` (dentro do app) | Discord, transferências, índices, persistência, criptografia, mídia e sincronização |
| `Models/` | Contratos C# de arquivos, pastas, metadados, transferências e configurações |
| `Bridge/` | Comandos entre interface e serviços; `AppController*` e adaptações por host |
| `web/` | Interface compartilhada, scripts, estilos, fonte, ícones e componentes de prévia |
| `Organessonium/Organessonium.ElectronBackend/` | Entrada .NET do Electron, host, servidor de mídia local e regressões portáveis |
| `desktop-electron/` | Processo principal Electron, preload, IPC, integrações nativas, testes e empacotamento |
| `tests/` | Regressões C# Windows e JavaScript |
| `tools/`, `release/`, `.github/workflows/` | Verificação, versionamento, builds, CI e publicação |
| `docs/` | Contratos técnicos, interoperabilidade, hardware e distribuição |

O WPF inicia em `DesktopEntryPoint.cs`, hospeda a página local pelo WebView2 e usa a ponte C#. O Electron inicia em `main.cjs`, carrega a mesma interface por um host HTTPS virtual e comunica-se com o processo .NET por pipes. O backend disponibiliza mídia por uma porta local dinâmica autenticada; no WebView2 a entrega usa interceptação do recurso virtual. Ambos encaminham os comandos pelo controller compartilhado.

### Biblioteca, armazenamento e índices

O Discord mantém os payloads, metadados de arquivos/pastas e índices. `DiscordApiClient` envia o token apenas à API Discord e usa um cliente sem credencial para os anexos no CDN. Os quatro canais/fóruns principais são:

- `names`: mapa de IDs das pastas para seus índices;
- `folders`: threads de metadados dos filhos diretos e a thread técnica `storage-v2`;
- `files`: threads de payload dedicadas ou pools compartilhados;
- `serial`: índices binários por pasta, utilizados para abrir a biblioteca rapidamente.

`AppRegistry`, `MetadataService` e `SerialIndexService` mantêm a hierarquia. IDs estáveis (`fileId`, `folderId`, `parentFolderId`, `threadId`) preservam identidade em renomes e movimentações. O codec `OSER` lê v1 a v4 e publica v3; o mapeamento e o SHA-256 do serial permitem validar o cache sem percorrer a árvore inteira.

Novos arquivos de até 1 GiB usam pools de até 256 fileIds distintos; arquivos maiores usam threads dedicadas. A metadata cifrada V1 contém referências exatas de mensagens/anexos e compatibilidade de leitura com os formatos anteriores. O journal técnico controla reservas, recuperação e limpeza, preservando referências de versões, lixeira e sincronização.

### Transferências, segurança e mídia

`ForumUploader` prepara e transmite chunks com limites de anexos e concorrência. Novos uploads calculam checksums dos chunks e SHA-256 integral durante a leitura. `ForumDownloader` resolve as referências, autentica cada fragmento e grava diretamente na posição correta do arquivo parcial. Checkpoints permitem pausa e retomada sem remontar o resultado ou perder as partes verificadas. Na mesma sessão, inclusive após hibernação, a retomada conserva o SHA-256 incremental e evita reler o prefixo confirmado; após encerrar o processo, os checkpoints em disco permitem recuperar a integridade. Falhas transitórias exibem `Aguardando rede...` e a transferência volta a progredir quando a conexão responde. O agendador central considera rate limits e mantém os limites globais de workers. Em Ver informações, o botão **Verificar integridade** usa os mesmos workers para baixar, autenticar e conferir os chunks em RAM, sem reconstruir um arquivo no disco. Com checksums, compara cada chunk e o SHA-256 integral; sem hashes, diferencia a autenticação de conteúdo legado da simples leitura com tamanho confirmado. A operação é cancelável e apresenta progresso, velocidade e a primeira parte que falhar.

Metadata e payloads novos usam os formatos criptográficos autenticados do projeto (AES-256-GCM e derivação HKDF-SHA256), conservando leitura dos formatos legados. Há modos de chave padrão e personalizada, com exportação de recuperação `.orgkey`/OEK2 e importação dos formatos anteriores. Consulte [SECURITY.md](SECURITY.md) e o contrato técnico para as condições de recuperação.

Prévias, miniaturas, PDF, cache criptografado e reprodução de vídeo usam os serviços compartilhados. O player trabalha com chunks autenticados e requisições de intervalo, sem exigir o download integral antecipado. O FFmpeg atende os formatos que precisam de conversão ou extração; no Windows utiliza o pacote verificado e no Linux/macOS utiliza a ferramenta instalada no sistema.

### Persistência, sincronização e ciclo de vida

| Plataforma | Dados locais padrão | Proteção de credenciais |
| --- | --- | --- |
| Windows (ambas as edições) | `%APPDATA%\OrganessoniumData` | DPAPI da conta Windows |
| Linux | `$XDG_DATA_HOME/OrganessoniumData` ou `~/.local/share/OrganessoniumData` | Secret Service/KWallet |
| macOS | `~/Library/Application Support/OrganessoniumData` | Chaveiro do macOS |

`SettingsStore` persiste configurações, estado da biblioteca, transferências e vínculos de sincronização em SQLite e nos caches auxiliares. O seletor de pasta usa `OrganessoniumData.path`. No Windows o perfil do Chromium Electron permanece dentro da estrutura padrão, mesmo quando o usuário muda a pasta do banco.

`SyncBackgroundHost`, `SyncEngine`, `SyncPlanner`, `SyncScanner` e `SyncStateStore` administram vínculos entre pastas remotas e caminhos locais por dispositivo. As revisões usam caminhos relativos com `/`; nomes incompatíveis e colisões impedem a propagação indevida de exclusões. A interface apresenta conflitos, progresso e dispositivos. A sincronização e as transferências podem continuar na bandeja, e a inicialização automática utiliza a integração de cada sistema.

A referência aprofundada de formatos, invariantes, fluxos de recuperação, classes, diagnóstico e sincronização está em [docs/ARQUITETURA.md](docs/ARQUITETURA.md). Consulte também os [contratos Desktop/Mobile](docs/COMPATIBILIDADE-MOBILE-DESKTOP.md), [seriais](docs/SERIAIS-BIBLIOTECA-MOBILE.md) e [operações de atualização](docs/OPERACOES-SERIAIS-MOBILE.md).

## Compatibilidade de hardware

A referência Windows x64 é o Intel Core i5-650 (Clarkdale), com 4 GiB de RAM e disco mecânico, em Windows 10 22H2/LTSC 2021. A política de CPU é x86-64-v2 ou inferior: AVX, AVX2, AES-NI e demais extensões mais recentes podem acelerar operações somente quando disponíveis. O aplicativo adapta os recursos de transferência ao hardware.

O mantenedor confirmou que o teste realizado no i5-650 passou, sem perda perceptível de desempenho. A edição, o sistema e a cobertura de codecs desse teste não foram especificados. Isso não substitui os demais itens da matriz de homologação nem comprova o AVS2 do pacote Windows anterior. A receita de mídia corrigida precisa gerar novos binários e passar pelo teste em CPU sem AVX antes de substituir os ativos atuais. Veja [docs/COMPATIBILIDADE-HARDWARE.md](docs/COMPATIBILIDADE-HARDWARE.md).

## Empacotamento, CI e versões

A edição Electron utiliza `npm --prefix desktop-electron run build` para publicar o backend autocontido e gerar instaladores da plataforma em `artifacts/electron/<rid>/<versao>-build.<n>/dist`: NSIS no Windows, AppImage/DEB/RPM/Pacman/tar.gz no Linux e DMG no macOS. O Windows WPF gera MSI, executáveis portáteis e, opcionalmente, MSIX/MSIXBundle. Consulte [distribuição Windows](docs/DISTRIBUICAO-WINDOWS.md) e [ativos de mídia](docs/MEDIA-ASSETS.md).

`Version.props` centraliza a versão pública SemVer e o número da build. A versão pública muda somente com autorização do mantenedor; a build é incrementada uma vez por rodada concluída antes do commit autorizado. Não replique números manualmente.

Os workflows `ci.yml` e `electron.yml` validam código e regressões; `build.yml` gera artefatos de revisão e `release.yml` publica mediante autorização, tag anotada e ambiente protegido. Compilação local para testes não equivale à compilação completa ou publicação da distribuição.

- [git.md](git.md): fluxo de desenvolvimento, comandos de teste, versionamento, builds e releases.
- [Configuração GitHub](docs/GITHUB-SETUP.md) e [assinatura de código](docs/CODE-SIGNING.md).
- [CHANGELOG.md](CHANGELOG.md): histórico de alterações.
- [CONTRIBUTING.md](CONTRIBUTING.md), [SECURITY.md](SECURITY.md) e [AGENTS.md](AGENTS.md): contribuições, segurança e regras de desenvolvimento.

## Licença

O projeto ainda não possui licença de uso e redistribuição definida. A consulta ao código público não concede automaticamente direitos de uso, modificação ou redistribuição. Veja [CONTRIBUTING.md](CONTRIBUTING.md).
