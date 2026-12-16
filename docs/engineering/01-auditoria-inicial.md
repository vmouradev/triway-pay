# Sprint 0 — auditoria do payment-gateway existente

Fonte de partida: https://github.com/vmouradev/payment-gateway. Acesso falhou na elaboração deste pacote; estado de implementação não verificado. O primeiro trabalho é inspecionar a cópia local, sem alterar código.

## Inventário

- [ ] Registrar branch, commit, status do working tree e licença existente.
- [ ] Listar soluções/projetos, runtime, dependências e Docker Compose.
- [ ] Mapear camadas, endpoints, agregados, tabelas/migrations e adaptadores.
- [ ] Identificar fluxo de pagamento, estados, idempotência, ledger, outbox/inbox, webhooks, multi-tenancy.
- [ ] Identificar testes, CI, segredos/configuração, logs e dependências vulneráveis.
- [ ] Executar build/test em sandbox sem credenciais reais; registrar comandos e erros (sem alterar sistema para mascarar falha).
- [ ] Comparar com FR/NFR do PRD e categorizar: comprovado, parcial, documentado, ausente, não verificável.
- [ ] Propor mudanças mínimas, riscos de regressão, plano de migração e ADRs.

Comandos candidatos após verificar estrutura: `git status --short`, `git log -5 --oneline`, `dotnet --info`, `dotnet sln list`, `dotnet restore`, `dotnet build`, `dotnet test`; não rodar scripts não revisados nem carregar segredos de produção. Não copiar logs com PII.

## Modelo de relatório

| FR / módulo | Caminho / commit | Evidência de execução | Estado | Gap | Próxima tarefa |
|---|---|---|---|---|---|
| FR-02 | a preencher | a preencher | não verificado | a preencher | a preencher |

Gate: mantenedor aprova inventário e primeiro diff. Renomeação de repositório/namespace só com plano de compatibilidade e aprovação; documentação nova pode ser mesclada primeiro em branch separada.
