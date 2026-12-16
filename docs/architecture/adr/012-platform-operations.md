# ADR-012 — Operações da plataforma no outbox

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). Histórico: Proposta implementada em desenvolvimento, pendente de ratificação humana de autorização.

## Decisão do responsável

O operador usa uma credencial de API exclusiva do tenant da plataforma. A identidade continua vindo da autenticação. A exceção à regra de isolamento das specs 003 e 004 vale somente nas duas rotas abaixo. Nelas o caminho seleciona o tenant alvo, que deve existir. O operador pode atuar sobre qualquer tenant cadastrado. A suspensão verificada pelo ADR-011 é a do chamador.

O Host lê `Operations:PlatformTenantId` no início. Valor ausente, inválido ou GUID vazio desativa a emissão ops e responde 404 antes da autenticação nas rotas ops. O emissor e a política de Identity recusam misturar escopos ops e de lojista e exigem o tenant configurado para ops, inclusive ao ler credenciais adulteradas. Com a função habilitada, falha de autenticação resulta em 401 e falta de escopo ou suspensão em 403. O identificador do cliente no histórico vem da identidade autenticada.

## Contrato v1

- `GET /v1/ops/tenants/{tenantId}/outbox/dead` exige `ops:outbox:read`. A resposta traz `items` e `nextCursor` (nulo no fim). Cada item contém apenas `id`, `eventType`, `attempts`, `lastErrorType`, `deadAt`, `createdAt` e `replayCount`. Ordenação por morte decrescente e UUID crescente. `limit` aceita 1 a 100, padrão 50. `cursor` representa tenant, instante UTC e evento. O servidor valida formato e tenant. O cursor indica posição, não concede acesso nem congela o conjunto. Parâmetros inválidos recebem 400.
- `POST /v1/ops/tenants/{tenantId}/outbox/{eventId}/replay` exige `ops:outbox:write` e JSON estrito com um único campo `reason` de 1 a 200 caracteres Unicode, sem controles, quebras de linha ou texto só de espaços. Corpo inválido recebe 400, acima de 16 KiB recebe 413. Sucesso retorna 202 com `tenantId` e `eventId`. Tenant ausente, evento ausente, de outro tenant ou fora da quarentena recebem 404. O sexto replay de um evento novamente em quarentena recebe 409.

## Atomicidade e auditoria

Os casos de uso e portas ficam em Payments.Application porque o outbox já é gravado pelo adaptador de Payments e os consumidores já referenciam o módulo. Mantêm-se as dependências do ADR-006. A API traduz HTTP e o Host conecta o adaptador PostgreSQL.

O UPDATE condicional por tenant e evento bloqueia a linha ainda em quarentena e sem despacho. Em READ COMMITTED, outro pedido concorrente reavalia a condição após esperar. Sob o bloqueio, o adaptador conta os replays confirmados e insere em `outbox_replays` o ID do registro, alvo, evento, cliente e tenant do operador, motivo e instante do banco. Excesso ou falha desfazem o reset. O limite vitalício é cinco por evento. A aplicação apenas lê e insere no histórico. A migration é aditiva e a correção é por nova migration. O papel local também aplica migrations, sem REVOKE. Separar papéis e restringir alterações diretas antes de produção. A trilha não protege contra adulteração por um administrador do banco.

O motivo fica apenas na auditoria. O log operacional do replay inclui alvo, evento, cliente e resultado. A aceitação zera falhas e reagenda pelo relógio do PostgreSQL, respeitando a criação. O relay e os consumidores mantêm as regras de duplicação, assinatura e quarentena dos ADRs 008 e 010. O cadastro posterior ao evento não recebe histórico. Após timeout, consultar a quarentena e a contagem antes de decidir novo envio.

## Riscos residuais

Uma credencial de longa duração comprometida pode expor metadados ou forçar reprocessamento entre tenants. Não há rate limit, MFA, assinatura individual do operador ou aprovação em dois passos. A auditoria identifica a credencial, sem provar qual pessoa a usou. Separar leitura de escrita, guardar a credencial em cofre, revogar em caso de suspeita e evitar dados pessoais no motivo. A revisão humana de autorização e dos privilégios do banco segue pendente.

## Riscos residuais da revisão independente

- **Leitura sem auditoria.** `GET /v1/ops/tenants/{tenantId}/outbox/dead` expõe metadados (tipos de evento, contagens, datas) de qualquer lojista e não deixa trilha; só o replay audita. Auditar leitura é decisão humana pendente (custo: tabela ou log de leitura por consulta).
- **Configuração estrita.** `Operations:PlatformTenantId` só habilita com o GUID no formato canônico de 36 caracteres, sem espaços, chaves ou parênteses; qualquer variação deixa as rotas fechadas (teste cobre os formatos `N`, `B`, `P` e com espaços).
- **Texto do motivo.** Rejeita controle, formatação invisível (zero-width, bidi, BOM), separadores de linha e surrogate solto; mesmo assim o motivo é texto livre e deve ser escapado se a trilha for exportada (CSV, interfaces).
- **Privilégios do banco.** `outbox_replays` é append-only só por convenção da aplicação; faltam papéis e `REVOKE` antes de produção.
- Sem teste de concorrência sobre o teto de 5 replays (só sequencial; o `UPDATE` condicional serializa na prática); eventos de sucesso saem pelo log como `Error` por falta de nível informativo.
