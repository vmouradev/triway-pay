# Messaging & Webhooks — 004

Status: proposta | Release: R0 | Requisitos: FR-06, FR-07, FR-08 | Backlog: B07,B11

## História e valor

Integrador recebe notificações verificáveis apesar de reentregas e falhas temporárias.

## Escopo funcional e técnico

- Modelo: Outbox, Inbox, ProviderEvent, WebhookDelivery.
- Contratos: Envelope v1, HMAC, dedup e contrato de PSP.
- Referência: [documento de desenho](../../docs/architecture/05-events.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: Crash entre publish/mark gera reentrega sem duplicar efeito; assinatura inválida negada; replay auditado; DLQ visível.
- Testes mínimos vinculados: TC-03, TC-04, TC-05, TC-09 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

- [x] Outbox na mesma transação do estado e relay em processo (`OutboxRelayService`, `OutboxRelay`), com retentativa, quarentena, atraso por tenant e despacho concorrente sem duplicar publicação. Testes de persistência em `MessagingPersistenceTests` e `OutboxRetryPolicyTests`.
- [x] Consulta da quarentena e replay manual com auditoria transacional e teto de cinco por evento, conforme [ADR-012](../../docs/architecture/adr/012-platform-operations.md). Ratificação humana pendente.
- [x] Consumidores com caixa de entrada (`InboxProcessor`) que deduplica por consumidor e desfaz recibo e efeito se o tratador falha: fan-out de webhooks (`WebhookFanOutHandler`) e ingestão de auditoria. Reentrega após falha coberta por `FailureAfterConfirmationRedeliversSameEventAndInboxDeduplicates`. Sem promessa de exactly-once distribuído.
- [x] Ingestão de eventos do PSP: webhook de entrada assinado, com deduplicação persistente e reconsulta ([ADR-025](../../docs/architecture/adr/025-local-psp-webhook.md)). Apenas o simulador local; PSP real fora de escopo (ADR-027).
- [x] B11a — assinatura e verificação HMAC de saída com chaveiro por porta, rotação e janela temporal.
- [x] B11a — política pura de destino, validação de respostas de DNS por porta e limite de redirects. Contratos propostos no [ADR-007](../../docs/architecture/adr/007-webhook-signature.md).
- [x] B11b — porta e adaptador HTTP com conexão ao IP aprovado, recusa de redirects e política de novas tentativas.
- [x] B11e — endpoints internos por tenant e relay em processo com fan-out idempotente. Eventos públicos e envelope no [ADR-007](../../docs/architecture/adr/007-webhook-signature.md#fan-out-b11e).
- [x] Desativação automática, aviso e reativação conforme [ADR-013](../../docs/architecture/adr/013-webhook-endpoint-auto-disable.md). Revisão humana pendente.
- [ ] Validar as restrições de egress no ambiente de implantação. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): não há ambiente de implantação. A política de destino (bloqueio de IPs privados, DNS validado, sem redirects) é testada em código.
- [x] Runbook de eventos mortos, endpoint desativado, vazamento de segredo e vault indisponível em [03-runbooks](../../docs/operations/03-runbooks.md). Falta o caso de egress bloqueado, ligado à validação do ambiente de implantação.

## Restrições e riscos

Nenhuma promessa de exactly-once distribuído; reprocessamento externo requer confirmação.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
