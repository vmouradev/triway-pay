# Migrações sem bloquear escritas

Uma migração que cria ou recria índice em tabela grande pode segurar um bloqueio que impede `INSERT` e `UPDATE` durante toda a construção. Em um sistema de pagamentos isso não é aceitável. A regra aqui:

- **Caminho da aplicação** (`Triway.Pay.Host migrate`, que chama `PaymentsDatabaseMigrator`): antes do `MigrateAsync` do EF, o índice novo é criado com `CREATE INDEX CONCURRENTLY` em uma conexão própria, fora de transação. A migração do EF, na sequência, só troca os nomes, com `SET LOCAL lock_timeout = '2s'`: se não conseguir o bloqueio curto de que precisa, ela **falha e pode ser repetida**, em vez de ficar esperando e travar quem escreve.
- **Script SQL idempotente** (`dotnet ef migrations script --idempotent`): o EF embrulha cada migração em um bloco `DO`, onde `CONCURRENTLY` não é permitido. Em um banco com dados e tráfego, rode **antes** do script, uma vez, o comando abaixo. Sem ele, o script cria o índice de forma comum, o que bloqueia escritas durante a construção.

```sql
CREATE INDEX CONCURRENTLY IF NOT EXISTS ix_payment_attempts_stuck_next ON payment_attempts (tenant_id, updated_at, id)
    WHERE state IN ('Processing', 'Unknown', 'Pending', 'Authorized');
```

A construção concorrente leva mais tempo que a comum e espera as transações abertas terminarem, mas não bloqueia escritas. Se ela for interrompida e deixar um índice inválido, o passo da aplicação o remove e recria. No script manual, remova-o antes com `DROP INDEX CONCURRENTLY IF EXISTS ix_payment_attempts_stuck_next;`.

O `Down` desta migração é comum (sem `CONCURRENTLY`) e serve para reverter em ambiente de desenvolvimento; em produção, reverta com um novo avanço.

O teste `StuckIndexMigrationTests` prova, contra um Postgres real, que um `INSERT` concorrente passa enquanto a construção do índice espera.

## Medição

Tabela `payment_attempts` com 5 milhões de linhas (954 MB, 5% em estados abertos), PostgreSQL 17 em contêiner, 4 clientes inserindo cerca de 1.650 linhas por segundo durante a construção do índice parcial. Uma execução de cada, nesta máquina de 4 CPUs; os números são de ordem de grandeza e não de garantia.

| Construção | Duração | Vazão de INSERT no segundo da construção |
| --- | --- | --- |
| `CREATE INDEX` comum | 1,3 s | caiu de ~1.700 para ~620 por segundo, com picos de latência |
| `CREATE INDEX CONCURRENTLY` | 2,2 s | sem queda alinhada à construção |

O índice é parcial, então a construção lê a tabela inteira mas grava poucas entradas. Não foram medidas tabelas maiores que essa; a construção lê a tabela inteira, então a duração, e com ela o bloqueio da construção comum, cresce com o tamanho. O teste `InterruptedBuildLeavesAnInvalidIndexThatTheNextRunReplacesWithAValidOne` cobre a recuperação de um índice inválido deixado por uma construção interrompida.
