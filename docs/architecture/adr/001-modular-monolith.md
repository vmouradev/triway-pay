# ADR-001 — Monólito modular

Status: proposto | Responsável: Victor Moura

Contexto: um desenvolvedor e domínio financeiro fortemente consistente. Decisão: módulos separados por contrato dentro de uma implantação .NET, workers escaláveis. Alternativas: microsserviços, monólito sem fronteiras. Consequências: transações locais simples; exige testes de dependências. Extrair serviço somente com necessidade de escala, isolamento ou ownership demonstrada.

Aceite: revisão humana, teste relevante e registro das evidências. Revisar após auditoria do repositório ou mudança de risco.
