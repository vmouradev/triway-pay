# App do lojista — 006

Status: proposta | Release: R0 | Requisitos: FR-10, FR-22 | Backlog: B12

## História e valor

Operador acompanha ciclo de pagamento e integrador consulta documentação.

## Escopo funcional e técnico

- Modelo: Projeções de leitura, filtros, timeline, roles.
- Contratos: Blazor + API v1; OpenAPI; SDK TypeScript opcional.
- Referência: [documento de desenho](../../docs/ux/01-portais.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: Estados Unknown e pendentes distinguíveis; filtros paginados; acesso por escopo; e2e da jornada.
- Testes mínimos vinculados: TC-08, TC-09 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

- [x] Layout responsivo em Blazor SSR estático.
- [ ] Autenticação parcial. Login local em Development com cookie e vínculo revalidado. OIDC e MFA: **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): exigem provedor de identidade e dependência nova.
- [x] Visão geral em `/app`, somente leitura com `payments:read`. Contagens por estado e total dos pagamentos em `Captured` por moeda, com horário UTC da consulta (não inclui estornados nem estornados em parte; valor líquido fica para quando houver leitura de estornos). Fora do escopo desta entrega ficam taxa de aprovação, fila, PSP, gráficos e intervalo de datas.
- [x] Lista/detalhe de pagamentos por tenant, com filtro de estado e paginação por cursor.
- [x] Conciliação somente leitura no app com `reconciliation:read`. Lista por estado e cursor (25 casos), detalhe das linhas e aviso sobre a ausência de candidatos do ledger. A conciliação ponta a ponta segue pendente na spec 007. Importação e decisão pelo app ficam fora desta entrega e exigem autorização humana.
- [x] Ledger. Lista paginada e detalhe em `/app/ledger` e `/app/ledger/{id}`, com totais de débitos e créditos. Nenhum papel atual concede `ledger:read`. A concessão do escopo e as operações de escrita ficaram de fora. O E2E usa uma identidade com escopo adicional apenas no teste autorizado.
- [x] Webhooks. Lista e detalhe com entregas paginadas e reativação de endpoint desativado com `webhooks:write` e antiforgery. Demais ações administrativas pendentes.
- [x] Docs. Consulta das operações e download do OpenAPI em `/app/docs` para usuários autenticados do app. SDK, playground e exemplos ficaram de fora.
- [x] E2E HTTP de pagamentos com PostgreSQL e HTTPS local.
- [ ] E2E de teclado. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): exigiria uma ferramenta de automação de navegador como dependência nova. O app usa HTML semântico, foco visível e rótulos, sem teste automatizado de teclado.

## Restrições e riscos

Sem indicadores fictícios não rotulados; sem coleta de cartão.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
