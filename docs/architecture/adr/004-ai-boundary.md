# ADR-004 — IA fora do caminho crítico

Status: proposto | Responsável: Victor Moura

Contexto: LLM pode ser manipulado. Decisão: serviço isolado e inicialmente read-only; toda ferramenta passa por autorização determinística e VAEP futuro. Alternativa: agente com acesso direto a PSP/SQL. Consequência: mais contratos, menos autonomia, falha da IA não interrompe pagamento.

Aceite: revisão humana, teste relevante e registro das evidências. Revisar após auditoria do repositório ou mudança de risco.
