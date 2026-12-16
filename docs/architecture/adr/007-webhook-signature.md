# ADR-007 — Assinatura e destino de webhooks de saída

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). Histórico: Proposta para revisão humana

**Responsável** — Victor Moura

## Formato v1

A mensagem autenticada é o prefixo ASCII `keyId.eventId.timestampUnixSegundos.` seguido imediatamente pelos bytes exatos do corpo. O receptor usa o `eventId` do envelope e preserva os bytes originais para a verificação. `keyId` e `eventId` têm de 1 a 128 caracteres de `[A-Za-z0-9_-]`, com distinção entre maiúsculas e minúsculas. O timestamp usa Unix UTC em segundos, em decimal invariante, com sinal de menos apenas quando negativo e sem zeros à esquerda.

O emissor calcula HMAC-SHA-256 com a chave atual, de no mínimo 32 bytes. O cabeçalho tem uma única ocorrência e a forma `Triway-Signature: t=<unix>,kid=<keyId>,v1=<hex>`, com campos nessa ordem, sem espaços internos e com 64 dígitos hexadecimais minúsculos.

O verificador analisa a sintaxe, aplica a tolerância inclusiva do relógio em ambas as direções (5 minutos por padrão), consulta o identificador exato no chaveiro do contexto autenticado da assinatura e compara os 32 bytes do HMAC com `CryptographicOperations.FixedTimeEquals`. A porta de chaveiro fornece a chave anterior durante a janela de rotação e passa a devolver ausência após a retirada ou revogação. O receptor é responsável pela deduplicação persistente por evento.

## Política de destino

O módulo aceita HTTPS sem userinfo em portas explicitamente permitidas. A configuração padrão admite a porta 443. Nomes precisam ser qualificados. Literais são classificados após normalização e todos os endereços resolvidos por DNS precisam passar pela mesma classificação. Resposta DNS vazia é negada. A classificação bloqueia intervalos privados, locais, reservados e de uso especial, incluindo endereços IPv4 mapeados em IPv6 quando o IPv4 correspondente é bloqueado. A lista usa os registros de uso especial da [IANA para IPv4](https://www.iana.org/assignments/iana-ipv4-special-registry) e [IPv6](https://www.iana.org/assignments/iana-ipv6-special-registry). A política trata conservadoramente blocos de uso especial mesmo quando há exceções globalmente roteáveis.

O cliente começa com `Evaluate`. Antes do DNS, a política exige autoridade ASCII e nome LDH qualificado, sem ponto final, com até 253 caracteres e rótulos de 1 a 63 sem hífen nas pontas. Rejeita rótulo final numérico, inclusive notação exponencial, ou com prefixo `0x`. O nome em minúsculas serve para DNS, Host e SNI. A política mantém `EvaluateRedirect` para validar cada salto quando permitido. O transporte B11b recusa todos os redirects.

## Transporte B11b

A porta interna `IWebhookTransport` recebe o destino aprovado, o identificador, os bytes assinados e o valor de `Triway-Signature`. O POST inclui `Triway-Event-Id` com o mesmo identificador do envelope. O formato assinado permanece v1. O adaptador Webhooks.Http abre uma conexão por envio ao primeiro IP aprovado, confere o endereço remoto e a porta e usa TLS 1.2 ou 1.3 com validação padrão. Os limites iniciais são 3 s para conectar, 10 s no total, 256 KiB de envio e 16 KiB de cabeçalhos de resposta. O cliente encerra a resposta após os cabeçalhos, sem drenar o corpo.

Somente `RetryableFailure` permite nova tentativa (408, 429, 5xx, timeout e falhas de rede ou de protocolo, como resposta malformada; o receptor deduplica por `Triway-Event-Id`). Estouro de limite de cabeçalho da resposta é permanente. Cancelamento pelo chamador é propagado. O limite de tentativas e o cronograma de espera (padrão de 9 tentativas, de 30 s a 24 h, com jitter) são os do [ADR-009](009-webhook-delivery-retry-and-lease.md), que substitui a política original de oito tentativas com teto de 60 s.

## Entrega B11c

A porta interna `IWebhookDeliveryStore` preserva o primeiro corpo e o ID da entrega por tenant autorizado, eventId e URL exata. A cada tentativa o processador reavalia o destino e assina os mesmos bytes com a chave atual do tenant. Se a assinatura estiver indisponível, adia por um minuto sem consumir tentativa. Bloqueio e falha permanente encerram em `Failed`. O último erro recuperável permitido encerra em `Exhausted`.

O adaptador PostgreSQL reserva uma linha por transação com `FOR UPDATE SKIP LOCKED`. A conexão permanece ocupada durante DNS e POST. Após iniciar o envio, o adaptador grava o resultado e confirma a transação antes de propagar cancelamento. Se o POST for interrompido sem resposta, o processador registra falha recuperável. Uma queda após o envio e antes do commit permite reentrega do mesmo eventId. O receptor deve deduplicar. Após enfileirar entregas, corrigir o esquema por nova migração para preservar o histórico.

## Fan-out B11e

A spec 004 remete ao catálogo interno. Por padrão, o Host publica para webhooks `PaymentCaptured`, `RefundConfirmed` e `WebhookEndpointDisabled` ([ADR-013](013-webhook-endpoint-auto-disable.md)). O array `Webhooks:PublicEventTypes` substitui a lista inteira (1 a 20 identificadores, comparação ordinal). Incluir outro tipo amplia a exposição de dados e requer revisão do contrato. O cadastro interno exige tenant autorizado e destino aprovado por `DestinationPolicy`. O limite de 2048 bytes UTF-8 da URL acompanha o da entrega. A política é reaplicada antes do envio.

O corpo v1 é JSON UTF-8 compacto na ordem `eventId`, `type`, `schemaVersion`, `occurredAt` (ISO 8601 UTC com Z), `aggregateId`, `data`. Os GUIDs usam formato D minúsculo. O campo `data` contém o objeto do outbox, vazio para pagamento e estorno ou limitado a `endpointId`, `disabledAt` e `reason` para o aviso de desativação. Acima de 256 KiB, o handler registra apenas o ID do evento e descarta a notificação.

O Host executa o relay em processo a cada `OutboxRelay:IntervalSeconds` (padrão 5), até `OutboxRelay:BatchSize` eventos por tenant ativo (padrão 20). O relay marca o evento após o retorno de todos os handlers, inclusive quando não há assinatura ou o tipo é interno. A falha de um destino permite tentar os demais e mantém o evento pendente. Cada nova tentativa consulta as assinaturas vigentes e preserva a primeira entrega por tenant, evento e URL. Uma falha persistente pode atrasar os próximos eventos do tenant. Após uso, preservar os cadastros por migração corretiva. Reservar `Down` para bancos descartáveis.
