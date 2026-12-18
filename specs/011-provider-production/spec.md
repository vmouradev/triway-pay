# PSP real & Orquestração — 011

Status: proposta | Release: R2/R3 | Requisitos: FR-14, FR-15, FR-16 | Backlog: B21,B23

## História e valor

Cliente recebe pagamento por PSP contratado e acompanha estado sem duplicação.

## Escopo funcional e técnico

- Modelo: ProviderAccount, capabilities, routing policy, attempt.
- Contratos: Adaptador versionado Create/Query/Refund; checkout hospedado; webhook verificado.
- Referência: [documento de desenho](../../docs/operations/03-production-readiness.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: Homologação e gates aprovados; primeira integração real limitada; segunda selecionada só quando elegível; sem fallback cego.
- Testes mínimos vinculados: TC-03, TC-05, TC-06, TC-09, TC-13 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

> **Status no portfólio:** a spec 011 permanece como desenho. Existem o simulador local, seu webhook, os testes de contrato e o [modelo HTTP v1](../../docs/architecture/adr/035-http-psp-template.md). Nenhum PSP real, credencial, homologação ou piloto.

- [x] Comparar PSPs (estudo, não decisão). Rascunho preliminar em [docs/operations/04-psp-comparison.md](../../docs/operations/04-psp-comparison.md); nenhum PSP real foi escolhido nem integrado; o simulador local é o adaptador de referência.
- [ ] Contratos e escopo. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): não há contrato com PSP.
- [ ] Sandbox parcial. [Simulador local](../../docs/architecture/adr/024-local-psp-simulator.md) em Development. Sandbox do fornecedor pendente.
- [x] Testes de contrato. A suíte reutilizável `IPaymentProviderContract` cobre Fake, LocalPsp em loopback e HttpPsp com servidor em memória. O futuro adaptador real deve herdar a suíte e executá-la no sandbox do fornecedor.
- [ ] Webhook verificado (parcial). Apenas LocalPsp em Development, com assinatura, deduplicação persistente e reconsulta na conta original conforme [ADR-025](../../docs/architecture/adr/025-local-psp-webhook.md). Ingestão do fornecedor e revisão humana pendentes.
- [ ] Homologação. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): exige PSP real.
- [ ] Piloto limitado. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): não há cliente nem operação real.
- [ ] Reavaliar multi-PSP. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): depende de PSP real.

## Restrições e riscos

Sem credencial real em dev; não iniciar fluxo financeiro sem aprovação.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
