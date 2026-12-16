# ADR-008 — Quarentena e retry do outbox

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). Histórico: Proposta para revisão humana (rascunho de 2026-12-14)

**Responsável** — Victor Moura

## Contexto

O relay publica sempre o evento pendente mais antigo do tenant. Se um handler falhar de forma persistente para um evento, ele permanece no topo da fila e bloqueia todos os eventos seguintes do tenant (pagamento, estorno, ledger), mesmo os não relacionados.

## Opções

1. Manter a fila estritamente ordenada (atual): simples, mas um evento ruim paralisa o tenant.
2. Contador de tentativas, espera crescente por evento e dead-letter (prática de SQS, Kafka consumers e provedores de webhook).
3. Broker externo com DLQ: resolve, mas adiciona dependência e operação.

## Decisão (proposta)

Opção 2 no próprio PostgreSQL. A tabela `outbox` ganha `attempts`, `next_attempt_at`, `last_error_type` e `dead_at`. O relay só escolhe eventos vencidos (`dispatched_at IS NULL AND dead_at IS NULL AND next_attempt_at <= agora`), com `FOR UPDATE SKIP LOCKED`. Falha registra a tentativa, o tipo da exceção (nunca a mensagem) e reagenda com espera exponencial com teto e jitter. Após o limite de tentativas o evento recebe `dead_at` e deixa de ser selecionado. A ordem é garantida apenas por agregado (`aggregate_version`); consumidores toleram desordem e duplicação (já exigido pelo ADR-002).

## Consequências

- Um evento ruim não bloqueia os demais. Eventos de um mesmo agregado podem chegar fora de ordem após uma falha: consumidores devem usar `aggregate_version`.
- Eventos `dead` exigem alerta (quantidade e idade do mais antigo). O [ADR-012](012-platform-operations.md) implementa a consulta e o reenvio manual auditado, com até cinco replays por evento. Cada replay reinicia as tentativas normais e pode resultar em nova quarentena.
- Migração aditiva com valores padrão; rollback por forward-fix.

## Valores atuais no código

20 tentativas por evento; espera de 30·2ⁿ⁻¹ s com teto de 3600 s e jitter equal (entre 50% e 100% do intervalo), em `OutboxRetryPolicy`.

## Não verificado

Valores de limite e espera são proposta inicial, a calibrar com carga real.
