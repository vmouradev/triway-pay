# Risk & Cyber Defense — 010

Status: proposta | Release: R0/R3 | Requisitos: FR-19, FR-20 | Backlog: B16,B23

## História e valor

Segurança avalia alertas de abuso e demonstra controles em laboratório.

## Escopo funcional e técnico

- Modelo: RiskAssessment, SecurityEvent, incident, regras e score.
- Contratos: Regras server-side; dashboard de alertas; dataset sintético.
- Referência: [documento de desenho](../../docs/ai/04-evaluation.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: Cenários autorizados reproduzíveis; precisão/recall/FPR registrados; bloqueios determinísticos testados.
- Testes mínimos vinculados: TC-08, TC-10, TC-12, TC-13 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

- [ ] Criar cyber range isolado. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): exige infraestrutura isolada e autorização de teste.
- [ ] Definir baseline real. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): não há tráfego real; só dados sintéticos.
- [x] Regras/quotas no núcleo isolado sobre dados sintéticos.
- [x] Avaliação no núcleo sobre dados sintéticos com ajuste e teste separados.
- [ ] Alertas e runbook. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): o motor de risco não tem persistência nem integração com pagamentos ([ADR-019](../../docs/architecture/adr/019-risk-engine-core.md)), então não há eventos reais para alertar.

Fatia J de FR-19 conforme [ADR-019](../../docs/architecture/adr/019-risk-engine-core.md) e [catálogo e reprodução](../../docs/security/05-risk-rules.md). API, dashboard, persistência, integração com pagamentos e qualquer ML permanecem fora desta entrega. O laboratório isolado de B16 continua pendente. A suíte do núcleo cobre isolamento local e reprodução do digest. Os cenários completos de TC-08, TC-10, TC-12 e TC-13 exigem evidências próprias.

## Restrições e riscos

Sem atacar terceiros ou afirmar origem IA com certeza; sem decisão financeira baseada só em LLM.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
