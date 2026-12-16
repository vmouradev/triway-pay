# Identity & Tenant — 003

Status: proposta | Release: R0 | Requisitos: FR-01, NFR-01, NFR-07 | Backlog: B05

## História e valor

Administrador cria usuários/credenciais de escopo limitado; tenant A não acessa B.

## Escopo funcional e técnico

- Modelo: Tenant, Membership, ApiClient, scopes e policy.
- Contratos: OIDC e credenciais de serviço; autorização por objeto em todas as rotas.
- Referência: [documento de desenho](../../docs/security/03-appsec.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: Acesso cruzado negado em API, cache, export e busca; chave revogada não funciona; usuário sem escopo não escreve.
- Testes mínimos vinculados: TC-08, TC-12 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

- [x] Definir papéis (Viewer, Operator, Admin; mapeamento para escopos é proposta do ADR-014, pendente de revisão humana).
- [x] Resolver tenant autenticado (credencial de API e cookie do app; tenant nunca vem do corpo ou header).
- [x] Autorização (escopos por rota; operações de plataforma separadas, ADR-012).
- [x] Testes negativos (acesso entre tenants, credencial revogada, escopo ausente).
- [x] Rotação e auditoria — **referência de portfólio, sem expiração automática**. O [ADR-026](../../docs/architecture/adr/026-api-credential-rotation.md) cobre rotação com graça, auditoria transacional e último uso. O [ADR-030](../../docs/architecture/adr/030-credential-management-routes.md) expõe `POST /v1/credentials`, `/{clientId}/rotate` e `/{clientId}/revoke` com o escopo `credentials:manage` (nenhum papel de usuário o recebe), anti-escalada de escopos (emissão e rotação), token exibido uma vez e limite de 20 credenciais ativas por tenant (emissão e rotação). Sem revogação em cascata. Limitações: não há expiração automática nem interface no app (somente API), e a revisão humana é recomendada antes de qualquer uso real.

## Restrições e riscos

Sem contas padrão de produção ou confiança em tenant enviado no body.

Exceção proposta pelo responsável para as duas rotas ops do [ADR-012](../../docs/architecture/adr/012-platform-operations.md). Somente uma credencial exclusiva da plataforma com o escopo correspondente pode selecionar o tenant alvo pelo caminho. A identidade do operador continua autenticada.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
