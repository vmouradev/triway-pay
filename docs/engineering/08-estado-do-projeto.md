# Estado do projeto e decisões pendentes

Fotografia do código em 2026-12-14, escrita a partir do que existe na `main`, **não** é auditoria nem certificação. Itens marcados como "implementado" têm testes automatizados passando localmente (a CI do GitHub está sem executar por limite de cobrança). Nada foi validado com PSP real, dinheiro real ou em produção.

## Onde estamos no backlog

| Item | Estado | Observação |
|---|---|---|
| B00 auditoria inicial | Feito | `01-auditoria-inicial.md` |
| B01 ratificar constituição, specs, ADRs | **Pendente de você** | ADRs 001–013 estão como proposta |
| B02 build reproduzível e CI | Parcial | Build e testes locais; `ci.yml` existe mas não executa (cobrança) |
| B03 domínio Money, PaymentOrder, estados | Implementado | |
| B04 migrações e idempotência persistente | Implementado | PostgreSQL 17, testes com Testcontainers |
| B05 identidade e tenant | Implementado | Credenciais por API, escopos, tenant suspenso (403, ADR-011) |
| B06 POST/GET payments + PSP fake | Implementado | PSP real não existe (checkout hospedado, ADR-005) |
| B07 outbox, inbox, broker | Parcial | Outbox com quarentena e reenvio auditado (ADR-008, ADR-012); **sem broker** (decisão de adiar) |
| B08 tentativa, Unknown, confirmação | Implementado (fake) | Resultado incerto não faz fallback automático |
| B09 ledger balanceado | Parcial | Lançamento da captura; **estorno sem lançamento contábil** (exige contador) |
| B10 refund e reserva concorrente | Parcial | Núcleo, HTTP e worker; falta o lançamento do estorno no ledger |
| B11 webhooks | Egress completo; **ingress não** | Assinatura HMAC, anti-SSRF, segredos cifrados por endpoint (Vault Transit local), entrega com lease e retentativa, cadastro, rotação com teto de 7 dias, reenvio manual, desativação automática. Ingress de webhooks do PSP depende de um PSP real |
| B12 painel Blazor e OpenAPI | **Não iniciado** | O OpenAPI existente é só do projeto legado `PaymentGateway.Api` |
| B13 observabilidade e runbooks | Parcial | Log operacional com allowlist; faltam métricas, traces e runbooks escritos |
| B14–B23 | Não iniciados | CryptoLedger, testemunha, cyber range, release, conciliação, IA, PSP real, billing, multi-PSP |

Restos do template original (`src/PaymentGateway.*` e `workers/PaymentGateway.Worker`, com `WeatherForecast`) continuam no repositório; a remoção exige aprovação (AGENTS.md).

## Decisões que só você pode tomar

| # | Decisão | Recomendação |
|---|---|---|
| 1 | **Ratificar os ADRs 007–013** (hoje todos "Proposta") | Ratificar um a um, lendo as perguntas abertas abaixo |
| 2 | KMS de **produção** (hoje Vault Transit local, dev mode em memória) | Definir a hospedagem (você disse que vai procurar uma gratuita); exigir storage persistente, unseal, TLS e política mínima no lugar do token root |
| 3 | Licença do Vault (BUSL-1.1) ou alternativa **OpenBao** (MPL-2.0) | Revisão de licenciamento sua; a API do adaptador é compatível, mas não foi testada com OpenBao |
| 4 | Auditar a **leitura** do operador da plataforma (ADR-012) | Registrar leitura cross-tenant em trilha persistente |
| 5 | Privilégios do banco: papéis e `REVOKE` para tabelas append-only | Antes de qualquer produção |
| 6 | Janela de desativação de endpoint (ADR-013): conta da primeira falha da sequência | Manter; avaliar janela móvel se surpreender lojistas |
| 7 | Lançamento contábil do **estorno** e plano de contas | Precisa de contador |
| 8 | PSP real e ingress de webhooks | Depende da escolha do PSP |
| 9 | Remover o template legado `PaymentGateway.*` | Aprovar a remoção |
| 10 | CI do GitHub sem executar por cobrança | Resolver cobrança ou migrar para outro executor |

## Perguntas abertas por ADR (para a ratificação)

- **007 assinatura de webhook:** formato próprio `Triway-Signature: t=,kid=,v1=` com HMAC-SHA-256; aceitar o formato ou adotar um padrão externo?
- **008 quarentena do outbox:** 20 tentativas e backoff até 1 h antes de marcar `dead`; alerta de fila morta ainda sem canal.
- **009 retentativa e lease:** janela de cerca de 45 h (9 tentativas, de 30 s a 24 h, com jitter); sem teto por tenant e sem rate limit de reenvio.
- **010 segredos:** teto de sobreposição 7 dias, mínimo 24 h, no máximo 5 chaves válidas por endpoint; KMS de produção indefinido.
- **011 tenant suspenso:** muda o contrato (403 `tenant_suspended`); avisar clientes antes de produção.
- **012 operação da plataforma:** exceção consciente a "tenant só da identidade autenticada"; sem MFA, sem aprovação em dois passos, sem rate limit.
- **013 desativação automática:** critério de 10 falhas e 5 dias; aviso só a outros endpoints, à API e ao log; sem e-mail.

## Próximos passos sem decisão externa

1. **B12 (OpenAPI do `Triway.Pay.Api`):** exige adicionar `Microsoft.AspNetCore.OpenApi` (pacote oficial Microsoft, licença MIT); precisa de justificativa e aprovação da dependência. Alternativa sem dependência: documento escrito à mão com teste que falha se uma rota existir sem documentação.
2. **B13 (runbooks):** escrever runbooks de fila morta, endpoint desativado, vazamento de segredo e falha do Vault, sem dependência nova.
3. **Limpeza dos avisos CS8524** (4 `switch` em `WebhookEndpoints.cs`), em PR próprio.
