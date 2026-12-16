# CryptoLedger — 005

Status: proposta | Release: R0/R1 | Requisitos: FR-13, FR-23 | Backlog: B14,B15

## História e valor

Auditor verifica evento contra checkpoint confiável independente da API.

## Escopo funcional e técnico

- Modelo: AuditEvent, Checkpoint, Proof, keyId e testemunha.
- Contratos: GET /v1/audit/proofs/{eventId}; CLI offline e formato de prova versionado.
- Referência: [documento de desenho](../../docs/security/02-crypto-ledger.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: Alteração e checkpoint retrocedido detectados; prova válida verifica offline; lag visível.
- Testes mínimos vinculados: TC-10, TC-11, TC-14 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

- [x] Definir canonicalização.
- [x] Vetores de teste.
- [x] Biblioteca merkle.
- [ ] Assinatura (parcial, porta e adaptador efêmero de desenvolvimento no [ADR-015](../../docs/architecture/adr/015-crypto-ledger-core.md), KMS/HSM fora de escopo do portfólio, ADR-027).
- [x] Persistência append-only, ingestão idempotente, HMAC-SHA256 e sequências por tenant com diagnóstico de lacunas e duplicatas.
- [x] Checkpoints crescentes e prova de consistência persistida, com inclusão e adulteração verificadas offline em PostgreSQL de teste ([ADR-016](../../docs/architecture/adr/016-audit-persistence.md)).
- [x] Endpoint `GET /v1/audit/proofs/{eventId}` (escopo `audit:read`, 404 neutro entre tenants, 409 com lag, 501 sem auditoria); prova verificada offline nos testes.
- [ ] Testemunha externa (não feita; fora de escopo do portfólio, ADR-027: exigiria terceiro independente; o verificador offline cobre a verificação sem testemunha).
- [x] CLI offline [audit-verify](../../docs/security/02-crypto-ledger.md#verificador-offline-audit-verify).
- [x] Medição em desenvolvimento de append, checkpoint, provas e lag ([resultados](../../docs/security/02-crypto-ledger.md#medição-em-desenvolvimento), `AuditMeasurementTests`). Cobre um tenant e um log em PostgreSQL de teste, até 5.000 folhas, lag em eventos e o caso de uso de prova (409). Não é benchmark de produção: sem rede, sem carga multi-tenant, sem metas, sem lag em tempo.

## Restrições e riscos

Não publicar PII, não implementar criptografia própria, blockchain externa só pesquisa.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
