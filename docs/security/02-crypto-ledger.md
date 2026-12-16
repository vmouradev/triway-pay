# CryptoLedger — integridade verificável

Objetivo: detectar alterações, remoções e reordenação de eventos comprometidos em checkpoints independentes; não provar que uma venda existiu no mundo real, nem impedir todo ataque. Não substituir o ledger contábil. Não chamar implementação centralizada de blockchain.

## Protocolo candidato

1. Commit financeiro grava evento/outbox na mesma transação. Worker deduplica e ordena por sequência monotônica por tenant; lacunas geram alerta, não são ocultadas.
2. Serializar evento com formato canônico versionado (candidato RFC 8785; valores monetários em inteiros representáveis de forma inequívoca, ou strings decimais conforme schema). Incluir domínio, tenant opaco, seq, eventId, type, versão e compromisso de conteúdo; excluir PII/segredos. Preservar bytes canônicos ou prova de reconstrução.
3. Construir árvore Merkle append-only inspirada em RFC 9162, com separação de domínio de folhas/nós, SHA-256 e test vectors; usar biblioteca revisada. Não inventar primitivas.
4. Checkpoint contém logId, tamanho, raiz, tempo, versão, algoritmo, keyId e assinatura. Chave em KMS/HSM; serviço de assinatura com acesso restrito. Exportar chave pública e regras de verificação.
5. Publicar checkpoint em testemunha/armazenamento independente, com outra credencial/conta e política de retenção. Testemunha valida crescimento e prova de consistência; impedir equivocation ou detectar visões divergentes por comparação.
6. Verificador CLI independente recebe evento autorizado + prova + checkpoint confiável + chave pública; verifica canonicalização, inclusão, assinatura, consistência e vínculo de log. Não depende de consultar a API que gerou prova para obter a raiz confiável.

## Testes e limites

Prova de inclusão confirma compromisso em árvore; consistência confirma extensão do prefixo. Remoção no sufixo ainda não comprometido pode escapar; medir lag de checkpoint e reconciliar eventos/ledger versus sequências. A testemunha e KMS podem ser comprometidos; segregação e monitoramento reduzem risco. Hash de dado previsível não garante anonimato. Não publicar hashes de PII/valor previsível isoladamente. Política de chaves: rotação, publicação de histórico público, revogação, validação temporal, runbook de comprometimento.

Aceite: inclusão válida, alteração de valor falha, exclusão/reordenação de evento comprometido falha, chave errada falha, checkpoint retrocedido falha, split view detectada no cenário testado, restore preserva continuidade, CLI funciona offline com material exportado. Medir bytes/prova, p95 de verificação, atraso de checkpoint e overhead. Blockchain externa e ML-DSA ficam em pesquisa após revisão de custo e privacidade.

## Estado da implementação

B14/B15, núcleo, persistência e CLI da spec 005. Ver [ADR-015](../architecture/adr/015-crypto-ledger-core.md) e [ADR-016](../architecture/adr/016-audit-persistence.md), ambos propostos.

### Ingestão e persistência

O Host em Development com PSP Fake registra AuditIngestion no relay existente para o log `triway-dev`. O tenant vem do evento interno do outbox selecionado pelo relay para o tenant autorizado. O handler revalida o envelope com IntegrationEventCatalog. Nunca aceitar envelopes diretamente da API. A auditoria recebe todos os tipos internos, independentemente do filtro de webhooks. Identificadores de correlação e causa ficam fora do log.

IAuditCommitmentKey calcula HMAC-SHA256 sem exportar a chave. Entradas UTF-8 sem BOM, separadas por um byte zero, com GUIDs em formato N minúsculo e versão do agregado em decimal invariante.

- Tenant opaco usa `Triway.Pay.Audit.Tenant.v1` e tenantId.
- Compromisso usa `Triway.Pay.Audit.Content.v1`, tenantId, eventId, aggregateId, aggregateVersion e payload normalizado pelo schema, nessa ordem. O ID do evento diferencia conteúdos iguais. Apenas o identificador do evento, o tipo, a versão, o instante e os campos canônicos abaixo entram em claro. O verificador offline não recalcula o HMAC. Um digest legado de mesmo comprimento não é distinguível pela codificação.
- A chave DEV aleatória de 32 bytes dura uma instância. Reiniciar altera pseudônimos e compromissos, fragmenta sequências e pode causar conflito de replay. Restringir a bases descartáveis de uma instância até existir gestão estável de chaves em KMS.

PostgresAuditLogStore preserva bytes canônicos e hash de folha no PostgreSQL. Reenvio idêntico devolve seq e índice originais. O contador transacional por tenant e o advisory lock por log ordenam appends. FindGapsAsync inclui lacunas iniciais e finais até o contador. FindDuplicatesAsync consulta repetições de seq. Constraints únicas barram duplicatas na escrita. Os gatilhos nos eventos e checkpoints rejeitam UPDATE, DELETE e TRUNCATE. Um DBA privilegiado ainda pode desativá-los, daí a necessidade de checkpoint externo.

### Endpoint de provas

`GET /v1/audit/proofs/{eventId}` (escopo `audit:read`, somente leitura, `Cache-Control: no-store`) devolve os bytes canônicos do evento, a prova de inclusão e o último checkpoint assinado. O tenant vem só da identidade autenticada: o caso de uso GetAuditProof recalcula o pseudônimo do tenant com a chave de compromisso e busca o evento nesse tenant. Evento inexistente, de outro tenant ou com id inválido responde 404 idêntico. Evento já comprometido mas ainda sem checkpoint que o cubra responde 409 com `eventsBehind` e `lastCheckpointAt` (o atraso fica visível). Auditoria não registrada no ambiente responde 501. Divergência entre folhas gravadas e checkpoint assinado é falha de integridade (500), nunca uma prova. A reconstrução da árvore é linear e limitada por `maxLeaves` (acima dele a rota responde 503); a árvore do último checkpoint fica em cache e as reconstruções são serializadas, para que chamadas concorrentes não multipliquem o custo. `Cache-Control: no-store` vale para todas as respostas da rota, inclusive 401, 403 e 500. `leafIndex`, `size` e `eventsBehind` são posições no log global e revelam ao dono do evento o volume de atividade da plataforma (decisão aceita). Em desenvolvimento a chave de compromisso é efêmera: após reiniciar o Host, os eventos antigos passam a responder 404. A prova deve ser verificada offline com a chave pública do `keyId`; a rota não a distribui.

### Checkpoints

CreateCheckpoint reconstrói a MerkleTree em memória em tempo e espaço lineares. O parâmetro maxLeaves vale 100.000 por padrão. A leitura busca no máximo N+1 folhas e lança InvalidOperationException ao exceder N. Esse limite é uma escolha inicial sem benchmark. Evoluir para subárvores persistidas. A assinatura usa o horário UTC truncado a microssegundos para sobreviver à releitura. O primeiro checkpoint exige folhas. Os próximos exigem crescimento estrito, tempo não decrescente e preservação da raiz anterior. A prova de consistência fica junto do novo checkpoint. AuditLogTests verifica inclusão e consistência com OfflineVerifier e detecta alteração de um byte no banco.

### Verificador offline `audit-verify`

A ferramenta em `tools/Triway.Pay.AuditVerify` usa .NET 10 e o módulo Audit. Prepare o executável em ambiente de build com `dotnet build tools/Triway.Pay.AuditVerify -c Release`. Copie a pasta `bin/Release/net10.0` inteira para a máquina com runtime .NET 10. Execute localmente, com arquivos em disco local e sem compartilhamentos ou volumes remotos. Não precisa de Host, banco, rede ou chave privada.

Exemplo com nomes sintéticos, a partir da pasta do executável em PowerShell.

```powershell
.\audit-verify.exe --proof prova.json --event evento.bin --public-key demo.pem
.\audit-verify.exe --proof prova.json --event evento.bin --public-key chave.json --previous anterior.json --consistency caminho.json
$LASTEXITCODE
```

- `prova.json` é o corpo completo da resposta 200 no schema AuditProof v1. Guarde também os bytes canônicos do evento autorizado em `evento.bin`. Para stdin binário use `--event -` e encerre o fluxo com EOF. Evite conversão para texto, BOM ou quebra de linha adicional. A ferramenta compara os bytes com o campo `event` decodificado de Base64, o UUID com o identificador canônico e `leafIndex` com a posição da inclusão.
- Obtenha a chave pública P-256 e o identificador por canal confiável independente. Use um único bloco PEM `PUBLIC KEY` em `demo.pem` (nome sem extensão define o kid `demo`) ou JSON `{"kid":"demo","publicKey":"<SPKI DER em Base64>"}`. O kid deve coincidir exatamente com `checkpoint.keyId`. Nunca forneça material privado.
- `anterior.json` contém o objeto `checkpoint` já autenticado e guardado pelo auditor. O verificador confia nessa referência e não revalida sua assinatura. `caminho.json` contém os bytes canônicos de `Proof.Encode()` para consistência v1 entre os dois tamanhos, sem quebra de linha. Obtenha o caminho separadamente. A rota entrega apenas inclusão. Informe ambos para verificar continuidade. Sem histórico, uma prova antiga válida pode ser reapresentada.
- Limites por entrada de 64 KiB para resposta, chave e checkpoint anterior, 8192 bytes para evento (inclusive stdin) e consistência. JSON em UTF-8, objetos fechados, sem campos duplicados. O CLI escreve somente o nome do resultado em uma linha.

| Saída | Resultado | Interpretação |
| ---: | --- | --- |
| 0 | Valid | Verificação aprovada para as entradas fornecidas |
| 2 | UsageError | Opções ausentes, repetidas ou inválidas |
| 3 | InvalidInput | Falha de leitura, formato inválido ou chave inadmissível |
| 4 | InputTooLarge | Limite excedido |
| 10 | InvalidEventEncoding | Evento fora do perfil canônico |
| 11 | InclusionFailed | Inclusão inválida ou divergência de bytes, índice ou ID |
| 12 | SignatureInvalid | Corpo ou assinatura do checkpoint inválido |
| 13 | UnknownKey | Identificador da chave desconhecido |
| 14 | LogMismatch | Logs diferentes |
| 15 | CheckpointRollback | Tempo ou tamanho retrocedeu |
| 16 | ConsistencyFailed | Histórico incompleto ou caminho inconsistente |
| 70 | InternalError | Falha inesperada do verificador (nunca Valid; a mensagem não é impressa) |

**Alcance de `Valid`:** vale somente em relação à chave pública e ao checkpoint obtidos por um canal confiável. O verificador não fixa o `logId`/tenant esperado (uma prova válida de outro log assinada pela mesma chave também retorna `Valid`; confira o `logId` por fora), não revalida o checkpoint passado em `--previous` e não há testemunha externa, então um ataque de visão dividida (split-view) não é detectado. Uma prova antiga e válida continua válida.


### Medição em desenvolvimento

Medição de 2026-12-16 feita por `AuditMeasurementTests` (tests/integration/Triway.Pay.Modules.Payments.Persistence.Tests). Ambiente: Windows 11, PostgreSQL 17 em container (Testcontainers, Docker Desktop), 2 processadores lógicos para o .NET (`DOTNET_PROCESSOR_COUNT=2`), cliente e banco na mesma máquina. Três execuções do mesmo teste; cada célula mostra os valores das execuções 1 / 2 / 3, sem agregação.

**Avisos:** é uma medição de ambiente de desenvolvimento, não um benchmark. Não representa produção, não passa por rede, não tem carga multi-tenant (um tenant, um log), usa chave de desenvolvimento e não é comparada com nenhuma meta. Os testes afirmam somente correção (eventos persistidos, sem lacunas nem duplicatas, provas válidas offline, lag zero após checkpoint), nunca tempo.

Append (1.000 eventos por log, um log novo por linha):

| Concorrência | Total (ms) | Eventos/s | p50 (ms) | p95 (ms) | Máximo (ms) |
|---|---|---|---|---|---|
| 1 | 4841,8 / 4381,2 / 4305,3 | 206,5 / 228,2 / 232,3 | 4,17 / 3,70 / 3,70 | 5,65 / 5,25 / 4,78 | 295,27 / 260,78 / 240,75 |
| 8 | 2845,5 / 3020,5 / 2979,7 | 351,4 / 331,1 / 335,6 | 21,75 / 23,24 / 23,36 | 33,65 / 30,63 / 26,91 | 48,38 / 49,10 / 46,46 |

O máximo com concorrência 1 é muito maior que o p95; a causa não foi investigada (aquecimento da primeira chamada é uma hipótese, não verificada). A vazão com concorrência 8 não escala de forma linear; não foi investigado se os appends do mesmo log se serializam no banco.

Checkpoint e provas (o log é criado em duas metades: checkpoint A na metade, depois o checkpoint B no tamanho final; tempos em ms):

| Folhas | Criar checkpoint B (leitura, reconstrução da árvore, consistência, assinatura e gravação) | Prova de inclusão a frio (consulta e reconstrução da árvore) | Prova de inclusão com árvore em cache | Verificação offline de inclusão e de consistência com A |
|---|---|---|---|---|
| 100 | 8,6 / 8,7 / 8,3 | 3,3 / 3,0 / 3,1 | 1,9 / 1,7 / 1,8 | 1,96 / 2,08 / 1,98 |
| 1.000 | 31,2 / 30,3 / 47,0 | 17,5 / 17,9 / 17,6 | 3,2 / 2,6 / 3,0 | 7,02 / 5,53 / 5,47 |
| 5.000 | 86,2 / 88,1 / 79,3 | 36,5 / 21,3 / 22,1 | 2,7 / 2,5 / 3,1 | 1,89 / 1,93 / 2,09 |

Todas as provas medidas foram verificadas com `OfflineVerifier` (resultado `Valid`). O tempo de verificação offline inclui a primeira chamada de cada execução e, por isso, o valor de 1.000 folhas pode conter custo de aquecimento do JIT.

Lag (log de 100 eventos, depois mais 50; consulta feita com o caso de uso real `GetAuditProof`, que a rota `GET /v1/audit/proofs/{eventId}` traduz em 409; a tradução HTTP não foi exercida nesta medição). Lag é o número de folhas menos o tamanho coberto pelo último checkpoint:

| Situação | Lag | Prova do evento mais novo |
|---|---|---|
| 100 eventos, sem checkpoint | 100 | PendingCheckpoint (100 atrás, sem data de checkpoint) |
| Após o checkpoint | 0 | Found |
| Mais 50 eventos | 50 | PendingCheckpoint (50 atrás); evento antigo continua Found |
| Após o segundo checkpoint | 0 | Found |

O lag foi idêntico nas três execuções. O tempo até a cobertura depende de quem cria o checkpoint; nenhum processo agenda checkpoints hoje, portanto não há medição de lag em tempo (segundos), apenas em eventos.

### Não feito

Testemunha externa, subárvores persistidas, rate limit da rota, KMS/HSM real, rotação e revogação, agendamento de checkpoints (nenhum processo cria checkpoints sozinho hoje), distribuição da chave pública (a rota devolve só o `keyId`), alertas de lacuna e recuperação testada permanecem pendentes. KMS/HSM e testemunha externa estão fora do escopo do portfólio (ADR-027). Benchmarks de produção, carga multi-tenant e lag em tempo não foram feitos (ver Medição em desenvolvimento).

### Contrato v1

Objetos fechados em UTF-8 sem BOM nem espaços opcionais. As chaves ASCII abaixo já estão em ordem ordinal de unidades UTF-16 conforme [RFC 8785](https://www.rfc-editor.org/rfc/rfc8785). Não normalizar Unicode. Escapar aspas, barra invertida e controles U+0000 a U+001F com os escapes curtos quando disponíveis e `\u00xx` minúsculo nos demais casos. Rejeitar substitutos isolados, duplicatas, campos extras ou ausentes, null, booleanos, frações, expoentes e versões desconhecidas. Leitura de evento e prova exige igualdade byte a byte após recodificação. Limites de 8192 bytes por documento e 1 a 256 unidades UTF-16 por texto livre. Inteiros decimais sem zeros iniciais. Instantes UTC no padrão `yyyy-MM-ddTHH:mm:ss.fffffffZ`. Hashes SHA-256 de 32 bytes em hexadecimal minúsculo.

- Evento em ordem de emissão — `contentCommitment, eventId, formatVersion, logId, occurredAt, schemaVersion, seq, tenant, type`. Versão de formato 1, schemaVersion Int32 positivo e seq por tenant de 1 a 9007199254740991. Os demais campos são strings. O produtor fornece o compromisso HMAC-SHA256 de 32 bytes em hexadecimal minúsculo conforme a ingestão v1 e identificadores opacos. Nenhum conteúdo bruto, PII ou segredo. A biblioteca não verifica a origem do compromisso nem classifica texto sensível. O schema de conteúdo deve usar inteiros em unidades mínimas ou strings para dinheiro e explicitar a moeda.
- Prova — `{"formatVersion":1,"kind":"inclusion","nodes":[],"position":0,"size":1}`. A única matriz permitida é nodes, até 32 hashes em ordem da folha para a raiz conforme PATH ou SUBPROOF. Size é o tamanho final Int32 não negativo. Position é índice de base zero para inclusion ou tamanho anterior para consistency. O tamanho anterior zero usa caminho vazio e raiz anterior SHA-256 do vazio. Tamanhos iguais exigem caminho vazio e raízes iguais. TryRead valida a codificação. A verificação exige caminho exato e vínculo aos tamanhos dos checkpoints.
- Corpo do checkpoint em ordem de emissão — `algorithm, formatVersion, keyId, logId, root, size, time`. Versão 1 e size como inteiros. Os demais campos são strings. Assinar os bytes ASCII de `Triway.Pay.Audit.Checkpoint.v1` seguidos por um byte zero e pelo corpo canônico. Algoritmo `ECDSA-P256-SHA256-P1363`, assinatura externa ao corpo em Base64 com padding, 64 bytes r || s. Chaves públicas SPKI DER identificadas por keyId.

### Confiança e evidência

O chamador fornece o checkpoint por canal independente e o mapa confiável de chaves por identificador exato. OfflineVerifier autentica o checkpoint e verifica log e inclusão. Para detectar retrocesso, fornecer também o último checkpoint já autenticado e uma prova de consistência. O tempo e o tamanho não podem diminuir. Sem histórico independente, uma assinatura antiga válida pode ser reapresentada. Comparar checkpoints do mesmo log permite detectar raízes divergentes para o mesmo tamanho.

Os vetores de referência cobrem tamanhos 0 a 17. A [série pública CT](https://github.com/google/certificate-transparency/blob/master/python/ct/crypto/merkle_test.py#L25-L44) termina a oitava folha em 6f. A série Python local termina essa folha em 69 e acrescenta bytes individuais de 08 a 10 em hexadecimal. As primeiras sete raízes coincidem.
