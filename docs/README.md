# Triway Pay — Escopo inicial de produto e engenharia

**Baseline:** 0.1 | **Data:** 13/12/2026 | **Estado:** proposta para validação | **Idioma:** português brasileiro

> Gateway de pagamentos API-first com orquestração de provedores, segurança em profundidade, registros verificáveis e inteligência artificial governada. Engineered for Trust.

Este pacote é documentação de planejamento, não código implementado, certificação, auditoria de segurança ou autorização para operar. Foi elaborado a partir do currículo e da evolução conceitual discutida com Victor Moura. O repositório de partida é [payment-gateway](https://github.com/vmouradev/payment-gateway); a tentativa de acesso nesta elaboração falhou. Nenhuma estrutura de código existente foi presumida como funcional. Triway Pay é nome de trabalho, sujeito a busca de anterioridade e disponibilidade.

## Comece aqui

1. Leia [visão](product/01-visao.md), [requisitos](product/02-prd.md), [escopo de releases](product/03-releases.md) e [decisões abertas](product/05-decisoes-abertas.md).
2. Revise [constituição](../.specify/memory/constitution.md), [AGENTS.md](../AGENTS.md) e [auditoria inicial](engineering/01-auditoria-inicial.md). Não sobrescreva arquivos existentes sem comparar.
3. Defina o primeiro PSP candidato, restrições contratuais e modelo de operação; nenhuma credencial real no ambiente local.
4. Execute o backlog da [Sprint 0](engineering/03-backlog.md); use as especificações em `specs/` na ordem numérica, ajustando-as ao inventário real.
5. Só habilite produção após os gates em [prontidão](operations/03-production-readiness.md) e [compliance](security/04-compliance.md).

## Mapa documental

| Área | Documentos |
|---|---|
| Produto | [Visão](product/01-visao.md), [PRD](product/02-prd.md), [Releases](product/03-releases.md), [Modelo comercial](product/04-negocio.md), [Decisões](product/05-decisoes-abertas.md) |
| Arquitetura | [System design](architecture/01-system-design.md), [Domínio](architecture/02-domain.md), [Dados](architecture/03-data.md), [API](architecture/04-api.md), [Eventos](architecture/05-events.md), [ADRs](architecture/adr/README.md) |
| Segurança | [Threat model](security/01-threat-model.md), [CryptoLedger](security/02-crypto-ledger.md), [Segurança de aplicações](security/03-appsec.md), [Compliance](security/04-compliance.md) |
| Inteligência | [Arquitetura de IA](ai/01-ai-architecture.md), [ContextCompiler](ai/02-context-compiler.md), [VAEP](ai/03-vaep.md), [Avaliação](ai/04-evaluation.md) |
| Engenharia | [Auditoria inicial](engineering/01-auditoria-inicial.md), [Vibe Coding](engineering/02-sdd.md), [Backlog](engineering/03-backlog.md), [Testes](engineering/04-testing.md), [Competências](engineering/05-portfolio.md) |
| Operações | [Infraestrutura](operations/01-infrastructure.md), [SRE e runbooks](operations/02-sre.md), [Production readiness](operations/03-production-readiness.md) |
| Interfaces | [UX e portais](ux/01-portais.md) |
| Especificações | [Índice de specs](../specs/README.md) |
| Governança | [Regras dos agentes](../AGENTS.md), [Constituição](../.specify/memory/constitution.md), [Referências](references.md), [Política de segurança](../SECURITY.md) |

## Convenções

P0 = essencial para fluxo financeiro seguro; P1 = primeiro diferencial; P2 = expansão; P3 = pesquisa. R0 = sandbox, R1 = piloto somente leitura, R2 = piloto transacional autorizado, R3 = expansão comercial. Prioridade não é autorização de lançamento. Todas as metas são hipóteses até serem medidas. Valores monetários em centavos BRL; horários persistidos em UTC. Links relativos funcionam após extrair o ZIP.
