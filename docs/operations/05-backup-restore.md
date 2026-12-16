# Ensaio de backup e restore (desenvolvimento)

O script [`scripts/restore-drill.ps1`](../../scripts/restore-drill.ps1) faz `pg_dump` do banco de desenvolvimento, restaura em um banco temporário, compara os resultados e remove o banco temporário. Funciona no Windows PowerShell 5.1 e no PowerShell 7.

```powershell
powershell -NoProfile -File scripts/restore-drill.ps1
```

Pré-requisito: o container descartável `triway-local` do [guia local](01-executar-localmente.md) em execução. O parâmetro `-Container` e o parâmetro `-Source` permitem outros nomes.

## O que verifica

- Contagem de linhas igual em 11 tabelas (pagamentos, transições, estornos, lançamentos, outbox, log de auditoria, credenciais, extratos e casos de revisão).
- Checksum MD5 idêntico das linhas do razão (`ledger_entries`).
- Nenhum lançamento desbalanceado por moeda no banco restaurado.
- Saída de código 1 se algo divergir. Remove o banco temporário e o arquivo de dump mesmo em caso de falha.

## Resultado do ensaio de 2026-12-16

Executado contra o banco de desenvolvimento com dados sintéticos: 22 pagamentos, 7 lançamentos, 14 partidas. Todas as contagens e o checksum conferiram, sem lançamentos desbalanceados, em cerca de 1 segundo.

## O que isto não prova

Não mede RPO nem RTO reais (a meta de [SRE](02-sre.md) continua apenas uma meta). Não cobre recuperação pontual (PITR), restauração em outra versão do PostgreSQL, volumes de produção, criptografia de backup, retenção, a recuperação de estados com o PSP após o restore nem o log de auditoria além da contagem. Não há backup gerenciado neste projeto de portfólio.
