# ADR-011 — Resposta para tenant suspenso

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). Histórico: Proposta implementada na API v1, pendente de revisão humana (rascunho de 2026-12-14)

**Responsável** — Victor Moura

## Contexto

O autenticador real respondia 401 para tenant suspenso, enquanto a política e os fakes usavam 403.

## Decisão proposta

- **401** quando a autenticação falha (credencial ausente, inválida, revogada ou desconhecida), sem distinguir os casos.
- **403** com código de erro estável `tenant_suspended` quando a credencial é válida mas o tenant está suspenso. A credencial válida já prova a identidade do chamador, então não há vazamento de existência. Prática comum em APIs de pagamento (credencial válida, conta restrita = 403).

## Consequências

- Após validar a credencial e a revogação, o autenticador devolve a identidade com o tenant cadastrado. A política de Identity nega a operação e o handler acrescenta `code` ao Problem Details somente na suspensão.
- Os testes passam a exigir identidade autenticada e 403 para essa situação. Credencial revogada ou com segredo incorreto continua recebendo 401 mesmo durante a suspensão.
- Alteração registrada no [contrato v1](../04-api.md). Comunicar a mudança aos clientes antes de produção.
