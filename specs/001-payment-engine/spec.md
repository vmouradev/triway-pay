# Payment Engine — 001

Status: proposta | Release: R0 | Requisitos: FR-02, FR-03, FR-04, FR-08, FR-09 | Backlog: B03–B08, B10

## História e valor

Integrador cria e consulta um pagamento Pix simulado; operador pode solicitar estorno elegível.

## Escopo funcional e técnico

- Modelo: Money, PaymentOrder, PaymentAttempt, Refund, idempotency_records, PSP fake.
- Contratos: POST/GET /v1/payments, POST /v1/payments/{id}/refunds, GET /v1/refunds/{id} e contrato Create/Query/Refund do PSP.
- Referência: [documento de desenho](../../docs/architecture/02-domain.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: 100 requisições concorrentes com mesma chave criam um pedido; payload diferente retorna 409; timeout mantém Unknown; estorno reserva limite.
- Testes mínimos vinculados: TC-01, TC-02, TC-03, TC-05, TC-06 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

- [x] Criar regras de domínio e testes (`PaymentOrder`, `PaymentState`, `Refund`; testes em Payments.Tests).
- [x] Persistir com constraints (migrações com CHECKs e chaves; TC01 com 100 requisições concorrentes, TC02, TC08 no PostgreSQL).
- [x] Implementar fake (`FakePaymentProvider`, portas em Connect).
- [ ] Adaptador do PSP real. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): nenhum PSP real foi escolhido (spec 011). O adaptador HTTP do simulador local cobre o contrato.
- [x] Checkout hospedado opcional no 202 de criação, com leitura limitada ao pagamento assinado, estados sem JavaScript e simulação apenas local ([ADR-035](../../docs/architecture/adr/035-hosted-checkout.md)).
- [x] Api (criar, consultar, listar e estornar; contrato em `docs/api/openapi.json` com teste de contrato).
- [x] Recuperação de estados após resultado incerto: `ResolveUnknownAsync` e `RecoverAsync` consultam o provedor pela chave de operação antes de reenviar ([ADR-023](../../docs/architecture/adr/023-psp-operation-key-strategy.md)), cobertos por `PaymentAttemptProcessorTests`, `RefundProcessorTests` e a suíte de contrato do simulador local. A conciliação com extratos de um PSP real está fora de escopo (ADR-027); a conciliação de extratos sintéticos é a spec 007.
- [x] Teste de estorno (RefundsHttpTests, RefundProcessor e dispatcher).

## Restrições e riscos

Não usar PSP real, não coletar cartão, não fazer fallback se resultado incerto.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
