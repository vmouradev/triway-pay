# Catálogo de risco — exemplo sintético v1

A política `demo-v1-40` do [teste](../../tests/unit/Triway.Pay.Modules.Risk.Tests/RiskTests.cs) exemplifica o [ADR-019](../architecture/adr/019-risk-engine-core.md). Alterações dos parâmetros ou pesos exigem nova versão. Os pesos são constantes desta versão. O único atributo adicional é o canal Api ou User. Não há campos livres para PII.

| Código | Condição no par tenant e sujeito | Severidade | Pontos |
|---|---|---|---:|
| payment.velocity | Pelo menos 3 tentativas de pagamento | Alta | 40 |
| auth.burst | Pelo menos 3 falhas de autenticação | Alta | 50 |
| amount.high | Pagamento ou estorno atual acima de 10000 BRL ou 20000 USD em unidades mínimas | Média | 30 |
| refund.rate | Pelo menos 2 pedidos de estorno e participação de pelo menos 50% nos pedidos de estorno mais tentativas de pagamento | Alta | 45 |
| quota.exceeded | Mais de 6 eventos de qualquer tipo na janela fixa | Crítica | 100 |

Cada linha contribui uma vez por avaliação. A soma limitada a 100 gera Review a partir de 40 e Allow abaixo disso. A quota excedida prevalece e gera Block. Allow pode conter sinais abaixo do limiar. Uma lista vazia indica que nenhuma regra disparou. A comparação de taxa usa multiplicação cruzada inteira. Valores monetários são inteiros positivos com código de moeda de três letras maiúsculas. Valor ausente ou moeda sem limite configurado não gera sinal de valor. Não há conversão ou arredondamento.

## Tempo e capacidade

As contagens deslizantes incluem o evento atual em (t − 60 s, t]. A quota inclui também revogações e eventos bloqueados, em intervalos fixos de 60 s alinhados à meia-noite UTC neste exemplo. O sétimo evento bloqueia até a próxima fronteira. A duração comum pode variar de um segundo a um dia. O índice fixo é a divisão inteira dos ticks UTC do evento pelos ticks da duração.

Usar uma instância por política e eventos em ordem cronológica do servidor. O relógio injetado fornece o instante da avaliação. Eventos futuros ou anteriores ao último do par são inválidos. Cada chamada conta, inclusive uma duplicata. A fila conserva as últimas 256 observações por padrão. Dimensionar acima dos limiares para evitar perda de sinais. A quota tem contador independente.

O limite padrão de 1024 pares é compartilhado. Sem histórico expirado para substituir, uma nova chave produz InvalidOperationException sem avaliação. Após descarte, novas chaves precisam ter instante pelo menos igual ao maior fim de janela descartada, pois o adaptador não guarda as chaves removidas. Isso pode rejeitar eventos atrasados de outros tenants. Os contadores continuam segregados.

## Avaliação sintética

O [harness v1](../../tests/unit/Triway.Pay.Modules.Risk.Tests/SyntheticEvaluationTests.cs) separa eventos e sujeitos entre treino reservado, ajuste e teste. Cada cenário parte de estado vazio e rotula somente a última observação. Review e Block são positivos. Entre 30, 40 e 50, o ajuste minimiza FP + FN com preferência pelo menor limiar em empate. O teste reservado mede precisão TP/(TP+FP), recall TP/(TP+FN) e FPR FP/(FP+TN). A rajada legítima e o abuso com apenas um valor alto exercitam erros em sentidos opostos.

```powershell
dotnet test tests/unit/Triway.Pay.Modules.Risk.Tests -m:1 --logger "console;verbosity=detailed"
```

PR-AUC e calibração não foram implementadas. A amostra pequena avalia uma decisão discreta em cenários controlados. O score não representa probabilidade. O Cyber Range isolado, a avaliação de carga e a validação operacional permanecem pendentes.
