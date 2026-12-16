# ADR-013 — Desativação automática de endpoint de webhook

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). Histórico: Proposta. Revisão humana pendente.

## Critério e persistência

A cada conclusão terminal, a política EndpointHealthPolicy exige pelo menos dez falhas consecutivas e pelo menos 120 horas desde a primeira. Failed e Exhausted contam uma vez por ciclo concluído, inclusive após reenvio. Delivered zera a sequência ativa. Pending, adiamento e perda de lease não contam. A passagem do tempo sozinha não dispara uma avaliação.

A transação curta confirma o lease e o resultado da entrega, serializa as conclusões pela linha do endpoint do tenant e usa o relógio do PostgreSQL. O UPDATE condicional usa os limites da política. Apenas a transição de ativo para inativo grava o aviso na mesma transação. Uma falha de gravação desfaz o resultado, a sequência e o aviso. A reserva anterior expira normalmente.

## Efeitos e recuperação

O fan-out ignora inativos. As entregas já enfileiradas seguem o retry normal, com as mesmas chaves, e não alteram o diagnóstico enquanto o endpoint estiver inativo. O reenvio manual de uma entrega visível recebe 409 nesse período.

GET /v1/webhook-endpoints e GET /v1/webhook-endpoints/{id} mantêm enabled e acrescentam disabledAt e disabledReason, nulos quando ativo. Após corrigir o receptor, use POST /v1/webhook-endpoints/{id}/enable com webhooks:write. A reativação limpa o diagnóstico e a sequência e retorna o resumo com 200. Repetir em um ativo retorna 200 sem apagar falhas posteriores, permitindo retry após timeout. ID ausente ou de outro tenant recebe 404. Falta de escopo ou suspensão recebe 403. Não há desativação manual nem reposição automática de eventos perdidos.

## Notificação v1

WebhookEndpointDisabled entra na lista pública padrão com PaymentCaptured e RefundConfirmed. Configurar Webhooks:PublicEventTypes substitui a lista inteira. O agregado é o endpoint e a versão usa os ticks UTC da desativação. O campo data contém exclusivamente endpointId, disabledAt e reason com valor ConsecutiveFailures. O envelope valida os três valores contra o agregado, o instante e o código permitido. Os outros tipos continuam exigindo objeto vazio.

O relay envia o webhook assinado aos demais endpoints ativos do tenant inscritos nesse tipo e existentes na data do evento. A origem é excluída mesmo após reativação. Aplicam-se deduplicação, retry e quarentena dos ADRs 007 a 010 e replay do ADR-012. O log operacional após commit contém somente tenantId, endpointId e reason. Sem outro receptor elegível, restam a API e o log. Não há e-mail ou outro canal.

## Migração e riscos

A migração 20261214170000 inicia contadores em zero sem reconstruir histórico. Para inativos legados, disabledAt registra a observação na migração e a causa permanece nula. Use Down somente antes de começar a registrar sequências. Depois, preserve os dados com nova migração.

Uma indisponibilidade transitória longa pode causar desativação. Em baixo volume pode demorar até a próxima falha terminal. Em alto volume a linha do endpoint pode gerar contenção. Não há rate limit nesta mudança. A entrega do aviso pode atrasar ou falhar e o consumidor deve tolerar duplicatas.

## Riscos e decisões da revisão independente

- **A janela de 5 dias começa na primeira falha da sequência, não nas falhas recentes (decisão aceita, com alternativa registrada).** `failure_streak_started_at` fica na primeira falha e só zera com uma entrega `Delivered` ou com `enable`. Um endpoint de baixo volume com uma falha há 30 dias e nenhuma entrega bem-sucedida desde então desativa assim que a décima falha terminal chega, mesmo que as outras nove tenham ocorrido no mesmo dia. A leitura adotada é "nenhuma entrega bem-sucedida em pelo menos 5 dias e 10 falhas terminais acumuladas". A alternativa mais conservadora seria exigir que as 10 falhas caibam numa janela móvel (por exemplo, 10 falhas em 5 dias e nenhuma nos últimos dias com sucesso); ela exige guardar um histórico ou uma janela por endpoint e fica como evolução se o comportamento surpreender lojistas.
- **Reenvio manual conta como falha nova.** Uma entrega `Failed` de uma sequência anterior, reenviada e falhando de novo, soma à sequência atual (uma vez por ciclo, conforme o critério). Só o dono do endpoint é afetado e `redelivery_count` limita a 10 reenvios por entrega, mas um tenant pode empurrar o próprio endpoint à desativação por reenvios. Aceito; a reativação (`enable`) é imediata.
- **Decisão duplicada em SQL e C#.** `EndpointHealthPolicy.ShouldDisable` e o UPDATE condicional aplicam a mesma regra com os mesmos parâmetros da política (sem literais duplicados no código C#); a divergência viraria `InvalidOperationException`. Simplificação possível: decidir em C# com o relógio lido sob lock e gravar o resultado.
- **CHECK da migração embute os limites (10 e 120 h).** `ck_endpoint_disabled_reason` repete os valores de `EndpointHealthPolicy`; mudar a política exige nova migração do CHECK. Consciente: o CHECK é a última defesa contra desativação sem critério.
- **Entregas já pendentes seguem processando** para o endpoint desativado (ciclo normal de retentativas); seu resultado não altera o diagnóstico.
- **Exceção em `RecordHealthAsync`** aborta o `ProcessDueAsync` do tenant naquele lote (a entrega continua reservada e expira; é retentativa normal, mas pode atrasar o lote).
- **`EnqueueAsync` e `EnqueueIfEnabledAsync` coexistem** na interface; um chamador novo poderia usar o caminho sem a checagem de `enabled`. Candidato a remoção quando não houver mais uso fora de testes.
- **`EnableEndpointResult` usa endpoint nulo/não nulo** em vez do enum de desfecho dos irmãos; consistência a revisar.
- Os mesmos limites já documentados: contador no endpoint como ponto de contenção em alto volume (não medido), sem canal de e-mail, e os avisos CS8524 preexistentes em `WebhookEndpoints.cs`.
