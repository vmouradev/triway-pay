# Caminho para 100 mil req/s

Este documento separa o que foi **medido aqui**, o que vem de **fonte externa** e o que é **projeção**. Nenhuma capacidade de 100 mil req/s foi demonstrada. A meta é a estrutura certa para escalar, com o limite de cada peça conhecido.

## Medido neste repositório (i7-1165G7, 4 núcleos, Docker com 4 CPUs e 8 GB)

| Medida | Resultado |
| --- | --- |
| Vazão útil em um nó (Postgres com 1 CPU) | ~2.300 req/s, p95 47 ms, 0 falhas em 101.186 requisições |
| `fsync` no volume do Docker (`pg_test_fsync`) | `fdatasync` ≈ 460 ops/s, `fsync` ≈ 120 ops/s |
| Journal NATS em modo `Primary` com `sync_interval: always`, um stream | 28 a ~160 aceitas/s, latência de segundos, 503 sob carga |
| Publicação direta no Redpanda (`acks=all`, `write.caching=false`, produtor idempotente, 512 concorrentes, 1 partição, R1) | 25,7 mil a 30,7 mil mensagens/s com ack durável (duas medições independentes, 50.000 acks, 383 B) |
| POST por HTTP em `Primary` com Redpanda (oferecido 6.000/s, 30 s, gerador e Host na mesma máquina) | 1,7 a 2,8 mil criações aceitas/s, p95 0,7 a 1,2 s, 0 falhas; backlog drenado até o banco em ~50 s após o fim da carga, 0 perdidos (54.858 aceitos = 54.858 gravados) |
| Quedas (Postgres kill/pause, worker kill, host kill) com o journal em `Spill` | 0 criações recusadas com o Postgres fora, nenhum pagamento aceito perdido |

Leitura: com `always` o NATS faz um `fsync` por mensagem, então um stream não passa de ~1/latência do `fsync` (~120/s neste disco). O Postgres chega a ~2.300 porque agrupa vários commits num único flush (group commit). Por isso o journal de caminho principal usa **Redpanda/Kafka**, que agrupa no produtor (`linger.ms`) e dá um `fsync` por lote: o mesmo disco passou de ~160 para ~26 a 31 mil mensagens/s duráveis. `Primary` continua opt-in (`PaymentIngest:Journal:Mode=Primary`, `Provider=Kafka`). O NATS permanece como adaptador alternativo, adequado ao modo `Spill`.

## Fontes externas (classificação indicada)

- [DOC OFICIAL] NATS: `sync_interval: always` exige `fsync` antes do ack. https://docs.nats.io/learn/clustering/replication-and-r3
- [BENCHMARK INDEPENDENTE] JetStream 2.15.2, NVMe, 1 produtor, 1 stream: 326 mil msg/s (100 B, padrão) contra 2.200 com `always`. https://robertz.co/benchmarks/protocols/kafka-vs-nats-vs-rabbitmq-vs-redis-streams/
- [CLAIM DO FORNECEDOR] Felix, JetStream 2.15.0 com `always`: ~62,9 mil msg/s com 48 streams e ~144 mil com publicação atômica em lote de 64 (Azure, 8 vCPU, NVMe). https://docs.getfelix.dev/features/v060-performance/
- [DOC OFICIAL] PostgreSQL 17: group commit compartilha flush entre transações concorrentes. https://www.postgresql.org/docs/17/wal-configuration.html
- [ARTIGO] Hamilton (USENIX NSDI 2023): 61 mil tx/s num PostgreSQL 13.8 único, limitado pelo WAL; 1,7 milhão tx/s com 32 shards lógicos e commit em duas fases. https://www.usenix.org/system/files/nsdi23-lovejoy.pdf
- [ARTIGO] Roteamento por aplicação com mapa tenant → shard: Notion (480 shards lógicos em 32 bancos) https://www.notion.com/blog/sharding-postgres-at-notion ; Stripe (mapa de blocos) https://stripe.dev/blog/how-stripes-document-databases-supported-99.999-uptime-with-zero-downtime-data-migrations
- [DOC OFICIAL] Citus recomenda 32 a 128 shards lógicos para SaaS multi-tenant, colocalizados por `tenant_id`. https://docs.citusdata.com/en/stable/faq/faq.html

Nenhuma fonte dá o número de shards do Triway. O dimensionamento é `N >= teto(D / (C x u))`, com `C` medido por primário.

## O que existe no código

- Papéis `api`, `worker`, `all`; API sem estado; fila e drenagem idempotentes; DLQ; outbox.
- `PaymentIngest:Journal:Mode` = `Spill` (padrão) ou `Primary`; `Drainers` (1 a 32); `DrainBatchSize` (1 a 1000).
- `PaymentIngest:Writers` e `MaxBatchSize` para micro-lote no caminho do banco.

## Ordem proposta (cada passo com critério de aceite medido)

1. **Journal em lote (feito).** Adaptador Kafka/Redpanda com `acks=all`, produtor idempotente e `StoreOffset` com commit periódico (padrão at-least-once da documentação do cliente: https://docs.confluent.io/kafka-clients/dotnet/current/overview.html). Falta medir várias partições e réplicas R3, e a drenagem em paralelo por partição.
2. **Recibo e 202.** Distinguir "recebido" de "criado" no contrato (ADR), com consulta por recibo. Hoje o `GET` responde 404 até drenar.
3. **Leitura por projeção.** Projetar o estado após o commit via outbox e servir o `GET` de cache em memória com TTL curto. A credencial continua consultada no banco para manter a revogação imediata.
4. **Roteador de shards por tenant.** Porta `ITenantShardResolver` com destino único no início; um `NpgsqlDataSource` por shard; lotes agrupados por destino; migrations fora da subida da API.
5. **Prontidão por papel e modo.** `/health/ready` hoje só testa o banco; com várias instâncias, uma queda do banco retira todas do balanceador.
6. **Implantação horizontal.** Várias instâncias, NATS em cluster R3, PgBouncer, gerador de carga em máquinas separadas (k6 em modelo aberto).
7. **Medir `C`.** Pagamentos novos/s sustentáveis por primário, com a fila estável. Sem isso não há contagem de shards.

## O que só infraestrutura maior comprova

Geradores externos, NVMe real, NATS R3 em três domínios de falha, vários primários e balanceador. Nada disso foi contratado.


## Caches de leitura e de credencial (opcionais, desligados por padrão)

| Chave | Faixa | Efeito |
| --- | --- | --- |
| `PaymentRead:CacheSeconds` | 1 a 30 | `GET /v1/payments/{id}` serve um instantâneo do pagamento por até N s. Falhas no carregamento concorrente são coalescidas em uma só consulta. Pagamento inexistente nunca é guardado. |
| `Credentials:CacheSeconds` | 1 a 30 | Reaproveita a credencial já validada por até N s, sem consultar o banco. O segredo é sempre comparado em tempo constante contra o hash. |

Custo de consistência, a decidir por quem opera: um pagamento pode aparecer com estado até N s defasado, e uma credencial revogada continua valendo por até N s (a revogação imediata continua no padrão, com a chave desligada). Valores fora da faixa impedem a subida.

Medição no laboratório (4 CPUs, Host com 1,5 CPU, gerador na mesma máquina, GET apenas, 30 s, mesma carga nas duas rodadas):

| Oferecido | Cache | GET respondidos OK | 503 por admissão |
| --- | --- | --- | --- |
| 3.000/s | desligado | ~0,7 mil/s | 68% |
| 3.000/s | 5 s | ~2,2 mil/s | 18% |
| 5.000/s | desligado | ~1,9 mil/s | 48% |
| 5.000/s | 5 s | ~4,3 mil/s, p95 109 ms | 0,6% |

A medição junta os dois caches e não separa a contribuição de cada um. Criar pagamento (POST) não usa nenhum dos dois.

## Resiliência com Redpanda como journal principal

`Provider=Kafka`, `Mode=Primary`, 1.000 req/s, 30% de escritas, 45 s, falha injetada aos 12 s, Postgres com `fsync` e `synchronous_commit` ligados:

| Falha | Criações recusadas | Aceitos x gravados | Duplicados | Ledger | Auditoria |
| --- | --- | --- | --- | --- | --- |
| Postgres morto (9 s) | 0 | 11.579 aceitos, todos gravados | 0 | débito = crédito | contígua |
| Postgres pausado (20 s) | 0 | 9.707 aceitos, todos gravados | 0 | débito = crédito | contígua |
| Worker morto (11 s) | 0 | 13.521 aceitos, todos gravados | 0 | débito = crédito | contígua |
| Redpanda morto (11 s) | 0 | 10.866 aceitos, todos gravados | 0 | débito = crédito | contígua |
| Host morto (48 s) | 1.228, só enquanto o único processo da API estava parado | 10.560 aceitos, todos gravados | 0 | débito = crédito | contígua |

Os 5xx dos cenários de Postgres são GETs, que precisam do banco. Nos cenários do Redpanda e do worker não houve falha HTTP; não investiguei por que o produtor absorveu 11 s sem erro, então não tomo isso como garantia para quedas mais longas. Os 200 registros "gravados sem 202" são os pagamentos de preparação do próprio gerador de carga.

## Prontidão por papel

Uma instância apenas de API com `Journal:Mode=Primary` não depende do banco para aceitar escritas (o 202 sai do ack do journal), então `/health/ready` passa a responder 200 sem consultar o Postgres. Com isso o balanceador não retira do ar uma instância que ainda aceita pagamentos durante uma queda do banco. Nos demais papéis e modos a prontidão continua consultando o banco. Limite: essa prontidão não testa o broker.
