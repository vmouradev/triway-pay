# SaaS & Operação Comercial — 012

Status: proposta | Release: R2/R3 | Requisitos: FR-21, FR-25 | Backlog: B22,B23

## História e valor

Cliente é provisionado, contrata plano e usa suporte/integrações com limites claros.

## Escopo funcional e técnico

- Modelo: Tenant, Plan, Subscription, Entitlement, UsageRecord.
- Contratos: Onboarding, quotas, billing e exportação; ERP via adaptador.
- Referência: [documento de desenho](../../docs/product/04-negocio.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: Entitlements server-side; cobrança de assinatura reconciliada; cancelamento/exportação; suporte definido.
- Testes mínimos vinculados: TC-08, TC-14 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

> **Status no portfólio:** a spec 012 é só hipótese de produto. Nenhum item comercial foi implementado, e nenhuma capacidade comercial é afirmada.

- [ ] Descoberta. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): sem mercado ou cliente reais.
- [ ] Contratos. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): sem contratos.
- [ ] Planos. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): preços seriam inventados. O tenant de desenvolvimento usa o plano sintético `localdev`.
- [ ] Metering. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): sem cobrança. O rate limit ([ADR-028](../../docs/architecture/adr/028-general-rate-limit.md)) é proteção, não medição comercial.
- [ ] Billing por PSP. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): depende de PSP real.
- [ ] App de cobrança do lojista. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): sem cobrança.
- [ ] Suporte. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): sem operação.
- [ ] Integração ERP opcional. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): sem cliente.

## Restrições e riscos

Preços hipotéticos; não prometer SLA sem capacidade ou custódia de dinheiro.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
