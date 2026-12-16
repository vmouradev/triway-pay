# ADR-010 — Segredos de assinatura de webhook

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). Histórico: Proposta para revisão humana (2026-12-14). Decisão para desenvolvimento e testes locais: [HashiCorp Vault Transit](../../operations/02-vault-local.md) com chave derivada por contexto de tenant e endpoint. O identificador `vault:<nome>` permanece estável e o ciphertext contém a versão da KEK. KMS e hospedagem de produção a definir. Revisão humana de chaves e licenciamento pendente.

**Responsável** — Victor Moura

## Contexto

O ADR-007 descreve um chaveiro por tenant. Esta decisão restringe o escopo ao par tenant e endpoint para limitar o impacto de um vazamento e preserva o formato v1.

## Decisão (proposta)

- **Um segredo por endpoint**, gerado no servidor (32 bytes de `RandomNumberGenerator`), exibido ao lojista **uma única vez**.
- Cada emissão gera uma DEK aleatória exclusiva de 32 bytes. O `WebhookSecretCipher` usa AES-256-GCM da BCL com nonce aleatório de 12 bytes e tag de 16 bytes. A AAD em ASCII concatena os GUIDs de tenant e endpoint no formato N minúsculo, de tamanho fixo, e o `kid` exato do ADR-007. A porta `IKeyEncryptionKey` embrulha a DEK e identifica a versão da KEK sem exportá-la. O adaptador deve devolver um buffer exclusivo no desembrulho para permitir sua limpeza.
- O chamador autorizado fornece o tenant autenticado. Somente criação e rotação em `IWebhookSecretStore` permitem consumir o segredo uma vez com `TakeSecret`. O chamador limpa os bytes após a entrega. Se perder a resposta, precisa rotacionar. A listagem interna devolve `WebhookKey` para assinatura e verificação, com a atual primeiro.
- A linha do endpoint serializa as mudanças. O instante UTC de criação cresce ao menos um microssegundo por emissão, inclusive em empates. A sobreposição começa na criação da sucessora imediata, mesmo que ela depois seja aposentada. A chave atual nunca expira. A política implementada em `WebhookSecretPolicy` permite a retirada normal a partir de 24 horas e encerra a validade da anterior ao completar 7 dias (168 horas). O PostgreSQL calcula o corte em cada consulta.
- `DevelopmentKeyEncryptionKey` é efêmera, exclusiva de Development e testes. Usar uma instância por processo. Reiniciar perde acesso aos envelopes locais. A escolha do provedor de KMS e o adaptador de produção seguem pendentes do responsável.
- Segredo, chave e texto cifrado nunca em log, resposta de erro ou Git.

## Administração HTTP v1

O tenant vem de `AuthenticatedContext`. Os escopos independentes `webhooks:read` e `webhooks:write` exigem concessão explícita. Credenciais existentes mantêm seus escopos. Aplicam-se os estados de autenticação do ADR-011. Com escopo adequado, um ID de outro tenant recebe 404.

- Com leitura, GET `/v1/webhook-endpoints` devolve até 100 cadastros por criação decrescente e GET `/v1/webhook-endpoints/{id}` devolve um cadastro. O resumo contém `id`, `url`, `eventTypes`, `enabled` e, pelo [ADR-013](013-webhook-endpoint-auto-disable.md), `disabledAt` e `disabledReason`.
- Com escrita, POST na coleção recebe `url` e `eventTypes` em JSON de até 16 KiB. Campos duplicados ou desconhecidos são inválidos. O cadastro valida HTTPS, autoridade, porta, endereço literal e 1 a 20 identificadores. A entrega repete a validação e verifica os endereços resolvidos por DNS. A publicação continua limitada aos tipos públicos do Host. A transação serializa os cadastros por tenant e recusa o 21º com 422.
- A criação responde 201 com Location, dados do cadastro e `secret` contendo `keyId` e `value`. POST `/v1/webhook-endpoints/{id}/secrets` com escrita e sem corpo responde 201 com Location e apenas o objeto `secret` aninhado. Remova o prefixo `whsec_` e decodifique base64url sem padding para obter os 32 bytes do ADR-007. Ambas as respostas usam `Cache-Control: no-store` e `Pragma: no-cache`. O emissor consome e limpa o buffer binário. Logs operacionais das alterações contêm somente identificadores e, na aposentadoria, o modo.
- São escritas administrativas sem `Idempotency-Key`. O segredo só aparece na resposta da emissão. **Após timeout, liste os endpoints, identifique o cadastro e rotacione.** Repetir a criação pode duplicar entregas. Se faltar o serviço de segredos, as escritas que dependem dele retornam 503 antes de gravar. Se a primeira emissão falhar após a gravação do cadastro, a API responde 500 genérico e registra apenas tenant e endpoint. Sem chave, as entregas ficam adiadas. O POST de rotação também emite a primeira chave ausente.
- DELETE `/v1/webhook-endpoints/{id}/secrets/{keyId}` exige `webhooks:write`. Sem parâmetro ou com `?immediate=false`, a retirada antes de 24 horas responde 409. Com `?immediate=true`, uma chave substituída pode ser retirada imediatamente. Valores diferentes de `true` e `false`, vazios ou repetidos recebem 400. Sucesso devolve 204. A chave atual sempre recebe 409. Chave inexistente, de outro tenant, aposentada ou expirada recebe 404.
- **Suspeita de vazamento da atual**. Rotacione, instale o novo segredo no receptor e aposente imediatamente a anterior pelo seu identificador. Remova a chave comprometida também do receptor. Se as cinco vagas estiverem ocupadas, retire uma chave anterior antes da rotação. Para uma chave já substituída, use diretamente a retirada imediata. Chaveiros carregados antes da retirada podem estar em uso em tentativas em andamento.
- A migração `20261214150000` preserva o histórico. Aposentadorias explícitas gravam `retired_at` e `retired_mode` juntos e registram `retiredMode` no log operacional. Retiradas anteriores recebem `Scheduled`. A retirada emergencial grava `Immediate`. A expiração automática (`Expired`) é determinada pela sucessora em consulta, sem atualização em lote nem evento de retirada manual. Nesse caso os dois campos continuam nulos. DELETEs repetidos sobre uma chave expirada devolvem 404 sem gravar dados nem emitir eventos operacionais. A consulta do chaveiro também é silenciosa. O Down recusa modos incompatíveis com o esquema anterior. Após retirada imediata, corrija por nova migração.
- A aposentadoria usa o mesmo instante do PostgreSQL (`CheckedAt`) para verificar a validade, aplicar o piso e gravar a retirada, respeitando `retired_at >= created_at`. A migração `20261214160000` restringe o CHECK às duas intenções de `RetirementRequest`, que também identificam as retiradas efetivadas. Se houver registros externos com `Expired`, a migração falha sem reescrever o histórico. Investigue a origem antes de prosseguir. O Down restaura o CHECK anterior.

## Consequências

- O fan-out grava o ID do endpoint. A FK composta com o tenant impede referências a outro tenant. O primeiro vínculo, a URL e o corpo sobrevivem a replays pela mesma chave de idempotência (tenant, evento e URL), reservas, resultados e quarentena. Linhas antigas mantêm `endpoint_id` nulo, sem inferir identidade pela URL.
- A cada tentativa, `IWebhookKeyringProvider` consulta as chaves válidas do par. O snapshot imutável assina com a primeira e verifica pelo identificador exato durante a sobreposição. Sem vínculo, sem chave válida ou com falha de assinatura, a entrega permanece pendente por mais um minuto, sem tentativa, DNS ou POST. O log de indisponibilidade inclui apenas IDs de tenant, entrega e evento.
- O Host registra o armazenamento e o provedor somente em Development com PSP Fake. O ambiente vem de `IHostEnvironment`. A [configuração local](../../operations/01-executar-localmente.md) seleciona Vault Transit ou, na ausência de endereço e nome, uma KEK efêmera por Host. Configuração incompleta ou inválida impede a partida. Fora dessa combinação de ambiente e PSP, a composição de webhooks devolve chaveiro nulo e o Host continua recusando a partida.
- A migração é aditiva. Depois da primeira emissão, preservar a tabela e corrigir por nova migração. Usar Down apenas em base vazia.
- Dependência operacional do KMS escolhido (disponibilidade, custo, rotação da KEK).
- Revisão humana obrigatória (AGENTS.md: chaves).

## Pendências levantadas na revisão independente (não resolvidas)

- **Contexto da KEK**: a porta já recebe `tenant:<id>/endpoint:<id>` em `WrapAsync`/`UnwrapAsync`; o adaptador de produção deve usá-lo como contexto autenticado (ex.: EncryptionContext) para política de acesso e auditoria por tenant.

### Idempotência por endpoint (revisão independente do vínculo entrega → endpoint)

A unicidade de `webhook_deliveries` passa de `(tenant, evento, URL)` para `(tenant, evento, URL, endpoint_id)` com `NULLS NOT DISTINCT`. Dois endpoints do mesmo tenant com a mesma URL e segredos diferentes recebem uma entrega cada, assinada com o segredo do respectivo endpoint; linhas legadas sem endpoint continuam idempotentes entre si. O `Down` da migração recria a unicidade antiga e falha se já existirem entregas duplicadas por endpoint (rollback exige limpeza prévia).

Pendências conhecidas (baixa gravidade): entregas legadas com `endpoint_id` nulo e entregas sem chave válida são adiadas sem teto (não gastam tentativa), sem estado terminal nem alarme; o log do adiamento omite o tipo da exceção.

### Teto de chaves válidas e limites da API (revisão independente da API de cadastro)

Cada endpoint aceita no máximo **5 chaves válidas** ao mesmo tempo. A emissão que ultrapassaria o limite responde `409`. A aposentadoria ou a expiração libera a vaga. Listagem, consulta de existência e contagem usam o mesmo filtro antes do desembrulho da DEK. O cancelamento da requisição agora propaga (não vira `500`) e o tenant suspenso tem teste de regressão nas cinco rotas (`403`).

Pendências conhecidas (baixa): sem rate limit na rotação além do teto; duas primeiras emissões concorrentes podem devolver `500` a uma delas (o retry resolve, sem perda de chave); os eventos de sucesso (criado, rotacionado, aposentado) são registrados com `IOperationalLog.Error` por falta de um nível informativo, o que polui alertas; falta log informativo e auditoria persistente.

## Riscos abertos da revisão do teto de sobreposição

- A cada entrega, `ValidKeys` usa uma subconsulta correlacionada ao tenant e ao endpoint sobre todo o histórico. O custo pode crescer com as linhas aposentadas ou expiradas. Avaliar o uso do índice existente da restrição única em (tenant_id, endpoint_id, created_at) ou uma política de retenção.
- O registro da aposentadoria não identifica o ator.
- Permanecem os avisos CS8524 preexistentes nos switches de WebhookEndpoints.cs.
- A diferença real entre os relógios da aplicação e do PostgreSQL ainda não foi medida.
