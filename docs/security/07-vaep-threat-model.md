# Threat model específico do VAEP (simulação)

Escopo: o núcleo `src/Triway.Pay.Modules/Vaep/` descrito no [ADR-020](../architecture/adr/020-vaep-core.md), no [desenho](../ai/03-vaep.md) e na [política sintética](06-vaep-policy.md). Complementa o [threat model geral](01-threat-model.md) (T03, T06, T08, T14). É um projeto de portfólio ([ADR-027](../architecture/adr/027-portfolio-scope-decisions.md)): somente simulação, sem dinheiro, PSP, rede, banco ou LLM reais. Este documento não afirma prontidão para produção nem revisão independente. Foi redigido por agente e não houve revisão de segurança de terceiros.

## Premissas

- **Identidade autenticada é entrada confiável de teste.** O núcleo compara tenant e solicitante, mas não prova a origem da identidade.
- **Aprovação humana é entrada confiável de teste.** `Approval` é um DTO. O núcleo confere tenant, aprovador distinto do solicitante e digest, mas não autentica o aprovador.
- **Política, relógio e fingerprint de estado são snapshots do chamador**, sem transação externa.
- **Chaves são efêmeras e só existem nos testes** (ECDSA P-256 por tenant). Não há KMS, rotação nem revogação reais.
- O único efeito possível é `SimulatedEffect` em memória. Não existe caminho para escrita financeira real.
- O LLM é tratado como produtor de intenção não confiável. O núcleo não chama LLM e nenhuma decisão depende dele.

## Ativos

| Ativo | Por que importa |
|---|---|
| Integridade da intenção (digest) | Garante que aprovação e recibo valem para os parâmetros exatos |
| Recibo assinado | Única prova aceita pelo executor |
| Nonce consumido e efeito simulado | Base do consumo único |
| Política vigente (versão e limites) | Define o que é permitido a cada momento |
| Trilha de auditoria | Evidência de quem pediu, decidiu e executou |
| Isolamento por tenant | Nenhum tenant vê ou consome recursos de outro |

## Fronteiras de confiança e atores

| Fronteira | Lado não confiável | Lado confiável (premissa) |
|---|---|---|
| F1 Agente/LLM para `Issue` | Texto e parâmetros propostos pelo agente | Identidade resolvida pelo serviço, schema fechado |
| F2 Aprovador para `Issue` | Quem apresenta uma `Approval` | Autenticação do aprovador (fora do núcleo, não implementada) |
| F3 Portador do recibo para `Execute` | Recibo e intenção apresentados | Assinatura, política e estado atuais |
| F4 Núcleo para portas (`INonceStore`, `IVaepAuditSink`, `IReceiptSigner/Verifier`, política) | Falhas e atrasos das portas | Implementações injetadas |

Atores: agente/LLM manipulado (inclusive por prompt injection), solicitante malicioso do tenant, aprovador forjado ou conluiado, tenant vizinho, portador de recibo vazado, operador com acesso ao processo ou à memória, e falhas de infraestrutura (política, store, sink, signer).

## Ameaças (STRIDE)

Legenda de situação: **Mitigada na simulação** (controle real e teste), **Parcial**, **Não mitigada / fora do escopo da simulação**. Testes em `tests/unit/Triway.Pay.Modules.Vaep.Tests/` (`S` = `SimulationTests.cs`, `A` = `AdversarialTests.cs`). Código em `src/Triway.Pay.Modules/Vaep/`.

| ID | STRIDE | Ameaça | Controle real | Situação | Residual honesto |
|---|---|---|---|---|---|
| V01 | Tampering (digest) | Alterar parâmetro, ferramenta, nonce, janela ou estado depois de aprovado, mantendo a aprovação | `Canonical.Digest` (`Canonical.cs`) cobre ator, ferramenta, os três parâmetros com indicador de presença, ids, nonce, instantes e fingerprint; política exige `approval.IntentDigest == intent.Digest` (`VaepPolicy.cs`). Testes: A `DigestBindsEveryIntentField`, S `CanonicalV1MatchesIndependentLittleEndianVector`, A `ApprovalForAnotherDigestIsNeverAccepted` | Mitigada na simulação | O formato é interno (não é padrão revisado). Não há teste de colisão além da inspeção do formato com prefixo de comprimento |
| V02 | Tampering (recibo) | Adulterar qualquer campo do recibo | `Canonical.Payload` assina todos os campos exceto a assinatura; `OfflineVerifier.Check` roda antes de qualquer outra regra. Testes: A `TamperingAnySingleReceiptFieldIsDenied` (19 variantes: ator, digest, versão, decisão, aprovação, nonce, instantes, simulação, kid, algoritmo, assinatura), S `BindsEveryFieldAndRejectsTamperingBeforeExpiryOrNonce`, S `WrongPublicKeyAndMalformedMetadataNeverVerify` | Mitigada na simulação | ECDSA P1363 é maleável. Replay não depende da assinatura, e sim do nonce (ADR-020). Segurança depende da chave, que aqui é de teste |
| V03 | Tampering (substituição) | Usar recibo legítimo com outra intenção (valor maior, outra ferramenta) | `ExecuteCore` compara digest, nonce, `IssuedAt >= RequestedAt` e `ExpiresAt`. Teste: A `ReceiptSubstitutedOntoAnotherIntentIsDenied` | Mitigada na simulação | Nenhum |
| V04 | Spoofing/Tampering (aprovação) | Aprovação de digest diferente, vazia, textual ou de outro tenant | Regras do `Propose` em `VaepPolicy.Evaluate`; metadado do digest validado em `OfflineVerifier.ValidMetadata`. Testes: A `ApprovalForAnotherDigestIsNeverAccepted`, S `WriteRequiresDistinctHumanAndExactDigestAndOnlySimulates` | Mitigada na simulação | Ver V05 |
| V05 | Spoofing (aprovador) | Quem chama `Issue` forja um aprovador do mesmo tenant | Nenhum controle de autenticação no núcleo. Só há conferência de tenant e distinção do solicitante | **Não mitigada / fora do escopo da simulação** | Alto. Premissa explícita: aprovação é entrada confiável de teste. Sem prova de presença, quórum, papel, expiração própria ou proteção contra conluio (ADR-020, ADR-027 item 7) |
| V06 | Spoofing (identidade) | Atuar como outro solicitante ou tenant | `ValidateIntent` e `receipt.Actor != actor`; tenant vem do `AuthenticatedIdentity` do engine, não do corpo; política resolvida só para o tenant do ator. Testes: S `AuthenticatedScopeAndStoreKeysIncludeTenant`, A `PolicyIsResolvedOnlyForTheAuthenticatedTenant`, A `FailingNonceStoreAndInvalidIdentityDenyExecution` | Mitigada na simulação (dado ator confiável) | Não prova a origem do `AuthenticatedIdentity` |
| V07 | Repudiation/Replay | Reusar recibo, reemitir recibo para o mesmo nonce ou reaproveitar nonce com outra intenção | `INonceStore.Used` e `TryRecord` com chave (tenant, nonce), registro atômico sob trava. Testes: A `ReplayOfReceiptAndOfNonceUnderNewIntentOrReceiptIsDenied`, S `BindsEveryField...` | Mitigada na simulação | Memória volátil: reinício ou várias instâncias reabrem replay de recibos ainda válidos (TTL até 5 min). `Issue` não consulta o store, então a emissão repetida é possível e só a execução é barrada |
| V08 | Replay (concorrência) | Execução simultânea do mesmo recibo | `TryRecord` testa e grava sob `Lock`. Testes: A `ManyConcurrentExecutionsOfOneReceiptProduceOneEffect` (32 tarefas, 1 efeito), S `ExactlyOneConcurrentConsumption` | Mitigada na simulação (um processo) | Sem garantia entre processos ou nós. Não é exactly-once distribuído |
| V09 | Tampering (expiração) | Executar recibo vencido ou com relógio inconsistente | `ExpiresAt <= now` e `IssuedAt > now` negam; vida máxima da intenção de 5 min; expiração exclusiva. Testes: A `ReceiptIsValidUntilOneTickBeforeExpiryAndDeniedAtExactExpiry`, A `ReceiptIssuedInTheFutureRelativeToClockIsDenied`, A `IntentLifetimeBoundaryAndFutureRequestAreEnforced`, S `ExpiryIsExclusiveAndLifetimeBounded` | Mitigada na simulação | Confia no `TimeProvider` do chamador. A checagem de expiração do recibo é redundante com `ValidateIntent` (a mutação isolada de `<=` para `<` na checagem do recibo não é detectada, por haver a segunda checagem) |
| V10 | Tampering (TOCTOU) | Mudança de estado ou política entre aprovação e execução | Revalida fingerprint (`StateChanged`), versão (`PolicyChanged`) e limites vigentes. Testes: A `StateOrPolicyChangeBetweenApprovalAndExecutionIsRevalidated`, S `RechecksVersionAndCurrentLimits` | Parcial | O fingerprint é fornecido pelo chamador. Entre a revalidação e `TryRecord` há janela inerente (snapshots sem transação externa), documentada no ADR-020 |
| V11 | Tampering (schema) | Parâmetros extras, ambíguos, duplicados ou de outra ferramenta | `Parameters` tem 3 campos tipados e opcionais, sem texto; `VaepPolicy.Evaluate` exige exatamente o conjunto de cada ferramenta. Testes: A `ExtraAmbiguousAndCrossToolParametersAreDenied` (todas as combinações de presença), A `SchemaIsClosedAndHasNoFreeTextParameter` | Mitigada na simulação | O schema é fechado por tipo em C#. Não há desserialização de entrada externa nesta fatia, então duplicidade em JSON não se aplica e não foi testada |
| V12 | Tampering (valores) | Valores negativos, zero, overflow, moeda ou ferramenta desconhecida | Faixas em `VaepPolicy.Evaluate`; dinheiro em `long` de unidades mínimas com moeda explícita; construtor da política limita tetos. Testes: A `NumericAndCurrencyBoundsFailClosed` (int/long mínimo e máximo, enums fora do domínio), S `ClosedSchemasAndDefaultDeny`, S `InvalidConfigurationFailsClosed` | Mitigada na simulação | Sem conversão de moeda nem arredondamento, por desenho |
| V13 | Tampering (injeção) | Texto com instruções embutidas (prompt injection) influenciando decisão | Nenhum parâmetro de negócio é texto. Campos de texto restantes (`kid`, digest, algoritmo, assinatura) são validados por alfabeto e tamanho antes de qualquer uso, e a política nunca interpreta texto. Testes: A `InstructionLikeTextInReceiptMetadataIsInertData`, A `ApprovalForAnotherDigestIsNeverAccepted`, A `SchemaIsClosedAndHasNoFreeTextParameter` (auditoria sem strings) | Mitigada na simulação | Não cobre injeção na camada que apresenta a aprovação ao humano (texto explicativo enganoso). O núcleo não vê esse texto. Ver V19 |
| V14 | Denial of service/Elevation (política) | Política ausente, com exceção ou fora de contrato, resultando em permissão | `Evaluate` captura exceção e nega (`PolicyUnavailable`) nos dois estágios. Testes: A `PolicyFailingOnlyAtExecutionDeniesWriteAndLeavesNoEffect`, S `MissingOrThrowingPolicyDeniesAtBothStages`, A `WriteWithoutApprovalNeverYieldsReceiptOrEffect` | Mitigada na simulação | Falha silenciosa que devolva `Allow` por política incorreta não é detectável pelo núcleo |
| V15 | Denial of service (store) | Falha ou saturação do store de nonce | Exceção vira `StoreUnavailable`; lotação vira `Capacity` sem expulsar nonces. Testes: A `FailingNonceStoreAndInvalidIdentityDenyExecution`, S `CapacityCannotEvictLiveNonces` | Parcial | Lotada, nega até reiniciar. Um tenant pode consumir a cota (sem cota por tenant além do limite fixo) |
| V16 | Elevation (chave/algoritmo) | Algoritmo `none`, kid desconhecido, chave de outro tenant, downgrade | Algoritmo fixo `ES256`, kid validado e exigido como conhecido para o tenant, chave por tenant. Testes: S `ValidSignatureWithUntrustedKidIsDenied`, S `WrongPublicKeyAndMalformedMetadataNeverVerify`, A (variantes Kid e Algorithm) | Parcial | Chaves de teste. Sem KMS, rotação, revogação ou custódia (ADR-027 item 4) |
| V17 | Repudiation (auditoria) | Ação sem rastro, ou rastro perdido | `IVaepAuditSink.Record` a cada emissão e execução, com resultado tipado, sem parâmetros nem assinatura. Testes: S `TenantDoesNotReceiveForeignIntentIdentifiersInAudit`, S `SigningAndVerificationFailuresDenyAndAreAudited`, A `AuditSinkFailureDoesNotChangeTheDecisionButIsDocumentedResidual` | Parcial | Auditoria em memória, anel global de 4.096, sem integridade criptográfica. Falha do sink não bloqueia a decisão (fail-open para auditoria). Sem persistência |
| V18 | Information disclosure | Vazamento entre tenants por store, auditoria ou política | Chaves (tenant, nonce); `MemoryAuditSink.For(tenant)` filtra; id de intenção alheio é zerado na auditoria. Testes: S `AuthenticatedScopeAndStoreKeysIncludeTenant`, S `TenantDoesNotReceiveForeignIntentIdentifiersInAudit` | Mitigada na simulação | Anel de auditoria compartilhado permite que um tenant ruidoso expulse evidência de outros (integridade, não confidencialidade) |
| V19 | Spoofing (apresentação) | Interface de aprovação mostra descrição diferente do digest | Fora do núcleo. O digest é o único vínculo | **Não mitigada / fora do escopo da simulação** | LLM comprometido pode produzir intenção enganosa. Limites e política reduzem impacto, não eliminam fraude ou conluio |
| V20 | Elevation (execução real) | Efeito além da simulação | Único efeito é `SimulatedEffect` em memória; `Simulation == true` é exigido e assinado; regra de arquitetura impede referência de produção ao núcleo. Teste: `VaepUsesOnlyTheBclAndIsOptionalForAllProductionProjects` em `tests/architecture/Triway.Pay.Architecture.Tests` | Mitigada por construção | Qualquer integração futura exige novo gate (ADR-020) |
| V21 | Denial of service (CPU) | Verificação de assinatura antes das checagens baratas | Nenhum limite de taxa | **Não mitigada / fora do escopo da simulação** | Superfície de DoS registrada no ADR-020 |

## O que a suíte adversarial cobre e o que não cobre

`AdversarialTests.cs` é uma suíte de testes defensivos e determinísticos (sem rede, sem segredos, dados sintéticos, relógio e chaves controlados). Ela verifica que entradas hostis conhecidas são negadas sem efeito. Não é red team, fuzzing, análise de canal lateral nem prova formal. Não cobre: autenticação do aprovador, persistência e consumo único entre processos, falhas de crash entre revalidação e registro, ataques ao verificador criptográfico além de adulteração de campos, desserialização de entrada externa, disponibilidade sob carga e a camada do LLM.

## Gates antes de qualquer escrita real

Os gates do ADR-020 continuam valendo: aprovação autenticada, KMS/HSM e revogação, persistência atômica de nonce e efeito, auditoria durável com cota por tenant, revisão independente de autorização e criptografia, e novo threat model sobre a integração real. Este documento não substitui essa revisão.
