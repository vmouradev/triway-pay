# ADR-019 — Núcleo determinístico de risco

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

**Proposta** para a spec 010, FR-19. Pendente de revisão humana.

## Contexto

T07 cobre abuso automatizado e T14 cobre estornos indevidos. Precisamos explicar e reproduzir decisões antes de avaliar qualquer uso financeiro. O módulo Risk depende apenas da BCL do .NET 10. Os testes de arquitetura impedem referências de produção, inclusive do Host e dos módulos de pagamento.

## Decisão

O chamador confiável deve construir `RiskIdentity` com tenant e sujeito opaco da identidade autenticada. O núcleo valida GUIDs e categorias. A autenticação fica fora desta fatia. Falhas anônimas sem identidade confiável ficam de fora. A exceção de operações do ADR-012 não se estende a Risk.

Cada evento alimenta regras puras conforme a [política versionada](../../security/05-risk-rules.md). O score inteiro saturado em 100 só pode elevar Allow a Review para análise humana. Exclusivamente a quota excedida produz Block. O resultado não executa nenhuma operação. Não há ML, LLM ou decisão financeira automatizada.

Conforme ADR-006, `IRiskWindowStore` registra e conta atomicamente por (tenant, sujeito). O adaptador local mantém até 1024 pares e 256 eventos recentes por par por padrão. Descarta o evento mais antigo em excesso sem reduzir a quota fixa. Com a capacidade cheia, substitui o histórico menos recente somente se expirado. Recusa novas chaves na falta de espaço e eventos que reabririam histórico descartado. Redis ou PostgreSQL futuros devem preservar atomicidade, isolamento e limites atrás da porta.

Para reproduzir, usar estado inicial vazio, mesma política, limites de memória, sequência ordenada e mesmas leituras de `TimeProvider`. O digest SHA-256 da BCL cobre a avaliação. A codificação v1 usa BinaryWriter UTF-8 com strings prefixadas por comprimento, inteiros little-endian e ordem definida em `RiskAssessment.ComputeDigest`. Inclui domínio de formato, IDs N, score, nível, versão, ticks UTC, quantidade e sinais por código ordinal. O digest permite comparar resultados. Autenticidade, integridade do histórico e prova independente exigem outros controles.

## Alternativas e riscos

A janela fixa usa um contador por par e facilita replay. Um token bucket suavizaria rajadas na fronteira, com estado adicional de reposição. Descartar sujeitos ativos permitiria reiniciar quotas. Bloquear pelo score composto aumentaria o risco de impedir pagamento legítimo por sinais correlacionados.

Falsos positivos, adaptação adversária aos limites, rajadas entre janelas, truncamento do histórico e disputa pela capacidade global exigem avaliação antes de integração. Reinício perde contadores e instâncias distintas divergem. A taxa de solicitações de estorno é uma aproximação e não mede estornos confirmados. Segregação, aprovação e auditoria continuam necessárias. O conjunto sintético não estabelece baseline real, resistência universal ou autoria por IA.

## Pré-requisitos de integração e limites aceitos (revisão independente)

Nada abaixo bloqueia o núcleo, que não está ligado ao fluxo de pagamento. **Tudo abaixo precisa ser decidido por uma pessoa antes de ligar o motor a qualquer decisão financeira**, e a política de bloqueio e de falha exige revisão humana.

- **Disponibilidade entre tenants:** `maxSubjects` do adaptador em memória é global. Um tenant que crie muitos sujeitos na janela faz novas chaves de qualquer tenant falharem. Antes de integrar: teto por tenant ou eviction por tenant.
- **Evasão por truncamento:** a fila de eventos por sujeito mistura os tipos e é limitada a `maxEvents`. Inundar com falhas de autenticação expulsa pagamentos e estornos da janela, e limiares maiores que `maxEvents` nunca disparam (a quota usa contador fixo e não é afetada). Antes de integrar: validar limiares contra `maxEvents` na composição ou usar contadores por tipo.
- **Sem idempotência por evento:** `SecurityEvent` não tem `eventId`; um retry do chamador conta duas vezes e pode gerar `Block` falso. Antes de integrar: identificador do evento e deduplicação (o AGENTS.md exige idempotência em escrita financeira).
- **Falha não tipada:** evento futuro, fora de ordem ou sem capacidade lança exceção; não há resultado tipado conservador (`RiskUnavailable`). O chamador deve decidir se nega, libera ou envia a revisão. Duas threads no mesmo sujeito podem causar "out of order" falso porque `evaluatedAt` é lido fora do lock.
- **Digest:** agora inclui o fingerprint SHA-256 dos parâmetros da política (duas políticas com a mesma versão e limiares diferentes têm digests diferentes). Ainda não cobre o evento de entrada e usa `Enum.ToString()` (renomear um enum muda o digest).
- **Fail-open documentado:** moeda sem limite ou pagamento sem valor não gera sinal; não há soma de valores, então estruturação em parcelas abaixo do limite não é detectada; o atributo `Channel` ainda não é usado por nenhuma regra.
- **Quota de janela fixa** permite até 2x na fronteira entre janelas, e `earliestNewHistory` é global.
- **Métricas sintéticas:** o dataset de avaliação tem poucas linhas escritas à mão por quem conhece o motor; recall e FPR obtidos ali são um teste de regressão do harness, **sem valor estatístico** e sem relação com desempenho real. O split de treino não é usado (não há treino). PR-AUC e calibração não foram implementados. O `Counts` do harness divide por zero se não houver positivos ou negativos.
- **Numeração:** este ADR é o 019; 017 (conciliação) e 018 (ContextCompiler) estão em PRs separados.
