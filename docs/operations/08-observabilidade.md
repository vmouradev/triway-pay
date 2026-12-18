# Observabilidade do Triway Pay

O processo publica métricas locais com `System.Diagnostics.Metrics` no Meter `Triway.Pay`. Um `MeterListener` pode lê-las mesmo sem coletor. O Host só registra os provedores de métricas e tracing quando a variável de ambiente `OTEL_EXPORTER_OTLP_ENDPOINT` contém um valor não vazio. O comando `migrate` não inicia esses provedores.

## Ativação

Com um coletor OTLP/HTTP local escutando na porta 4318, defina estas variáveis no PowerShell antes de iniciar o Host conforme o [guia local](01-executar-localmente.md).

```powershell
$env:OTEL_EXPORTER_OTLP_ENDPOINT = 'http://127.0.0.1:4318'
$env:OTEL_EXPORTER_OTLP_PROTOCOL = 'http/protobuf'
```

Use a URL base. Nesse exemplo, o exportador envia para `/v1/metrics` e `/v1/traces`. Aplique a configuração tanto à API quanto aos workers e reinicie os processos. Para desligar, remova `OTEL_EXPORTER_OTLP_ENDPOINT` e reinicie. Definir só os endpoints por sinal não ativa a exportação. Use um coletor confiável e transporte protegido fora do loopback. Não inclua segredos ou identificadores de negócio na URL ou nos atributos de recurso.

O serviço se chama `Triway.Pay`. Procure o span de `/health/live` após chamar a sonda. Nos spans de servidor, o Host usa o modelo da rota ou `HTTP` como nome e mantém somente os atributos disponíveis `http.route` e `http.response.status_code`. O ActivitySource `Triway.Pay` também fornece `journal.drain` por lote e `refund.dispatch`. O worker inicia um span independente. Não há propagação de contexto pelo registro do journal nem exportação de logs.

## Métricas

Os contadores são cumulativos por processo. Use diferenças ou taxas que tratem reinícios. Os histogramas medem segundos. Nenhuma série usa tenant, cliente, pagamento, chave de idempotência ou texto de exceção.

| Nome | Tipo e atributos | Quando é registrado |
| --- | --- | --- |
| `triway.payment.accepted` | Contador, `mode=db\|journal` | Uma criação bem-sucedida pelo banco, inclusive em lote, ou um append confirmado pelo journal. Inclui replays idempotentes. A drenagem não soma outro aceite. |
| `triway.payment.spill` | Contador | Falha transitória da tentativa no banco que desvia a criação para o journal. Circuito já aberto e modo Primary não tentam o banco. |
| `triway.payment.transient_rejected` | Contador | Falha transitória que sai do criador de pagamentos para a API, sem aceite. Exclui cancelamento do cliente e falhas anteriores à criação, como autenticação. |
| `triway.journal.append` | Contador, `result=success\|failure` | Resultado de cada append após confirmação ou exceção. Exclui cancelamento do cliente. |
| `triway.journal.drained` | Contador | Quantidade de itens entregues ao dreno em lotes não vazios, incluindo reentregas. |
| `triway.journal.completed` | Contador, `result=ack\|retry\|rejected` | Conclusões confirmadas pelo adaptador. `retry` conta reagendamentos explícitos e `rejected` conta rejeições para a DLQ, inclusive falhas persistentes. |
| `triway.journal.drain.duration` | Histograma, s | Tempo de cada lote não vazio, inclusive em caso de falha. Exclui espera pelo fetch e pausa entre lotes. |
| `triway.journal.lag` | Histograma, s | Idade de cada item no início da drenagem, desde `AcceptedAtUtc`, com mínimo zero. Depende da sincronização dos relógios. |
| `triway.cache.lookup` | Contador, `cache=payment_read\|credential`, `result=hit\|miss` | Cada consulta habilitada. O cache de credencial agrega consultas à janela normal e à de contingência. Um hit não garante autenticação. Leituras concorrentes podem compartilhar uma carga após vários misses. |
| `triway.admission.rejected` | Contador | GET recusado com 503 pelo limite de admissão ou pelo tempo de espera. Exclui readiness, outros 503 e cotas 429. |

O mesmo Meter já publica `triway.refund.dispatch.results` por `result` e `triway.refund.item_failed` sem atributos. Os contadores descrevem tentativas e respostas. Para apurar pagamentos únicos ou valores, use os registros financeiros.

## Exemplos de alertas

Os limiares abaixo são pontos de partida para o laboratório. Agregue as instâncias antes de calcular proporções e ajuste os limites à carga observada.

* **Atraso do journal** — em janelas de 5 minutos com amostras, alerte se a soma das idades dividida pela contagem de `triway.journal.lag` exceder 30 s. Se houver appends com sucesso e nenhuma drenagem por 5 minutos, alerte também. Sem consumo, o histograma não recebe amostras. Confira a fila pendente no broker.
* **Rejeições para DLQ** — em 10 minutos com pelo menos 100 conclusões definitivas, alerte se `rejected / (ack + rejected)` exceder 1% em `triway.journal.completed`. Para recusas de criação, acompanhe separadamente `transient_rejected / (accepted + transient_rejected)` quando o denominador for positivo.
* **503 por admissão** — alerte se o aumento de `triway.admission.rejected` atingir 30 em 5 minutos. Confira latência de leitura e saturação antes de alterar os limites da fila.

## Dependências do Host

Os três pacotes usam licença Apache-2.0. `OpenTelemetry.Extensions.Hosting` 1.22.0 integra o ciclo de vida dos provedores, `OpenTelemetry.Exporter.OpenTelemetryProtocol` 1.22.0 envia os dois sinais e `OpenTelemetry.Instrumentation.AspNetCore` 1.21.0 instrumenta as requisições HTTP. As versões são exatas no projeto e no lock do Host.
