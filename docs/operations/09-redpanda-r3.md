# Redpanda R3 no laboratório local

## Executar

Use o Windows PowerShell na raiz desta cópia, Docker Desktop Linux, Compose com suporte a `include` (testado com v5.8.1) e o SDK de `global.json`.

```powershell
.\scripts\lab-r3-failover.ps1 -N 10000 -IsBenchmark
```

O script recusa um projeto `triway-r3-test` ocupado. Usa diretamente o arquivo incluído por `docker-compose.lab.yml`, sem carregar Host, banco ou credenciais. O perfil `journal-kafka-r3` sobe só `rp0`, `rp1` e `rp2`. Cada broker usa o digest de R1, usuário sem privilégios, raiz somente leitura, capacidades removidas, volume anônimo, uma CPU, `--smp=1`, `--memory=1G` e limite de 1280 MiB.

A rede interna `journal-r3` resolve os endereços de replicação `seed0..2`. O Docker Desktop não publicou portas com apenas essa rede. A ponte adicional `client-r3` desativa masquerade e comunicação direta entre contêineres e publica exclusivamente Kafka em loopback. Admin e RPC não têm portas publicadas.

O produtor permanece aberto entre as três fases de N mensagens sintéticas. O script confere projeto, rótulo aleatório, nome e ID antes de matar `triway-r3-test-rp1-1`. Confirma a parada, libera a segunda publicação, reinicia o mesmo contêiner e espera pelo healthcheck antes da terceira. O cronômetro mede a chamada de publicação até o último ack em cada fase, incluindo eventuais esperas do cliente e excluindo os comandos Docker. Quatro tarefas leem o journal após a recuperação. O teste confere a soma dos offsets finais em um tópico novo, o conjunto de IDs confirmados e a unicidade de cada entrega por `PaymentId`. Uma duplicata falha antes de um segundo processamento. A limpeza seleciona o projeto e o rótulo da execução e remove também seus volumes anônimos. Sem `-IsBenchmark`, executa apenas a perda de broker.

## Configurar e testar separadamente

Para testar sem injetar falhas, inicie o perfil em um projeto livre. Use os seguintes valores sob o prefixo `PaymentIngest:Journal:Kafka:` para o adaptador.

| Chave | Valor |
| --- | --- |
| BootstrapServers | `127.0.0.1:29092,127.0.0.1:29093,127.0.0.1:29094` |
| Partitions | 6 |
| ReplicationFactor | 3 |
| MinInSyncReplicas | 2 |

O adaptador cria e verifica principal, retry e DLQ. Exige o número de réplicas em cada partição, `write.caching=false` no Redpanda e usa produtor idempotente com `acks=all`. O broker recebe `write_caching_default=false` e `--unsafe-bypass-fsync=false`. O [Redpanda aceita e ignora min.insync.replicas e flush.messages](https://docs.redpanda.com/streaming/current/develop/kafka-clients/). Por isso o adaptador verifica se o mínimo solicitado coincide com a maioria de RF, dois em três. No Kafka permanece a conferência literal das propriedades.

```powershell
docker compose -p triway-r3-test -f docker-compose.lab-r3.yml --profile journal-kafka-r3 up -d --no-recreate --wait --wait-timeout 150 rp0 rp1 rp2
$env:TRIWAY_TEST_KAFKA_BOOTSTRAP = '127.0.0.1:29092,127.0.0.1:29093,127.0.0.1:29094'
dotnet test tests/integration/Triway.Pay.Modules.Payments.Ingest.Kafka.Tests -c Release --filter FullyQualifiedName~R3IntegrationTests --logger 'console;verbosity=detailed'
```

Sem a variável, as integrações pulam. Os dois cenários coordenados pelo script exigem ainda suas variáveis próprias. O teste de retomada publica 600 mensagens, verifica que as seis partições receberam dados e deixa o offset 1 pendente nas partições 0, 2 e 4. Quatro tarefas compartilham o consumidor do adaptador. Após fechar o grupo, o teste confere o próximo offset de cada partição e exige, ao reabrir, exatamente as mensagens desde cada lacuna. A reentrega dessa parte é esperada.

## Publicação direta em 17/12/2026

Docker Desktop Linux, 4 CPUs, 8.330.465.280 bytes de RAM para o daemon, .NET 10.0.16 Release e Redpanda v26.3.2. O teste alternou R1 e R3 no mesmo cluster de três nós. Cada medição usou tópicos novos, uma publicação de aquecimento fora da janela, 50.000 acks e até 512 publicações concorrentes. Inclui geração dos registros sintéticos, serialização e confirmação pelo adaptador. Amostra de 382 bytes. Não inclui provisionamento, HTTP ou consumo.

Medição de referência, repetida com a máquina ociosa (nenhuma outra carga rodando). Uma primeira medição do agente, feita enquanto um teste de longa duração usava a mesma máquina, deu R1 mediano de 4,5 mil e R3 de 2,1 mil acks/s e foi descartada por contaminação.

| Rodada | R1, 1 partição (acks/s) | R3, 6 partições (acks/s) |
| --- | ---: | ---: |
| 1 | 18.365,6 | 16.543,1 |
| 2 | 26.466,4 | 19.785,5 |
| 3 | 24.109,6 | 18.082,7 |
| Mediana | 24.109,6 | 18.082,7 |

Replicar em 3 nós com 6 partições custou ~25% da vazão por ack (mediana 18,1 mil contra 24,1 mil acks/s) nesta máquina, com os três brokers na mesma máquina, disco e rede loopback.

## Perda do broker rp1

Cada célula abaixo corresponde a 10.000 publicações com ack.

Medição de referência, máquina ociosa (uma execução do script completo):

| Antes (msg/s) | Durante (msg/s) | Depois (msg/s) | IDs lidos | Ausentes | Duplicados |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 7.921,8 | 2.375,0 | 9.504,3 | 30.000 | 0 | 0 |

As execuções anteriores do agente (3.027,8 / 1.493,9 / 4.601,4 e 1.856,8 / 2.717,8 / 9.907,5 msg/s, também com 0 ausentes e 0 duplicados) rodaram com a máquina compartilhada e valem só como prova de integridade, não de vazão.
Na primeira execução o teste passou e o PowerShell sinalizou falha por perder o código de saída do processo. Após manter o identificador do processo aberto, o script completo saiu com código 0 na segunda. As falhas de conexão com a porta 29093 durante a parada eram esperadas. A variação entre fases curtas impede atribuir um ganho de desempenho à perda do broker.

## Limites

Os três processos compartilham máquina, armazenamento e daemon. O ensaio cobre a perda de um processo entre lotes, com o mesmo volume na retomada. Não comprova tolerância à perda de host, disco, dois nós ou interrupção durante um envio em curso. A validação por ID está em memória e cobre a leitura após a recuperação. O journal admite reentrega e a persistência dos efeitos deve continuar idempotente. Não foram exercitados o Host, banco, PSP nem produção. A replicação e o quórum devem ser revisados antes de uso fora deste laboratório.

## Padrão de réplicas

Sem configuração explícita, o adaptador Kafka cria os tópicos com `ReplicationFactor=1` e `MinInSyncReplicas=1`. É o necessário para o laboratório de um broker, e significa que **a perda do broker apaga pagamentos já aceitos com 202**. Para qualquer ambiente que não seja de teste, defina `PaymentIngest:Journal:Kafka:ReplicationFactor=3` em um cluster de pelo menos três brokers (o `MinInSyncReplicas` padrão passa a ser 2). O Host não recusa subir com réplica 1, porque o propósito do projeto inclui provar resiliência em infraestrutura pequena; a escolha é sua e este é o custo.
