# ADR-030 — Rotas HTTP de gestão de credenciais de API

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027).

## Contexto

O ADR-026 criou o caso de uso interno `ApiClientIssuer` (emitir, rotacionar, revogar) com auditoria transacional, sem rota. O ADR-027 deixou a rota e o escopo de gestão para uma decisão posterior. Este ADR expõe o caso de uso por HTTP, sem dinheiro real e sem interface no app.

## Decisão

**Escopo.** Novo escopo `credentials:manage`, conhecido por `Scopes.IsKnown` e protegido por política própria. Não pertence a nenhum papel de usuário (Viewer, Operator, Admin): só credenciais de API emitidas explicitamente com ele. Não é escopo de plataforma e, pela regra existente, não se mistura com `ops:`. Isto ajusta o ADR-027, que previa o papel Admin como autor: Admin só gere credenciais quando o lojista emitir, por canal interno, uma credencial de API com este escopo.

**Rotas** (tenant sempre da identidade autenticada; um `tenantId` no corpo é rejeitado e header ou query são ignorados):

- `POST /v1/credentials`, corpo `{"scopes": [...]}`: 201 com `clientId`, `token`, `scopes`.
- `POST /v1/credentials/{clientId}/rotate`, corpo opcional `{"graceHours": 0..168}` (padrão 24): 200 com `clientId`, `token`, `scopes`, `previousClientId`, `graceHours`. A antiga vale até o fim da graça. Os escopos da original são mantidos, e só se rotaciona credencial cujos escopos o chamador possui (sem `ops:`), para que a rotação não conceda poder que ele não tem. A verificação ocorre sob o bloqueio da credencial, na mesma transação; se falhar, a resposta é o mesmo 404 de credencial inexistente, sem efeito.
- `POST /v1/credentials/{clientId}/revoke`: 204. Revoga já, ou antecipa a revogação agendada pela rotação.

**Anti-escalada.** Os escopos pedidos devem ser conhecidos, não podem começar com `ops:` e devem pertencer ao chamador (subconjunto, podendo ser igual: um subconjunto estritamente menor impediria o chamador que só tem `credentials:manage` de renovar sua própria capacidade). Como o chamador sempre tem `credentials:manage`, ele pode delegá-lo; o escopo nunca é obtido de outra forma. Lista vazia, maior que 32 itens ou violação resultam em 422 genérico, sem dizer qual escopo falhou.

**Respostas.** 400 para corpo malformado, campo desconhecido ou `graceHours` fora de 0 a 168 ou não inteiro; 401 sem credencial válida; 403 sem o escopo; 404 idêntico para credencial inexistente, de outro tenant, com escopos que o chamador não possui ou, na revogação, já revogada; 409 para rotação de credencial já revogada ou com revogação agendada; 422 para escopos inválidos, escalada na emissão ou limite (emissão e rotação). Erros usam ProblemDetails genérico.

**Segredo.** O token aparece uma vez no corpo da resposta, com `Cache-Control: no-store` e `Pragma: no-cache` (o prefixo `/v1/credentials` também recebe `no-store` em 401, 403 e 500). Nunca é gravado em log, erro ou auditoria (o caso de uso já grava só o hash). Um teste captura os logs e a tabela de auditoria.

**Auditoria.** O `actor` é o `clientId` da credencial autenticada, derivado da identidade e nunca do corpo. A auditoria é a transacional do ADR-026.

**Sem idempotência.** Não há `Idempotency-Key`: repetir a emissão cria outra credencial e repetir a rotação após sucesso resulta em 409. Quem perder a resposta deve revogar a credencial criada, que consta na auditoria, sem recuperar o segredo.

**Limite.** No máximo 20 credenciais ativas por tenant (revogadas e vencidas não contam; as em graça contam), configurável em `Credentials:MaxActivePerTenant` (1 a 1000, só dígitos; valor inválido impede a inicialização com mensagem clara, sem ecoar o valor). A contagem e a inserção ocorrem na mesma transação, serializadas por `SELECT ... FOR NO KEY UPDATE` na linha do tenant. O mesmo limite vale na rotação, sob o mesmo bloqueio do tenant: uma rotação que mantém a antiga ativa (graça maior que zero) com o tenant já no limite resulta em 422 sem efeito; com graça zero o total não aumenta e a rotação é permitida. A revogação nunca é limitada nem exige escopos, para permitir recuperação e liberar vagas.

## Limitações aceitas

- Sem expiração automática de credenciais; a rotação é sempre manual (recomendação do ADR-027: a cada 90 dias).
- Sem interface no app; a gestão é só por API.
- Sem cota própria de requisições. As rotas ficam sob o rate limit geral do ADR-028 (cota por cliente autenticado ou por IP) e declaram a resposta 429 no contrato.
- Revogar a última credencial com `credentials:manage` encerra a gestão por API; nova emissão exige o canal interno.
- Credencial com `credentials:manage` pode emitir outras com o mesmo escopo: o comprometimento de uma delas permite criar persistência. Mitigação: poucas credenciais com o escopo, rotação e revogação.
- **Sem revogação em cascata (risco aceito).** Uma credencial com `credentials:manage` vazada pode emitir credenciais filhas que sobrevivem à revogação do pai. A resposta ao incidente exige revogar também as filhas, localizadas pela auditoria. Não há cascata implementada.
- Revisão humana recomendada antes de qualquer uso real (dinheiro, autorização e chaves).

## Alternativas

Rotação sem checar os escopos do chamador foi descartada por permitir escalada (um chamador só com `credentials:manage` obteria o segredo de uma credencial mais poderosa). Conceder o escopo ao papel Admin exigiria vincular o usuário do app a operações de credencial sem interface nem confirmação de ação sensível. Subconjunto estritamente menor foi rejeitado pelo bloqueio descrito acima.

## Limitações aceitas após a segunda revisão de segurança

- **Revogação sem dominância de escopos:** diferente da emissão e da rotação, `revoke` não exige que os escopos do alvo estejam contidos nos do chamador. Decisão: a revogação é o caminho de recuperação e só reduz poder, então não vaza segredo. Risco aceito: uma credencial com `credentials:manage` pode revogar qualquer credencial do próprio tenant (negação de serviço interna ao tenant), inclusive as de escopo maior; no tenant da plataforma, também as `ops:`. Quem tem `credentials:manage` já tem poder de gestão sobre o tenant.
- **Rotação da própria credencial de plataforma:** a regra de delegação recusa lista vazia, mais de 32 escopos e `ops:`, então uma credencial `ops:` recebe 404 ao tentar se auto-rotacionar por esta rota.
- **Rotação interna sem limite:** o caminho interno sem `maxActive` não toma o bloqueio do tenant nem conta. A API sempre informa o limite; uma chamada interna concorrente com emissão pode exceder o limite em 1.
- **Corpo em HTTP/2 e HTTP/3:** uma requisição sem `Content-Length`, `Transfer-Encoding` nem `Content-Type` tem o corpo ignorado e a rotação usa a graça padrão de 24 horas. Em uma rotação por vazamento, envie sempre `Content-Type: application/json` e `graceHours`.
- **Janela de milissegundos:** os escopos do chamador vêm do início da requisição. Um chamador revogado durante a requisição ainda a conclui.
- Não há teste de rotações concorrentes no limite nem de rotação concorrente com emissão; só a emissão concorrente é testada.
