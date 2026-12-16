# ADR-003 — Auditoria verificável

Status: proposto | Responsável: Victor Moura

Contexto: operador privilegiado pode reescrever banco. Decisão: compromissos Merkle, assinatura por KMS e testemunha com credenciais independentes; sem PII on-chain. Alternativa: hash chain local ou blockchain pública imediata. Consequência: cobertura após checkpoint, confiança nas chaves e testemunha; provar inclusão não prova veracidade econômica.

Aceite: revisão humana, teste relevante e registro das evidências. Revisar após auditoria do repositório ou mudança de risco.
