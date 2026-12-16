# ADR-009 — Retry longo e lease nas entregas de webhook

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). Histórico: Proposta para revisão humana (rascunho de 2026-12-14)

**Responsável** — Victor Moura

## Contexto

A política atual dá cerca de 2 minutos de janela total (oito tentativas, teto de 60 s): um receptor fora do ar por mais tempo perde o evento. Além disso, a reserva da entrega mantém uma transação, um lock de linha e uma conexão do pool abertos durante DNS e POST.

## Decisão (proposta)

1. **Janela de cerca de 45 h (22 a 45 h com o jitter)**, dentro da faixa de 24 a 72 h usada por provedores públicos: cronograma base de 30 s, 2 min, 10 min, 30 min, 2 h, 6 h, 12 h e 24 h, com jitter. Práticas públicas de provedores de webhook ficam entre um dia e três dias. A política continua injetável e testada.
2. **Lease em vez de lock longo**: a entrega é reservada com `locked_until` (e dono) numa transação curta; a conexão é liberada antes do DNS/POST; o resultado é gravado em outra transação condicionada ao lease vigente. Lease expirado volta a ser elegível.
3. **Desativação automática** implementada conforme [ADR-013](013-webhook-endpoint-auto-disable.md). Dez ou mais falhas terminais consecutivas ao longo de pelo menos cinco dias desativam o endpoint.
4. **Consulta e reenvio manual** de entregas pelo lojista, implementados na API v1.

## Consulta e reenvio manual

O tenant vem da identidade autenticada. As regras de 401 e 403 seguem o ADR-011. Um endpoint invisível ou uma entrega fora do par tenant e endpoint retorna 404. As rotas usam a infraestrutura permanente de entregas do Host, sem exigir o serviço de emissão de segredos.

- GET `/v1/webhook-endpoints/{id}/deliveries` exige `webhooks:read`. A página traz `items` e `nextCursor` nulo ao final. Cada resumo contém somente `id`, `eventId`, `state`, `attempts`, `nextAttemptAt`, `lastResult`, `redeliveryCount`, `createdAt` e `updatedAt`.
- O filtro opcional `state` aceita Pending, Delivered, Failed ou Exhausted. O limite padrão é 50, de 1 a 100. Parâmetros inválidos recebem 400. A paginação usa comparação exclusiva por criação e UUID, ambos decrescentes, com índice por tenant e endpoint. O cursor v1 usa base64url canônico sem assinatura, validado por formato, tenant, endpoint e filtro. O cursor indica posição e não concede acesso. A leitura é ao vivo. Novas linhas anteriores à posição aparecem ao reiniciar a consulta.
- POST `/v1/webhook-endpoints/{id}/deliveries/{deliveryId}/redeliver` exige `webhooks:write`. A unicidade do ADR-010 exige reutilizar a linha. Um UPDATE condicional aceita Delivered, Failed e Exhausted com menos de 10 reenvios. Pending, teto atingido ou endpoint desativado recebe 409. O banco incrementa o contador, registra o instante, limpa lease e resultado, zera tentativas e agenda Pending imediatamente. O 202 devolve o resumo dessa transição. O worker assina o corpo original com a chave atual e o timestamp do envio. O identificador de evento permanece igual.
- Registre apenas IDs de tenant, endpoint e entrega no log do reenvio. A migração é aditiva. Use Down apenas antes do primeiro reenvio. Depois, corrija por nova migração para preservar o histórico do contador.

## Riscos abertos da revisao

- Sem limite por tenant e janela de tempo, ainda são possíveis rajadas mesmo com o teto de 10 reenvios por entrega.
- O índice da paginação keyset não inclui o estado. Para um estado raro, a consulta pode custar O(histórico).
- O reenvio limpa `last_result` e zera `attempts`. Perde-se o motivo da falha anterior. Do histórico de reenvios restam apenas `last_redelivery_at` e `redelivery_count`.
- O log registra tenant, endpoint e entrega, sem identificar o autor da ação.

## Consequências

- Menos conexões presas e sem `idle in transaction` durante chamadas de rede.
- Entrega continua "pelo menos uma vez": o receptor deduplica por `Triway-Event-Id` (ADR-007).
- Um worker que morre após o POST e antes de gravar reenvia depois do lease expirar.

## Restrição de configuração

A duração do lease deve ser maior que o timeout total do transporte somado ao timeout de DNS por item (hoje 10 s + 5 s contra 2 min). Com o lease menor, a entrega seria reenviada de forma sistemática. Cancelamento do chamador deixa o lease expirar sozinho (até a duração do lease) em vez de liberá-lo na hora.
