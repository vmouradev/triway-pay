# Conciliação Financeira — 007

Status: proposta | Release: R1 | Requisitos: FR-11, FR-12, FR-23 | Backlog: B18, B21

## História e valor

Operador importa extrato autorizado, visualiza matches e resolve divergências.

## Escopo funcional e técnico

- Modelo: Statement, StatementLine, Match, Discrepancy, evidenceRef.
- Contratos: POST /v1/reconciliation/imports; GET /v1/reconciliation/cases; GET /v1/reconciliation/cases/export; POST /v1/reconciliation/cases/{id}/decisions.
- Referência: [documento de desenho](../../docs/architecture/03-data.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: Importação repetida não duplica; match determinístico por referência/moeda/valor; ambíguos vão para revisão; ajuste aprovado e auditado.
- Testes mínimos vinculados: TC-08, TC-16 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

- [x] CSV sintético v1.
- [x] Adaptador de leitura do CSV v1.
- [x] Validação de totais por moeda.
- [x] Matching com candidatos no núcleo.
- [x] Fila de revisão.
- [x] Persistência PostgreSQL de extrato, linhas, casos e histórico por tenant, com replay por SHA-256.
- [x] POST /v1/reconciliation/imports para CSV sintético v1.
- [x] GET /v1/reconciliation/cases com filtro de estado e cursor.
- [x] POST /v1/reconciliation/cases/{id}/decisions com ajuste apenas como dado (histórico; superado pelo lançamento abaixo).
- [x] Fonte de candidatos por provedor e período ([ADR 031](../../docs/architecture/adr/031-reconciliation-candidate-source.md)): o import casa as linhas do extrato com os pagamentos capturados do próprio tenant (conta do provedor do extrato, dia UTC da captura no período, somente leitura), até 93 dias e 10.000 candidatos (422 acima, sem efeito). Linhas casadas não geram caso; as demais, e os pagamentos sem linha, vão à revisão. A fonte são pagamentos internos capturados no simulador local, não um extrato real; o critério é referência, moeda e valor exatos; estornos não são candidatos.
- [x] Exportação (CSV de casos, somente leitura).
- [x] Postagem no ledger interno após decisão `Aprovado`, na mesma transação da decisão, e unicidade por caso e por linha de extrato entre extratos ([ADR 029](../../docs/architecture/adr/029-reconciliation-adjustment-posting.md)). É um lançamento didático no razão interno: sem validação contábil, sem mover dinheiro, sem PSP. O critério de linha (tenant, provedor, referência, moeda e valor) é aproximado e está documentado no ADR. Aprovações anteriores a esta mudança não têm lançamento (sem backfill).
- [x] Limite de ajuste por decisão (`Reconciliation:Adjustment:MaxMinor`, padrão 10000 unidades mínimas; acima, 422 `AdjustmentOverLimit`). O valor absoluto também é limitado pela linha do extrato e a moeda deve ser a do razão do tenant (422); o sinal é informado pelo operador, não verificado contra o razão. **Política de aprovação: recusar e escalar fora do sistema.** Não há segundo aprovador nem alçada por valor, papel ou tenant; permanece como limitação e como pendência para uso real.
- **Fora de escopo do portfólio:** leitores reais, PSP, PDF e OFX. Exigiriam extratos e PSP reais, que não existem neste projeto ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)).

O [ADR 017](../../docs/architecture/adr/017-reconciliation-core.md) descreve a fatia pura e o [CSV sintético v1](../../docs/engineering/reconciliation-csv-v1.md). O [ADR 021](../../docs/architecture/adr/021-reconciliation-persistence-api.md) registra a segunda fatia. ReconciliationHttpTests cobre TC-16 por bytes idênticos e parte de TC-08 com PostgreSQL e HTTP. O matching de ponta a ponta com pagamentos capturados é coberto por ReconciliationHttpTests e pelos testes de persistência da fonte de candidatos.

## Restrições e riscos

Não mover dinheiro; IA só sugere extração, nunca contabiliza sem validação.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
