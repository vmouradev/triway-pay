# Modelo de dados lógico

PostgreSQL é fonte transacional. Cada tabela de cliente tem `tenant_id` não nulo e FK/unique compostas onde aplicável. RLS como defesa adicional se validada com pooling e contexto de sessão; não substitui autorização. Migrations versionadas e revisadas. UUIDs opacos; UTC; valores `bigint` em centavos e moeda explícita.

| Tabela | Campos essenciais | Restrições |
|---|---|---|
| tenants | id, status, plan | PK id |
| memberships | tenant_id, subject_id, role | unique tenant/subject/role |
| api_clients | tenant_id, client_id, key_ref, scopes, revoked_at | unique tenant/client; não guardar segredo em claro |
| provider_accounts | tenant_id, id, provider, secret_ref, capabilities | unique tenant/id |
| payments | tenant_id, id, amount_minor, currency, state, version, merchant_ref | PK tenant/id; positive amount |
| payment_attempts | tenant_id, id, payment_id, provider_account_id, provider_ref, state, operation_key | unique operation_key no escopo PSP; FK tenant/payment |
| refunds | tenant_id, id, payment_id, amount_minor, state, provider_ref | FK tenant/payment; reservar limite transacionalmente |
| idempotency_records | tenant_id, operation, key_digest, request_digest, response_ref, status, expires_at | unique tenant/operation/key_digest |
| ledger_accounts | tenant_id, id, currency, account_type | PK tenant/id |
| journals | tenant_id, id, source_event_id, currency, posted_at | unique tenant/source_event_id |
| ledger_entries | tenant_id, journal_id, account_id, side, amount_minor | positive; FKs compostas; balanceamento na escrita controlada |
| outbox | event_id, tenant_id, type, version, payload, created_at, dispatched_at | PK event_id; índice pendentes |
| inbox | consumer, event_id, processed_at | unique consumer/event_id |
| provider_events | tenant_id, provider_account_id, external_event_id, body_digest, status | unique account/event ID |
| webhook_deliveries | tenant_id, event_id, subscription_id, attempts, next_attempt_at, status | unique subscription/event ID |
| statements / statement_lines | tenant_id, id, source, external_ref, amount, date, digest | dedup por fonte e versão |
| reconciliation_cases | tenant_id, id, state, evidence_refs, resolution | histórico de resolução |
| audit_events | tenant_id, seq, event_id, payload_digest, occurred_at | unique tenant/seq e event_id |
| checkpoints | tenant_id, tree_size, root_hash, key_id, signature, witness_ref | unique tenant/tree_size |
| ai_documents / chunks | tenant_id, doc_id, version, acl, provenance, embedding | filtro ACL antes de recuperação |

## Concorrência e retenção

Usar unique constraint como autoridade de idempotência; transações curtas e lock/versionamento para reserva de estorno e postagem. Não manter lock enquanto chama PSP. Outbox persistida com alteração local. Retenção da chave deve cobrir retry e janela de incerteza do PSP; após expiração, não aceitar reuso indiscriminado para operação ainda reconciliável. Arquivos originais criptografados em object storage, acesso temporário e auditado. Prazo de retenção por categoria aprovado juridicamente. Proibir dados pessoais em provas públicas; avaliar se compromisso criptográfico ainda pode ser dado pessoal vinculável.

## Migrações e evidências

Testar banco vazio, upgrade de versão anterior, backup/restore e invariantes após upgrade. Em produção usar expand/contract, evitar drop direto, documentar forward-fix. PII removível separada de fatos contábeis necessários; acesso e exportação sujeitos a política.
