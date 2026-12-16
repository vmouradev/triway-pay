# Financial Ledger — 002

Status: proposta | Release: R0 | Requisitos: FR-05 | Backlog: B09

## História e valor

Operador consulta lançamentos balanceados associados à confirmação e liquidação observada.

## Escopo funcional e técnico

- Modelo: Account, Journal, LedgerEntry, sourceEventId e moeda.
- Contratos: GET /v1/ledger/journals; JournalPosted v1.
- Referência: [documento de desenho](../../docs/architecture/03-data.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: Journal único por evento; soma dos débitos igual a créditos por moeda; alteração histórica negada; ajuste por compensação.
- Testes mínimos vinculados: TC-04, TC-07, TC-14 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

- [x] Modelar plano de contas candidato (`ChartOfAccounts`; contas finais exigem contador).
- [x] Testar invariantes (`JournalTests`: balanceamento por moeda).
- [x] Persistir atomicamente a captura (`PostgresLedgerPoster`, `CaptureLedgerReconciliation`). O lançamento do estorno (débito em `SalesClearing`, crédito em `PspReceivable`, valor estornado, na mesma transação da confirmação) está feito como proposta; as contas e a política dependem da validação do contador. A reconciliação por tenant verifica a unicidade do lançamento, as contas, os lados, o valor e a moeda de cada estorno confirmado. O alerta operacional `refund.confirmation_write_failed` registra falhas ao gravar a confirmação, inclusive quando uma falha no lançamento desfaz a transação. Permanecem duas lacunas. Não há backfill para estornos confirmados antes desta mudança e o lançamento não referencia diretamente o estorno. O vínculo se dá apenas pelo `source_event_id` correspondente ao `event_id` da transição `Confirmed`.
- [x] Lançamento de ajuste de conciliação aprovado (spec 007, [ADR 029](../../docs/architecture/adr/029-reconciliation-adjustment-posting.md)): débito em `PspReceivable` e crédito em `ReconciliationAdjustment` para ajuste positivo, o inverso para negativo, na mesma transação da decisão. O sinal é informado pelo operador e não é verificado contra o razão; o valor é limitado pela linha do extrato e a moeda deve ser a do razão do tenant. Conta e política didáticas, sem validação do contador. `CaptureLedgerReconciliation.ListMismatchedReconciliationAdjustmentCaseIdsAsync` verifica por tenant contas, lados, valor e moeda.
- [x] Consulta com `ledger:read` em `GET /v1/ledger/journals` e `GET /v1/ledger/journals/{journalId}`. Lista paginada e detalhe por tenant, incluindo a referência ao lançamento original em estornos já registrados.
- [x] Evidenciar restore em desenvolvimento: [ensaio de backup e restore](../../docs/operations/05-backup-restore.md) com contagens, checksum do razão e verificação de balanceamento. Não mede RPO/RTO nem cobre PITR ou produção.

## Restrições e riscos

Validação contábil externa antes de uso comercial; não representar custódia.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
