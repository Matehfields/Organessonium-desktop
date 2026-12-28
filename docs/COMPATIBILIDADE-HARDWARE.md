# Compatibilidade de hardware do Organessônium Desktop

## Política permanente

A referência de compatibilidade das distribuições WPF/WebView2 e Electron no Windows é o Intel Core i5-650 (Clarkdale), com dois núcleos físicos, 4 GiB de RAM, HDD e gráficos integrados ou renderização por software, no Windows 10 22H2 e Windows 10 LTSC 2021 x64.

- O requisito obrigatório de CPU deve ser no máximo x86-64-v2. Preserve x86-64-v1 quando a compatibilidade decorrer naturalmente das dependências e da compilação.
- AVX, AVX2, AVX-512, AVX-VNNI, AES-NI, PCLMULQDQ, FMA3/FMA4, F16C, BMI1/BMI2, LZCNT, ADX, MOVBE, RDRAND, RDSEED, SHA Extensions, AMX e extensões posteriores a v2 podem acelerar os caminhos que detectam sua disponibilidade em execução. Cada função essencial precisa de alternativa segura e funcional.
- Evite `-march=native`, x86-64-v3/v4 e equivalentes como requisito global. Revise as instruções obrigatórias de código nativo, dependências, instaladores e atualizadores quando forem substituídos. Audite o código antecipado caso Native AOT ou ReadyToRun sejam adotados.
- Não exija TPM, Secure Boot, UEFI, NVMe, GPU dedicada, DirectX 12, Vulkan ou aceleração de vídeo para operações essenciais. Utilize implementações criptográficas mantidas com caminho por software.
- Adapte os recursos aos limites de CPU, memória e E/S. Preserve a aceleração disponível em hardware moderno e as preferências explícitas do usuário.
- Mantenha uma distribuição por edição/plataforma, dependências estáveis e mantidas, preferencialmente LTS. Windows anteriores ao 10 ficam fora do suporte. Evite fixar dependências descontinuadas ou enfraquecer a segurança para ampliar a compatibilidade; documente incompatibilidades inevitáveis.

O suporte do aplicativo depende também do ciclo de vida dos fornecedores. Windows 10 22H2 de edição comum encerrou seu ciclo regular; LTSC 2021 tem ciclo distinto. WebView2 Evergreen e .NET possuem calendários de suporte independentes. Consulte [ciclo de vida do Windows](https://learn.microsoft.com/en-us/windows/release-health/supported-versions-windows-client), [requisitos do .NET no Windows](https://learn.microsoft.com/en-us/dotnet/articles/core/windows-prerequisites) e [sistemas suportados pelo Edge/WebView2](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-supported-operating-systems).

## Auditoria da implementação

| Componente | Implementação e compatibilidade |
| --- | --- |
| Backend C#/.NET 10 | As duas edições compartilham o backend. `Directory.Build.props` mantém AOT e ReadyToRun desativados por padrão, delegando ao JIT a seleção das instruções. O runtime pré-compilado do fornecedor e as bibliotecas nativas ainda precisam de validação em CPU restrita. [Modelo de instruções do CoreCLR](https://github.com/dotnet/runtime/blob/main/docs/design/coreclr/botr/vectors-and-intrinsics.md) |
| WebView2 e Windows App SDK | A versão mínima declarada pelo projeto é Windows 10 build 19041. A shell usa WPF e Windows App SDK 1.8, com caminho para Windows 10. O runtime Evergreen oficial é instalado quando ausente. Renderização por software continua disponível. [WebView2](https://learn.microsoft.com/microsoft-edge/webview2/) e [suporte do Windows App SDK](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/support) |
| Electron | Electron 45.6.2 distribui Chromium, Node e V8. Os requisitos publicados do Chromium para x64 incluem SSE3; a versão distribuída precisa continuar passando pela validação de inicialização e renderização em CPU restrita. Preservam-se a separação de processos, a sandbox e a opção de aceleração gráfica. [Electron 45](https://www.electronjs.org/blog/electron-45-0), [requisitos do Chromium/Chrome](https://support.google.com/chrome/a/answer/7100626) |
| Auxiliar Windows do Electron | `windows-backend/binding.gyp` exige a configuração x64 `/arch:SSE2` do MSVC; `host.cc` bloqueia compilação global com AVX. [Opções do MSVC x64](https://learn.microsoft.com/en-us/cpp/build/reference/arch-x64) |
| Criptografia e integridade | `EncryptionService`, `MetadataEncryption` e proteção local utilizam APIs criptográficas mantidas do .NET e do sistema (CNG, OpenSSL ou CryptoKit conforme a plataforma). AES-256-GCM, PBKDF2, HKDF e SHA-256 preservam os formatos e parâmetros de segurança. [Criptografia multiplataforma do .NET](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography) |
| SQLite e demais bibliotecas nativas | As dependências permanecem nas distribuições suportadas dos fornecedores. A leitura/escrita, proteção local e execução do backend nas verificações exercitam a ABI. Uma atualização de SQLite, WASDK, WebView2 ou Electron exige repetir a homologação em CPU restrita. |
| MSI, NSIS e instalação de runtime | MSI pesquisa o build real do Windows antes de avaliar `LaunchCondition`. Preserva manutenção/desinstalação de instalações existentes. NSIS recusa Windows anteriores ao 10. O bootstrapper WebView2 obtém o runtime Evergreen atual e verifica a assinatura Microsoft. A distribuição do app usa os instaladores/releases existentes. [Valor de VersionNT em Windows 10](https://learn.microsoft.com/en-us/troubleshoot/windows-client/application-management/versionnt-value-for-windows-10-server) |
| FFmpeg e codecs | A receita Windows define baseline C/C++ `-march=x86-64 -mtune=generic`, detecção de CPU do FFmpeg e objetos SIMD específicos com despacho em runtime. FFmpeg externo no Linux/macOS depende da baseline e dos codecs da distribuição do sistema. [Opções FFmpeg](https://www.ffmpeg.org/ffmpeg-all.html) |

### Recursos em hardware limitado

`HardwareDefaults` utiliza o número de processadores lógicos, a memória disponível ao runtime e a disponibilidade de AVX no x86. Com até 4 GiB, até dois processadores lógicos ou até quatro processadores lógicos sem AVX, os padrões ficam entre um e dois workers de download, upload, miniaturas, busca e preparação de lotes. A quantidade inicial de arquivos enviados em paralelo também acompanha esse limite. A memória compartilhada das transferências fica em 384 MiB quando a memória disponível é de até 4 GiB, e em 512 MiB nos demais sistemas. O modo forçado continua permitindo 16 workers e até 1 GiB, inclusive durante uma transferência em andamento; o retorno ao limite normal deixa as partes atuais concluírem. O FFmpeg usa até dois threads para decodificação e acompanha o perfil de workers na codificação de prévias. Preferências de concorrência salvas continuam sendo respeitadas.

### Limitação identificada no pacote de mídia atual

A auditoria do arquivo de fontes correspondente encontrou AVX global no Makefile de DAVS2 e SSE4a global em DAVS2/XAVS2. SSE4a não está disponível no i5-650. A receita de reconstrução remove essas flags globais e mantém os objetos AVX2 especializados. Ela também força a reconstrução das bibliotecas/objetos em caches anteriores à mudança.

Em emulação Intel SDE Nehalem, com `-xsave_by_host 1` para compatibilidade com as DLLs do Windows 11 hospedeiro e verificação de instruções dos EXEs/DLLs do pacote, o FFmpeg distribuído codificou e decodificou H.264/AAC com sucesso. A decodificação AVS2 por `libdavs2`, contudo, executou `vpxor xmm0, xmm0, xmm0` no `ffmpeg.exe`, instrução AVX indisponível nessa CPU. A falha afeta a prévia/conversão desse codec no pacote atual. O armazenamento, a integridade e as transferências do arquivo original independem da decodificação.

O pacote binário `media-assets-v1` e suas fontes correspondentes continuam com seus hashes originais. Corrigir a biblioteca distribuída exige reconstruir o conjunto de mídia, repetir a emulação do codec e as regressões de mídia, gerar o manifesto/fontes correspondentes e publicar um novo conjunto de ativos pelo procedimento de [MEDIA-ASSETS.md](MEDIA-ASSETS.md). Consulte [construção do motor de mídia](../Organessonium/Organessonium/media/build/README.md). A compatibilidade total desse codec permanece pendente enquanto o app utilizar o pacote anterior.

## Regressão e homologação

O CI Windows repete testes locais de configuração de recursos, metadados, proteção de payloads/chaves, leitura de upload, escrita e integridade de download e transição de orçamento com quatro processadores lógicos, heap gerenciado limitado a 4 GiB, intrínsecos gerenciados desativados e ReadyToRun desativado. O workflow Electron executa a regressão do backend x64 sem intrínsecos gerenciados, incluindo SQLite, proteção criptográfica, caminhos de sincronização e streaming. `--verify-media-runtime` verifica inicialização, codificação e decodificação H.264/AAC sem aceleração de hardware e com os caminhos SIMD do FFmpeg desativados. Nenhuma dessas verificações altera a biblioteca Discord do usuário.

Na build 36, os oito testes locais restritos passaram. A emulação Nehalem também executou a configuração de recursos, a criação/leitura de metadados e a autenticação de payloads nos módulos .NET do aplicativo. A sessão SDE usou `-xsave_by_host 1` e exceção exclusivamente para o conjunto XSAVE para acomodar o Windows 11 hospedeiro; AVX, AES-NI e outras extensões continuaram indisponíveis ao código gerenciado. Os provedores criptográficos do sistema hospedeiro não fazem parte da certificação dessa emulação.

Esses controles não substituem a validação de todas as instruções de binários terceiros. Para uma nova imagem de mídia, use [Intel SDE](https://www.intel.com/content/www/us/en/developer/articles/tool/software-development-emulator.html) ou emulador equivalente, restringindo a CPU e verificando instruções executadas. O SDE em Windows mais recente pode precisar de `-xsave_by_host 1`; nesse caso, a verificação de imagens distribuídas limita o alcance do teste e deve ser documentada.

Antes de considerar o alvo integralmente homologado, execute em hardware de referência ou máquina virtual/emulação com CPU realmente limitada, Windows 10 22H2 e LTSC 2021, quatro processadores lógicos, 4 GiB de RAM, disco mecânico ou equivalente e aceleração gráfica desativada:

1. Instale cada edição em instalação limpa. Confira o splash, instalação do WebView2 se ausente, configuração, reabertura, janela e renderização de miniaturas sem GPU dedicada.
2. Conecte uma biblioteca de teste autorizada no servidor real. Confira leitura dos seriais, navegação, inicialização, criptografia padrão e personalizada, importação de `.orgkey` e recuperação de chaves antigas.
3. Envie e baixe arquivos pequenos e grandes, inclusive pausa/retomada, mantendo SHA-256, ordenação das partes e persistência do estado. Compare o digest do original e do arquivo reconstruído.
4. Reproduza vídeos em formatos comuns, verifique prévias, miniaturas, PDF e caminho de software. Inclua AVS2 após reconstruir os ativos de mídia.
5. Observe memória, CPU, paginação e leitura/gravação no HDD durante uso prolongado, com transferências simultâneas e retorno ao limite normal. Confirme que o modo adaptativo mantém a interface utilizável.
6. Repita inicialização, instalação/atualização e regressões relevantes após mudanças dos componentes nativos, Chromium/WebView2 e .NET. Registre os resultados por edição e sistema operacional. Compilação isolada não comprova compatibilidade.

A homologação das duas edições completas nesses sistemas e nessa CPU ainda exige essa execução representativa.
