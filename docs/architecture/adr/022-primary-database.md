# ADR-022 — Banco principal relacional e uso pontual de NoSQL

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

**Proposta.** Pendente de ratificação humana, como os demais ADRs.

## Contexto

Perguntou-se se trocar o PostgreSQL por NoSQL seria melhor. O núcleo do Triway Pay é financeiro: ledger de partidas dobradas, idempotência persistente, outbox transacional, trilha de auditoria imutável e conciliação.

## Decisão

Manter **PostgreSQL como fonte de verdade financeira** (pagamentos, ledger, outbox, idempotência, auditoria, conciliação). Usar armazenamentos NoSQL ou especializados **somente atrás das portas já existentes**, e apenas quando houver necessidade medida:

| Necessidade | Porta | Candidato futuro |
| --- | --- | --- |
| Janelas e quotas de risco | `IRiskWindowStore` | cache em memória distribuída (por exemplo Redis) |
| Busca de evidências e vetores | `IEvidenceSource` | índice de busca ou vetorial |
| Logs e métricas de segurança em grande volume | sink de eventos | armazenamento de séries temporais ou documentos |
| Entrega de webhooks em escala muito alta | fila de entrega | broker de mensagens dedicado |

## Razões

- Transações ACID com várias linhas (lançamento balanceado e outbox na mesma transação), constraints (`CHECK`, chaves compostas), índices únicos para idempotência e `ON CONFLICT`, sequência por tenant sem lacunas e triggers de imutabilidade dependem do modelo relacional.
- Conciliação, listagens filtradas e totais por moeda são consultas relacionais.
- A migração reescreveria as migrações e os adaptadores com seus testes de integração, sem benefício demonstrado e com risco em código de dinheiro.

## Alternativas

- **NoSQL de documentos como banco principal:** escala horizontal simples, mas transações multidocumento limitadas e invariantes financeiras movidas para a aplicação.
- **Event sourcing completo:** adiado; o log de auditoria verificável já cobre a trilha e não exige trocar o banco.

## Riscos e gatilhos de revisão

Revisitar se houver evidência de gargalo de escrita que particionamento e réplicas de leitura não resolvam, ou requisito regulatório que exija outro modelo. Cada novo armazenamento entra por ADR próprio, com licença, versão e plano de migração.
