# ADR-016 — Persistência e ordenação do CryptoLedger

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

Status proposto em 2026-12-15. Responsável pela revisão do produto, Victor Moura. Revisão humana pendente. Relacionado aos ADRs 002, 006, 008 e 015.

## Contexto

O relay pode repetir uma publicação após o commit do handler. O retry e a quarentena podem mudar a ordem de chegada. A árvore precisa de um prefixo global estável e cada tenant precisa detectar perdas no histórico gravado.

## Decisão proposta

Audit depende de SharedKernel para o contrato de eventos. Payments.Persistence implementa IAuditLogStore. O Host compõe AuditIngestion no relay existente apenas em Development com PSP Fake. O handler recebe o envelope interno do outbox autorizado e confirma a auditoria em transação própria. Uma falha posterior de outro handler provoca replay. O ID global é único e uma colisão com conteúdo, log ou tenant diferente falha sem revelar a posição anterior.

Cada append adquire pg_advisory_xact_lock sobre o identificador do log antes de consultar o replay. Em READ COMMITTED, o próximo comando vê o commit do escritor anterior. O upsert do contador bloqueia a linha por log e tenant e atribui seq a partir de 1. O maior índice mais um dá a posição global a partir de 0. O rollback desfaz também o contador. Índices únicos protegem evento, posição global da folha, sequência local e tamanho do checkpoint por log. A sequência mede ordem de ingestão. Perdas anteriores à ingestão exigem reconciliação com o outbox.

O criador lê um prefixo ordenado em uma consulta, confere bytes, hashes, posições e raiz anterior e assina fora do lock. Na gravação readquire o mesmo lock e confere crescimento, tempo e prova contra o último checkpoint. Um concorrente que mudou o prefixo de referência exige nova execução. Appends posteriores à leitura entram no próximo checkpoint.

## Alternativas e riscos

- Sequências PostgreSQL podem deixar buracos após rollback. Só o lock por tenant permite disputa pelo índice global. Isolamento serializável exigiria retry de transações sob contenção.
- Um escritor por log limita vazão. Colisões de hash do lock podem serializar logs distintos. O lock é cooperativo. A reconstrução linear deve evoluir para subárvores persistidas antes de ampliar o limite.
- Sem uma role de aplicação definida, gatilhos rejeitam UPDATE, DELETE e TRUNCATE em eventos e checkpoints. O contador precisa de atualização. Um DBA privilegiado pode desativar gatilhos ou restaurar uma visão antiga. Publicar checkpoints em testemunha independente e comparar históricos continua necessário.
- A chave efêmera de desenvolvimento muda em cada instância. Reiniciar muda pseudônimos e pode causar conflito em replays pendentes. Usar apenas em ambiente descartável de instância única. Produção depende de KMS, política de continuidade e revisão criptográfica.

## Migração e evidência

A migração 20261215010000 é aditiva. Down bloqueia as tabelas e só prossegue se todas estiverem vazias. Após a primeira escrita, preservar histórico e corrigir por nova migração. AuditLogTests exercita concorrência, replay, lacunas, gatilhos e provas em PostgreSQL 17. OutboxFanOutTests cobre a composição e a repetição do relay.

## Riscos aceitos após a revisão independente

- **Chave de compromisso sem versão:** o evento v1 não carrega `key_id`/versão da chave HMAC. Rotação ou troca de chave muda o pseudônimo do tenant e faz a reentrega de um evento já auditado falhar com conflito. Definir a versão da chave no formato v1 antes de usar KMS. Em desenvolvimento a chave é efêmera por processo, então só reentregas após reinício são afetadas.
- **Ordem no relay:** `AuditIngestion` roda antes do fan-out de webhooks e sem isolamento de falha; uma falha da auditoria atrasa os webhooks daquele evento até a quarentena. Hoje a auditoria só é registrada em Development com PSP Fake. Antes de ligar em produção, decidir entre isolar a falha da auditoria (com alerta) ou ordenar o webhook primeiro.
- **Checkpoint no store:** `SaveAsync` confere unicidade, extensão do prefixo, a prova de consistência e que o tamanho não excede as folhas gravadas, mas não recalcula a raiz; a raiz correta é responsabilidade de `CreateCheckpoint`, que é o único chamador. A porta deve ser tratada como confiável.
- **`audit_tenant_sequence` não é imutável:** precisa de UPDATE. Quem tem UPDATE pode zerar `last_seq`, o que derruba os appends seguintes (negação de serviço) e `FindGaps` detecta. A role da aplicação não deve ser dona das tabelas em produção; não há role definida ainda (os testes desabilitam triggers porque a role é dona).
- **`leaf_hash` sem CHECK no banco:** a coerência com `canonical_bytes` é verificada em `CreateCheckpoint`.
- **Tipos sem schema no catálogo** normalizam o payload para `{}`, então o HMAC não vincula conteúdo desses eventos; o Host registra o catálogo real.
- **Testes ausentes:** rollback do contador, checkpoints concorrentes, TRUNCATE e concorrência em mais de um log.
