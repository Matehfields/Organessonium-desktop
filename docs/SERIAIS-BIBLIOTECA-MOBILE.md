# Seriais da biblioteca no Organessônium Mobile

Referência para portar as correções do Desktop 1.1.1 para Flutter. Um serial pode ser válido e estar incompleto. Isso acontece quando o índice remoto contém filhos que ainda ficaram fora do `.bin`. Outro caso é o total encolher durante uma publicação feita com entradas carregadas de OSER v3, pois o formato omite o tamanho por arquivo. A correção mantém a publicação em **OSER v3**, a leitura de **v1 a v4** e o envelope de metadados existente.

## Identidade e referências

| Campo | Uso |
| --- | --- |
| `folderId` | Identidade estável da pasta. É a chave do mapping, do cache e do serial. O conteúdo de `folderIndexHeader` e o ID decodificado do serial devem corresponder a ela. |
| `parentFolderId` | Define a pasta à qual o item pertence. Um `file` ou `folder` no índice de outra pasta com pai explícito divergente torna a leitura inconsistente. |
| `fileId` | Identidade estável do arquivo. Use `file:<fileId>` e `folder:<folderId>` como chaves distintas na deduplicação da auditoria. |
| `threadId` | No mapping `folderIndex` em `names`, aponta para o índice de metadados daquela pasta. No registro de arquivo, pode apontar para o armazenamento do conteúdo. Use cada referência no seu contexto. |
| `namesMessageId`, `metadataMessageId` | Identificam, respectivamente, a mensagem do mapping em `names` e a mensagem de metadados do item. |
| `serialMessageId`, `serialSha256` | Identificam a mensagem em `serial` e o SHA-256 dos bytes exatos do `.bin`. Para um serial cifrado, calcule o hash sobre o envelope UTF-8 antes de decodificar. |

O localizador `folderSerial` conserva `name` e `folderName` para leitura humana. Renomear uma pasta ou ter duas pastas com o mesmo nome preserva a associação por ID. Cada serial de pasta descreve seus **filhos diretos**. Os chunks, o checksum do arquivo e os detalhes de versões continuam nos metadados completos do item.

## Leitura inicial e totais

1. Abra o cache local e leia os seriais em paralelo com limite. Compare o SHA-256 com o mapping conhecido, autentique o envelope quando presente e confira `folderId` e o tipo Folder antes de usar o conteúdo. Aceite OSER legado em claro. Se um descendente legado tiver serial local e nenhum mapping, o Desktop ainda aceita seu `.bin` válido pelo ID. Um mapping com digest divergente exige buscar a referência anunciada.
2. Some a partir de `root` e das raízes presentes `trash` e `synchronized`. Visite cada pasta uma vez por ID. Conte seus arquivos e pastas filhos, excluindo links para as raízes técnicas. Ignore `favorites` e `storage-v2` como fontes do total. Um índice mapeado que ficou desconectado da árvore precisa de reconciliação no pai para aparecer no resumo.
3. Use `aggregate.totalBytes` **uma vez por pasta visitada**. O agregado cobre os arquivos diretos e suas versões retidas, incluindo a prévia 480p de cada versão aplicável. Miniaturas ficam fora dessa fórmula. Versões e prévias somam bytes sem gerar itens extras. Por exemplo, um arquivo de 100 B, sua prévia de 20 B, uma versão de 80 B e sua prévia de 10 B contribuem com 210 B e um arquivo. Se uma subpasta tiver 40 B, o total das duas pastas será 250 B.
4. Mostre itens e bytes acumulados nos campos existentes do resumo. Consulte os mappings em segundo plano e baixe somente seriais ausentes ou alterados. Se faltar um ramo, a leitura falhar ou o mapping mudar durante a soma, conserve o último total completo disponível. Na primeira configuração, trate a contagem que ainda está avançando como parcial. Mantenha o título **Armazenamento no servidor**.

Ao republicar a partir de um cache v3, hidrate os arquivos sem tamanho e sem referências de chunks usando o índice validado e a mensagem de metadados quando necessário. O Desktop confere `fileId`, `threadId` e salt de criptografia antes de usar o tamanho recuperado. Se os detalhes estiverem indisponíveis, mantenha o agregado publicado e deixe a recomposição pendente. Calcule um novo agregado usando os tamanhos dos arquivos, das versões e das prévias confirmadas. Publicar um zero vindo do cache reduziria o total sem apagar nenhum arquivo.

Veja no Desktop a [leitura e soma dos seriais](../Organessonium/Organessonium/Services/AppRegistry.SerialStatistics.cs), o [codec](../Organessonium/Organessonium/Services/FolderSerialCodec.cs), a [hidratação para publicação](../Organessonium/Organessonium/Services/AppRegistry.SerialBatch.cs) e a [fórmula de armazenamento](../Organessonium/Organessonium/Services/FileVersioning.cs).

## Varredura e correção de divergências

Execute uma varredura por vez, em segundo plano, após iniciar a leitura dos seriais. Dispare também pela atualização da biblioteca e ofereça **Verificar novamente** em **Configurações > Aplicativo**, com itens distintos encontrados, pastas verificadas, seriais corrigidos e pendências. A varredura lê metadados, incluindo seus anexos quando necessário. A verificação dos bytes dos arquivos pertence ao fluxo de download.

1. Leia `names` e todas as páginas de cada índice mapeado com concorrência limitada. Exija uma única correspondência entre `folderId`, `threadId` e `folderIndexHeader`. Valide o pai explícito dos filhos. Para registros antigos sem pai explícito no índice, use o ID da pasta validada. Marque leituras incompletas, mensagens de arquivo ou pasta ilegíveis e threads associadas a dois IDs como pendentes.
2. Monte os filhos por identidade, selecionando o registro com snowflake mais recente para duplicatas no mesmo índice. Use entradas legadas de `names` como complemento quando a identidade estiver ausente dos índices lidos e o destino tiver sido validado. Compare os campos que o codec publica, incluindo o agregado. A hora de geração do serial e os tamanhos individuais omitidos em v3 ficam fora dessa comparação.
3. Reponha no candidato os itens confirmados no índice. Se um filho do serial vigente estiver ausente no índice, preserve o serial até a divergência poder ser explicada. O Desktop aceita a remoção do candidato quando encontra a mesma identidade em outro pai verificado ou confirma que a thread apontada pelo registro foi removida por `404`, com proteção para pastas ainda mapeadas. Timeout, falha de autenticação, `403` e `429` deixam a pasta pendente. Um serial existente que falha na validação também fica pendente, pois pode conter a única referência de um arquivo.
4. Antes de publicar, confira novamente o mapping, a mensagem mais recente do índice e as operações locais em curso. Se a pasta mudou, adie e releia. Essas conferências reduzem o risco de corrida entre clientes. Uma edição remota na mesma mensagem pode conservar seu snowflake, então o ID da última mensagem sozinho é insuficiente como controle de revisão.
5. Na correção por auditoria, envie uma nova geração do serial, confirme o mapping atualizado em `names` e depois atualize o cache e aposente a versão anterior. Para o Flutter, aproveite a publicação retomável com verificação do `.bin` e releitura do mapping. Se a resposta à atualização for perdida, confira qual geração o mapping aponta antes de descartar qualquer anexo. Depois de upload, movimentação, renomeação, restauração ou exclusão, mantenha pendente a atualização dos seriais dos pais afetados até a confirmação.

Se o item estiver ausente tanto dos metadados recuperáveis quanto dos seriais, a auditoria carece de uma referência para descobrir o item ou reconstruir sua identidade e seu pai. Registre localmente as inconsistências detectadas. A reparação atua sobre o serial e o mapping, preservando os payloads.

Veja no Desktop a [auditoria e as condições de reparo](../Organessonium/Organessonium/Services/AppRegistry.SerialAudit.cs), a [leitura e publicação](../Organessonium/Organessonium/Services/SerialIndexService.cs) e a [confirmação do mapping](../Organessonium/Organessonium/Services/AppRegistry.cs). Para a fila de operações entre dispositivos, consulte [Operações pelos seriais no Mobile](OPERACOES-SERIAIS-MOBILE.md).

## Onde implementar no Flutter

- **`lib/src/state/app_state.dart`**. Reuse a contagem e a reconciliação por pasta. Confira que a soma baseada no serial usa o agregado direto e só confirma o resultado completo quando todos os ramos necessários estiverem disponíveis. Acrescente a varredura de todos os índices como tarefa separada da abertura e da atualização do resumo.
- **`lib/src/repositories/folder_serial_repository.dart` e `lib/src/services/folder_serial_codec.dart`**. Reuse o cache e o codec existentes. Valide o digest dos bytes baixados e a identidade da pasta antes de instalar o serial no cache.
- **`lib/src/services/discord_rest_serial_publication.dart`**. Reuse a publicação por geração, com retomada, leitura da referência remota e verificação do anexo. Encaminhe para ela somente correções com pai, identidade e agregado confirmados.

## Aceite entre Desktop e Mobile

Em uma biblioteca autorizada no servidor real, valide estes casos com ambos os clientes usando a mesma configuração.

| Cenário | Resultado esperado |
| --- | --- |
| Duas pastas com o mesmo nome, um arquivo com versão retida e arquivos em Dispositivos e na Lixeira | Cada item aparece na pasta indicada pelo ID. A contagem inclui as três árvores e o total inclui versões e prévias sem contar Favoritos outra vez. |
| Filho presente no índice do pai e ausente no serial, com uma subpasta abaixo dele | A varredura repõe o filho. Ao reabrir, os dois clientes mostram o ramo com o mesmo total, sem reenviar os arquivos. |
| Anexo do serial alterado, metadado ilegível ou pasta movida durante a varredura | O último total completo permanece. A reparação espera uma leitura válida e não descarta a referência ainda utilizável. |
| Interrupção entre publicar a geração e confirmar `names` | Ao retomar, o Mobile lê o mapping e valida a geração indicada antes de instalar o cache ou remover a versão antiga. |
