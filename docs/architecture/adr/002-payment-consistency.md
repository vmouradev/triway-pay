# ADR-002 — Idempotência e outbox

Status: proposto | Responsável: Victor Moura

Contexto: retries e falhas parciais. Decisão: unique constraints no PostgreSQL, journal e outbox atômicos, inbox e versão do agregado; Redis não é autoridade. Alternativa: cache idempotente ou transação distribuída. Consequência: retenção e reconciliação precisam ser explícitas; broker pode duplicar.

Aceite: revisão humana, teste relevante e registro das evidências. Revisar após auditoria do repositório ou mudança de risco.
