# AI Firewall & VAEP — 009

Status: proposta | Release: R3 | Requisitos: FR-18 | Backlog: B23

## História e valor

Agente solicita intenção; serviço independente autoriza ou nega ação simulada.

## Escopo funcional e técnico

- Modelo: ExecutionIntent, AuthorizationReceipt, policyVersion, nonce, approvals.
- Contratos: Tool gateway, policy engine e executor com recibo assinado.
- Referência: [documento de desenho](../../docs/ai/03-vaep.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: Recibo alterado/expirado/reusado negado; mudança de estado revalidada; falha de política nega escrita.
- Testes mínimos vinculados: TC-08, TC-12, TC-15 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

- [x] Threat model específico do VAEP em [docs/security/07-vaep-threat-model.md](../../docs/security/07-vaep-threat-model.md): ativos, fronteiras, atores e 21 ameaças STRIDE ligadas a controle e teste reais, com as não mitigadas marcadas (autenticação do aprovador, apresentação da aprovação, DoS de verificação). Escopo: simulação. Não é revisão independente.
- [x] Schema fechado no núcleo em simulação.
- [x] Política determinística no núcleo em simulação.
- [x] Aprovação vinculada ao digest no núcleo em simulação.
- [x] Emissão de recibo assinado no núcleo em simulação.
- [x] Executor simulado em memória.
- [x] Avaliação adversarial defensiva: suíte determinística `AdversarialTests.cs` (recibo adulterado campo a campo, expiração no limite exato, replay de recibo e nonce, aprovação de outro digest, TOCTOU de estado e política, schema fechado e limites numéricos, texto com instruções tratado como dado, falha de política, store ou identidade negando, 32 execuções concorrentes com um único efeito). Dados sintéticos, sem rede. Não é red team, fuzzing nem prova formal. Não cobre aprovador autenticado, persistência entre processos nem a camada do LLM.

## Restrições e riscos

[ADR-020](../../docs/architecture/adr/020-vaep-core.md) e [política sintética](../../docs/security/06-vaep-policy.md). Identidade e aprovação são entradas confiáveis de teste. TC-15 cobre isolamento estrutural. Somente simulação inicialmente; escrita real exige aprovação e novo gate.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
