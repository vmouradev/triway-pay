# ADR-014 — Autenticação de usuários do app do lojista

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). Histórico: Proposta; escolha das opções delegada pelo responsável ao conselho consultivo em 2026-12-14 (ver `docs/engineering/09-conselho-de-decisoes.md`). Não é ratificação formal.

**Responsável** — Victor Moura

## Contexto

O app (spec 006) precisa autenticar pessoas. Hoje só existem credenciais de serviço com escopos (Bearer). O desenho prevê OIDC com MFA para administradores; ainda não há IdP escolhido nem hospedagem, e o projeto é de portfólio, sem produção.

## Decisão (proposta)

1. **Porta no módulo Identity** (`IUserAuthenticator`/`IUserDirectory`): resolve `(issuer, subject)` para uma identidade de usuário ou nega. Qualquer IdP é um adaptador (ADR-006).
2. **Vínculo mantido pelo Triway** em `user_membership (issuer, subject) → tenant, papéis, status`. O **tenant vem sempre do banco**, nunca de claim, cabeçalho, rota ou query. Papéis do Triway são mapeados para escopos pelo Identity; escopos `ops:*` só valem no tenant da plataforma.
3. **BFF com cookie**: sessão no servidor do app (cookie `HttpOnly`, `Secure`, `SameSite`, expiração curta, revalidação do vínculo e do status do tenant), antiforgery em todo POST. Nenhum token no navegador.
4. **Dois esquemas separados**: Bearer de serviço (API) e cookie de usuário (app). Um nunca autentica no lugar do outro.
5. **Agora:** adaptador de login local, **somente em Development** com usuários sintéticos; o Host falha na inicialização se ele estiver habilitado fora de Development. **Depois:** adaptador OIDC (Keycloak em Compose como primeiro), que exige o pacote `Microsoft.AspNetCore.Authentication.OpenIdConnect` (Microsoft, MIT; versão a fixar com justificativa antes de entrar).

## Alternativas

Entra External ID, Auth0 e Zitadel (cotas e MFA a conferir nas fontes oficiais); token direto no navegador (rejeitado: token em JavaScript).

## Consequências e riscos

- Não entrega MFA de administrador; é requisito antes de qualquer produção.
- O login local é uma conta privilegiada se vazar para fora de Development; a guarda de ambiente tem teste.
- A troca de tenant (usuário com vários vínculos) deve exigir reautenticação do contexto e auditoria (não implementado nesta fase).
- Revogação ou suspensão precisa ter efeito na próxima requisição, não só no login.

## Não verificado

Modo de hospedagem do Blazor em produção (Server × WASM); cotas e MFA dos provedores SaaS; compatibilidade de outros IdPs além do Keycloak.
