# Eventos, mensageria e resiliência

Envelope versionado: eventId, type, schemaVersion, tenantId, aggregateId, aggregateVersion, occurredAtUtc, correlationId, causationId, payload mínimo. Não incluir credenciais, PAN ou CVV. Routing key `payment.captured.v1` etc. Use tópicos/filas por consumidor e DLQ por finalidade. Identidade do produtor e autorização de broker; não confiar em tenant do envelope sozinho.

| Evento | Produtor | Consumidores |
|---|---|---|
| PaymentCreated | Payment API | payment worker |
| PaymentOutcomeRecorded | Payment | projeções, audit |
| PaymentCaptured | Payment | notificações, conciliação, audit |
| PaymentUnknown | Payment | reconciliação, alertas |
| RefundRequested | Payment | payment worker |
| RefundConfirmed | Payment | notificações, audit |
| JournalPosted | Ledger | audit, analytics |
| DiscrepancyOpened | Reconciliation | portal, alertas |
| CheckpointPublished | Audit | verifier, auditor |
| AuthorizationDenied | Identity/VAEP | audit, security analytics |

Outbox relay publica com confirm e marca após confirmação; crash entre publish e marca gera duplicação esperada. Inbox e efeitos locais na mesma transação; ACK após commit. PSP é efeito externo: usar chave estável do provedor quando suportado, persistir tentativa antes da chamada e confirmar resultado por consulta/webhook. Sem idempotência/consulta confiável do PSP, não repetir automaticamente resultado incerto.

### B07a — Outbox e inbox de pagamentos

O adaptador de persistência grava `PaymentCreated` v1 junto ao pagamento e à chave de idempotência. O envelope identifica o pagamento, seu tenant e sua versão inicial. O payload é `{}`, sem copiar campos da solicitação. A validação do envelope admite apenas um objeto JSON vazio nesta etapa. Novos campos exigem um schema versionado com allowlist.

O relay recebe `IEventPublisher` por injeção e mantém o lock de uma linha enquanto aguarda a confirmação. Cada chamada seleciona o evento pendente desbloqueado mais antigo do tenant, com desempate por ID do evento. Chamadas concorrentes podem confirmar fora da ordem de criação. A consulta de lag mede a idade do pendente mais antigo do tenant, incluindo linhas bloqueadas, e retorna nulo quando não há pendências. O chamador fornece o tenant autorizado e pode limitar a duração da chamada com cancelamento.

A entrega é at-least-once. Falha ou cancelamento entre a confirmação e o commit permite reentregar o mesmo `eventId`. O consumidor fornece ao inbox o tenant autorizado pela origem autenticada. O inbox arbitra a duplicação por consumidor e ID e fornece ao handler dependências ligadas à mesma transação local. O consumidor confirma a entrega após o retorno do inbox, inclusive quando a mensagem já foi processada. Efeitos externos precisam de seu próprio controle de idempotência.

A migration é aditiva e deixa pagamentos existentes sem eventos retroativos. Em caso de reversão operacional após uso, preservar as tabelas e corrigir por nova migration. O `Down` remove eventos e recibos e deve ser reservado a bancos descartáveis.

### B08 — Tentativas de pagamento Pix

O processador confirma `Processing`, a tentativa e o histórico antes de enviar ao PSP. Cada resultado aceito grava o novo estado, o histórico e `PaymentOutcomeRecorded` v1 na mesma transação. `PaymentCaptured` e `PaymentUnknown` v1 usam a mesma versão do agregado e referenciam o evento de resultado como causa. Os três eventos mantêm o payload vazio.

A recuperação de `Processing` antigo e a resolução explícita de `Unknown` consultam a conta original pela chave persistida. Uma consulta inconclusiva mantém a incerteza. O histórico registra a origem e o motivo da transição sem copiar mensagens de exceção do PSP. A migration adiciona as tabelas sem alterações nos pedidos existentes. Após uso, preserve o histórico e as chaves com uma correção por nova migration.

### B09 — Journal da captura

`JournalPosted` v1 usa o ID do journal como `aggregateId`, versão do agregado 1 e payload `{}`. O `causationId` identifica a transição de captura, cujo ID também identifica `PaymentOutcomeRecorded` v1 e é a origem idempotente do journal no tenant. Estado, tentativa, histórico, journal e eventos são confirmados juntos. A migration aplica a mesma contabilização às capturas com transição registrada em B08. A consulta interna por tenant aponta capturas sem um único journal correspondente ao valor capturado.

Retries com limite, backoff e jitter apenas para erros transitórios seguros. Não reprocessar recusa permanente; DLQ com motivo, contagem, acesso controlado e replay auditado após análise. Circuit breaker por provedor/conta conforme risco; bulkheads, timeout e métricas de fila. Falha do PSP não prova ausência de cobrança. Não assumir ordem global do broker; controlar versões e reconciliar eventos atrasados. Alertar idade do outbox e filas pendentes. Testar duplicação, crash, eventos fora de ordem e recuperação.
