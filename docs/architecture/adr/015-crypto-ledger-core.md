# ADR-015 — Núcleo verificável do CryptoLedger

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

Status proposto em 2026-12-14. Responsável pela revisão do produto, Victor Moura.

## Contexto

A primeira etapa de B14 deve permitir reproduzir TC-10 e TC-11 sem infraestrutura. Os ADRs 003 e 006 orientam a confiança independente e a separação por portas. O módulo Audit na primeira fatia dependia exclusivamente da BCL. A segunda acrescenta SharedKernel e os consumidores definidos no [ADR-016](016-audit-persistence.md).

## Decisão proposta

- Fixar o [perfil v1](../../security/02-crypto-ledger.md#estado-da-implementação) sobre o [RFC 8785](https://www.rfc-editor.org/rfc/rfc8785). O esquema fechado permite emitir as chaves já ordenadas e rejeitar representações alternativas. Um serializador JSON genérico pode mudar escapes ou ordem. Um JCS completo ampliaria o escopo para números e estruturas desnecessárias.
- Implementar a estrutura e os caminhos do [RFC 9162 §2.1](https://www.rfc-editor.org/rfc/rfc9162#section-2.1) sobre SHA-256 da BCL. Não há biblioteca Merkle no inventário do módulo. Isso evita uma dependência nova e permite conferir cada nó contra vetores externos. A decisão diverge da preferência inicial por biblioteca revisada e transfere ao projeto a responsabilidade pela correção dos caminhos. Reavaliar uma biblioteca revisada compatível antes de produção.
- Usar ECDSA P-256/SHA-256 da BCL com IEEE P1363 de largura fixa e contexto exclusivo. A porta ICheckpointSigner recebe a mensagem inteira. O adaptador de desenvolvimento gera uma chave efêmera e exporta apenas a pública. Uma integração KMS/HSM futura terá de respeitar os mesmos bytes e aplicar SHA-256 uma única vez.

## Consequências e revisão

Cada subárvore perfeita é armazenada uma vez. A memória cresce linearmente. O acumulador em memória exige um escritor por vez. Os verificadores precisam apenas de provas, eventos, chaves públicas e checkpoints. Mudanças de representação exigem nova versão e vetores de interoperabilidade.

A implementação dos caminhos, dos limites de entrada e do vínculo entre assinatura, log e histórico é sensível e exige revisão humana e criptográfica independente. Conferir vetores CT e Python em MerkleTests e os casos adversos em OfflineTests. Uma chave comprometida ou duas visões isoladas sem comparação ainda podem enganar o observador. A aprovação deste núcleo não substitui testemunha, gestão de chaves, revisão de privacidade ou testes de recuperação.

## Riscos aceitos e pendências da revisão independente

- **Assinatura ECDSA maleável (s alto):** a verificação aceita `s` alto. Nada deriva identidade ou deduplicação da assinatura; se isso mudar, rejeitar `s > n/2`.
- **Compromisso previsível resolvido na fatia 2.** AuditIngestion exige HMAC-SHA256 com separação de domínio e ID do evento. A porta IAuditCommitmentKey mantém a chave fora do evento. O formato v1 preserva os 64 dígitos hexadecimais. O verificador offline autentica os bytes comprometidos e não tem a chave para recalcular o HMAC. KMS e rotação continuam pendentes.
- **Identificadores opacos:** `LogId`, `Tenant`, `EventId` e `Type` só aceitam `A-Za-z0-9._:-` (1 a 256 caracteres), para não carregar texto livre nem PII.
- **`Checkpoint.Time` é afirmado pelo assinante:** não é prova de tempo; defasagem de relógio num checkpoint legítimo pode virar `CheckpointRollback` (falso positivo).
- **`Seq` não é ligado ao índice da folha:** o mesmo evento pode entrar duas vezes e ainda verificar; o escritor PostgreSQL agora deduplica por event_id e consulta lacunas por tenant.
- **`MerkleTree` em memória:** não é thread-safe, exige um escritor por vez, falha em `Append` deixa a árvore inconsistente, guarda hash em hexadecimal (cerca de 300 bytes por nó) e o teto é 2^31 folhas. Aceitável para o núcleo; a persistência limita a reconstrução por quantidade de folhas.
- **`DevelopmentSigner` é público:** nada impede o uso em produção; a produção usa KMS/HSM atrás de `ICheckpointSigner`. Candidato a teste de arquitetura quando houver consumidores.
- **Vetores:** só as raízes têm vetor público independente (Certificate Transparency, n até 8). Caminhos de inclusão e consistência vêm de uma implementação de referência em Python do próprio autor da fatia; os testes alteram cada nó e cada posição para todo n até 17 e exigem falha.
- **Revisão humana e criptográfica independente continua obrigatória** para o verificador de consistência, a política de chaves e a aceitação do conjunto de assinatura.
