# API pública — contrato candidato v1

A fonte do contrato HTTP implementado é [docs/api/openapi.json](../api/openapi.json). A tabela abaixo inclui também rotas candidatas.

Base `/v1`. JSON UTF-8, HTTPS, autenticação OIDC para usuários e credenciais de serviço com escopos. Tenant resolvido server-side; IDs no body nunca elegem tenant. OpenAPI gerado/testado contra implementação. `Idempotency-Key` obrigatório em POST financeiro. `X-Correlation-Id` validado ou gerado. Rate limits por tenant/cliente e operação. Paginação por cursor.

| Método / rota | Escopo | Resultado |
|---|---|---|
| POST /v1/payments | payments:write | 202, ordem persistida + link |
| GET /v1/payments/{id} | payments:read | 200 estado atual |
| GET /v1/payments | payments:read | 200 lista paginada |
| POST /v1/payments/{id}/refunds | refunds:write | 202 pedido de estorno |
| GET /v1/refunds/{id} | payments:read | 200 estado de estorno |
| POST /v1/provider-webhooks/{account} | identidade PSP | 2xx após durabilidade e verificação; não usa credencial lojista |
| GET /v1/ledger/journals | ledger:read | 200 lançamentos paginados por data e ID decrescentes |
| GET /v1/ledger/journals/{journalId} | ledger:read | 200 lançamento e partidas ou 404 para ID inexistente ou de outro tenant |
| GET /v1/audit/proofs/{eventId} | audit:read | 200 prova ou 202 se checkpoint pendente |
| POST /v1/reconciliation/imports | reconciliation:write | 202 importação; candidatos são os pagamentos capturados do tenant por provedor e período (ADR-031); linhas sem par viram caso de revisão; 422 `PeriodTooLong` ou `CandidateLimit` |
| GET /v1/reconciliation/cases | reconciliation:read | 200 divergências |
| POST /v1/reconciliation/cases/{id}/decisions | reconciliation:decide | 200 decisão; `Aprovado` com ajuste lança no razão interno na mesma transação, com limite e unicidade (ADR-029); 409 ou 422 nas recusas |
| POST /v1/credentials | credentials:manage | 201 credencial nova com escopos delegados pelo chamador; segredo só nesta resposta (ADR-030) |
| POST /v1/credentials/{clientId}/rotate | credentials:manage | 200 credencial nova; a antiga vale até o fim da transição (ADR-026, ADR-030) |
| POST /v1/credentials/{clientId}/revoke | credentials:manage | 204 revogação imediata |
| POST /v1/copilot/queries | ai:query | resposta com fontes ou abstinência |

A consulta do ledger aceita `limit` de 1 a 100 (padrão 25). Passe `nextCursor` como `cursor` até receber nulo. Cursor inválido, de outra instância ou de outro tenant resulta em 400. O detalhe traz `sourceEventId`, `reversesJournalId` (nulo quando não há estorno de outro lançamento) e `entries` com conta, lado, valor em unidades mínimas e moeda.

Exemplo sintético (Pix fake):

```http
POST /v1/payments
Authorization: Bearer <token-de-teste>
Idempotency-Key: order-demo-001
Content-Type: application/json

{"amountMinor":50000,"currency":"BRL","method":"pix","merchantReference":"demo-001"}
```

```json
{"id":"pay_demo_001","state":"created","amountMinor":50000,"currency":"BRL","statusUrl":"/v1/payments/pay_demo_001"}
```

202 significa aceita para processamento, nunca aprovada pelo PSP. Repetição mesmo corpo retorna referência estável; mudança semântica gera 409. Definir canonicalização do request digest e política de validade na spec. 400 inválido, 404 objeto inexistente ou invisível ao tenant, 409 conflito, 422 regra de negócio, 429 limite, 503 indisponível. Erros em Problem Details sem stacktrace/segredos. SDK não repete POST sem manter a mesma chave; consultar status após timeout.

### Erros de credenciais de serviço

As rotas protegidas de pagamentos e estornos usam `application/problem+json`. O tenant vem do cadastro da credencial autenticada. O corpo e o cabeçalho `X-Tenant-Id` não alteram essa escolha.

| HTTP | Condição | Resposta |
|---|---|---|
| 401 | Credencial ausente, inválida, revogada ou desconhecida | Mesmo corpo genérico e `WWW-Authenticate: Bearer` em todos os casos |
| 403 | Credencial válida de tenant suspenso | Campo `code` igual a `tenant_suspended`, sem dados do tenant |
| 403 | Credencial válida de tenant ativo sem o escopo exigido | Erro genérico de acesso negado |

Conforme o [ADR-011](adr/011-suspended-tenant-status.md), a suspensão passa de 401 para 403 na v1. A API bloqueia a operação antes de qualquer escrita financeira. Clientes devem tratar `tenant_suspended` como restrição de acesso e evitar renovar a credencial automaticamente.

Webhook de saída: corpo serializado estável, eventId, timestamp, keyId, assinatura HMAC-SHA-256 sobre formato especificado; comparação constante, tolerância temporal e dedup persistente pelo receptor. Rotação aceita janela de chave anterior. Validação de destino e egress contra SSRF (inclusive resolução DNS e redirects). Não habilitar URLs privadas/arbitrárias sem política explícita.
