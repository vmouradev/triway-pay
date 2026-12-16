# Triway Pay local

Somente para desenvolvimento com dados sintéticos. Não usar em produção. Use Docker, o SDK de global.json e o runtime ASP.NET Core 10. Na raiz, em PowerShell, crie um PostgreSQL 17 descartável com senha aleatória e porta restrita ao loopback.

```powershell
$env:POSTGRES_PASSWORD = [Guid]::NewGuid().ToString("N")
docker run --rm -d --name triway-local -p 127.0.0.1:55432:5432 -e POSTGRES_PASSWORD -e POSTGRES_DB=triway postgres:17
$env:ConnectionStrings__Payments = "Host=127.0.0.1;Port=55432;Database=triway;Username=postgres;Password=$env:POSTGRES_PASSWORD"
Remove-Item Env:POSTGRES_PASSWORD
docker exec triway-local pg_isready -U postgres -d triway
```

Quando o banco aceitar conexões, aplique as migrations explicitamente. O comando termina sem abrir o servidor. A inicialização normal nunca migra.

```powershell
dotnet run --project src/Triway.Pay.Host -- migrate
$env:DOTNET_ENVIRONMENT = "Development"
$env:Psp__Mode = "Fake"
dotnet run --project src/Triway.Pay.Host -- --urls http://127.0.0.1:5080
```

A conexão é obrigatória. Não grave a senha em arquivos nem imprima as variáveis. O servidor exige o modo Fake explícito em Development. Ajustes opcionais são `RefundDispatch__IntervalSeconds` (5 segundos, mínimo 1) e `RefundDispatch__BatchSize` (20 por tenant por etapa, mínimo 1).

O serviço de webhooks processa entregas já enfileiradas por tenant ativo. Configure `WebhookDelivery__IntervalSeconds` (padrão 5, de 1 a 4294967 segundos) e `WebhookDelivery__BatchSize` (padrão 20 por tenant, mínimo 1). A avaliação do destino tem limite de 5 segundos por entrega. Se o prazo expirar, o serviço agenda nova tentativa conforme a política de retry.

Em Development com `Psp__Mode=Fake`, o relay do outbox enfileira notificações para endpoints inscritos. Por padrão, publica `PaymentCaptured`, `RefundConfirmed` e `WebhookEndpointDisabled`. O PSP Fake permite POSTs HTTPS reais para destinos públicos aprovados. Use somente destinos de teste autorizados.

Cada envio usa a chave atual do tenant e do endpoint da entrega. Sem vínculo (linhas antigas), sem chaves válidas ou com falha ao abri-las, o worker adia a entrega em `Pending` por um minuto sem consumir tentativa, consultar DNS ou enviar POST. Reiniciar o Host com a KEK efêmera torna os segredos anteriores ilegíveis. Use banco descartável.

Para usar o Vault, antes de iniciar o Host, [provisione o Transit local](02-vault-local.md) e mantenha `VAULT_TOKEN` apenas no ambiente da mesma sessão. Defina as variáveis abaixo.

```powershell
$env:Webhooks__Vault__Address = $env:VAULT_ADDR
$env:Webhooks__Vault__KeyName = "webhooks"
```

A ausência de ambos os campos seleciona a KEK efêmera. Ao definir qualquer um, o Host exige os dois e o token do ambiente. Valida o formato na partida. Acesso ao cofre e disponibilidade da chave são verificados ao usá-los. Não há fallback em caso de falha. Para voltar ao modo efêmero, remova os dois campos e reinicie com uma base descartável.

Somente GET `/health/live` e GET `/health/ready` são anônimos. O primeiro indica processo ativo. O segundo retorna 503 se o banco não responder. A API exige credencial emitida internamente ou, com o escopo `credentials:manage`, pelas rotas `/v1/credentials` (ADR-030). Não há captura automática. O teste HostFlowTests aciona a captura no processo antes do estorno.

O Fake mantém uma conta por tenant em memória. Reiniciar perde as capturas simuladas. Use banco descartável. O exemplo limita o pagamento a 10.000 centavos de BRL, retém idempotência por um dia e usa um minuto para recuperação.

Após Ctrl+C, execute `Remove-Item Env:ConnectionStrings__Payments` e `docker stop triway-local`. O contêiner descartável será removido.

## Operação do Host (configuração e sondas)

Todas as chaves são opcionais e validadas na partida; valor inválido interrompe o Host com mensagem que cita só a chave ([ADR-032](../architecture/adr/032-host-operability.md)).

| Chave | Padrão | Regra |
| --- | --- | --- |
| `Hosting__TrustedProxies` | vazio (ignora `X-Forwarded-*`) | IPs ou CIDRs, como `Hosting__TrustedProxies__0=10.0.0.5` ou lista separada por vírgulas; até 100 entradas. Só conexões desses endereços têm `X-Forwarded-For` e `X-Forwarded-Proto` aplicados |
| `Hosting__ForwardLimit` | 1 | de 1 a 5 saltos de proxy. Acima de 1 só com a cadeia de proxies fixa e conhecida, todos listados em `TrustedProxies` |
| `Hosting__AllowWideTrustedProxies` | false | `/0` é sempre recusado; IPv4 menor que `/8` e IPv6 menor que `/32` exigem `true`. Inseguro: entrega o IP de partição do rate limit a quem controla o cabeçalho |
| `Hosting__ReadinessCacheSeconds` | 3 | de 0 a 30; guarda o resultado de `/health/ready` (inclusive 503) e serializa a verificação; 0 desliga |
| `Hosting__RequireHttps` | false | `true` liga o HSTS fora de Development; o TLS normalmente termina no proxy |
| `Hosting__ShutdownSeconds` | 30 | de 5 a 120 segundos para os serviços de segundo plano terminarem. Com valores altos eleve o `terminationGracePeriod` do orquestrador, senão há SIGKILL |

Fora de Development o Host recusa iniciar e lista os componentes só de desenvolvimento ativos (veja a tabela em [03-production-readiness](03-production-readiness.md)).

Para sondar a saúde, sem credencial:

```powershell
curl.exe -i http://127.0.0.1:5080/health/live
curl.exe -i http://127.0.0.1:5080/health/ready
```

`/health/live` devolve 200 se o processo responde. `/health/ready` devolve 200 com o PostgreSQL acessível e todas as migrations aplicadas; caso contrário, 503 com corpo vazio. As duas ficam fora das cotas de taxa e não aparecem no `openapi.json`. Restrinja-as à rede interna na borda.

## Cadastrar e rotacionar webhooks

Use uma credencial local emitida com `webhooks:read` para consultas e `webhooks:write` para alterações. Os exemplos usam placeholders. Substitua o domínio por um receptor HTTPS de teste autorizado. Execute cada comando separadamente em sessão privada sem gravação de terminal. Guarde cada segredo diretamente em um cofre e preserve o identificador da chave anterior para a retirada.

```powershell
$base = 'http://127.0.0.1:5080/v1/webhook-endpoints'
$auth = 'Authorization: Bearer <CREDENCIAL_LOCAL>'
'{"url":"https://receptor.example.invalid/webhook","eventTypes":["PaymentCaptured"]}' | curl.exe -sS -H $auth -H 'Content-Type: application/json' --data-binary '@-' $base
curl.exe -sS -H $auth $base
curl.exe -sS -H $auth "$base/<ENDPOINT_ID>"
curl.exe -sS -X POST -H $auth "$base/<ENDPOINT_ID>/secrets"
```

Na criação e na rotação, copie `secret.keyId` e `secret.value` da resposta única. Para verificar a assinatura, retire `whsec_` e decodifique o restante em base64url. Após timeout ou erro 500 na emissão inicial, consulte a lista e rotacione o cadastro existente. Sem chave, a entrega fica pendente. Repetir o cadastro pode duplicá-lo.

Depois de atualizar o receptor e aguardar pelo menos 24 horas desde a emissão da sucessora, retire a chave anterior. A API responde 409 se a chave ainda estiver protegida e 204 em caso de sucesso.

```powershell
curl.exe -i -X DELETE -H $auth "$base/<ENDPOINT_ID>/secrets/<KEY_ID_ANTERIOR>"
```

A anterior expira automaticamente 7 dias após a emissão da sucessora e libera uma das cinco vagas. A atual nunca expira. Se houver suspeita de vazamento da atual, rotacione primeiro com o POST acima, configure a nova chave no receptor e retire imediatamente a anterior. Se o teto impedir a rotação, retire antes uma das chaves já substituídas. Exclua também o segredo comprometido do receptor.

```powershell
curl.exe -i -X DELETE -H $auth "$base/<ENDPOINT_ID>/secrets/<KEY_ID_ANTERIOR>?immediate=true"
```

O modo imediato exige o mesmo escopo `webhooks:write` e só dispensa a espera de 24 horas. A atual continua protegida (409). Omitir o parâmetro equivale a `immediate=false`. Valor inválido ou repetido retorna 400. Uma chave ausente, expirada, aposentada ou de outro tenant retorna 404.

## Consultar e reativar um endpoint

Após dez ou mais falhas terminais seguidas ao longo de pelo menos cinco dias, confira `enabled`, `disabledAt` e `disabledReason` com `webhooks:read`. Para receber o aviso assinado, cadastre previamente outro receptor com `eventTypes` contendo `WebhookEndpointDisabled`. Se personalizar a lista pública, inclua esse tipo. Sem outro receptor, consulte a API e o log `webhook.endpoint.disabled`. Não há e-mail.

Corrija o receptor antes do POST com `webhooks:write`. O 200 retorna o resumo. A reativação zera a sequência. Repetir em um ativo preserva falhas recentes. As chaves e as entregas pendentes são mantidas.

```powershell
curl.exe -sS -H $auth "$base/<ENDPOINT_ID>"
curl.exe -sS -X POST -H $auth "$base/<ENDPOINT_ID>/enable"
```

## Consultar e reenviar entregas

Use as variáveis da seção de cadastro. Para consultar, conceda `webhooks:read`. Omita `state` para listar todos os estados. Mantenha o filtro ao enviar o `nextCursor` recebido e pare quando ele for nulo. A página padrão traz até 50 itens e o máximo é 100.

```powershell
$deliveries = "$base/<ENDPOINT_ID>/deliveries"
curl.exe -sS -H $auth "${deliveries}?state=Failed&limit=50"
curl.exe -sS -H $auth "${deliveries}?state=Failed&limit=50&cursor=<NEXT_CURSOR>"
```

Para reenviar uma entrega Delivered, Failed ou Exhausted, use `webhooks:write` e o `id` da entrega. O 202 confirma o agendamento. Pending, endpoint desativado ou dez reenvios já solicitados retornam 409. Após timeout, consulte o estado e o contador antes de repetir o POST. O receptor pode deduplicar pelo mesmo identificador de evento.

```powershell
curl.exe -i -X POST -H $auth "$deliveries/<DELIVERY_ID>/redeliver"
```

## Operação local do outbox

Aplique as migrations no banco descartável e use um tenant ativo dedicado à plataforma, separado dos lojistas. Antes de iniciar o Host, configure a variável que corresponde a `Operations:PlatformTenantId`.

```powershell
$env:Operations__PlatformTenantId = '<GUID_DO_TENANT_DA_PLATAFORMA>'
```

Reinicie o Host após alterações. Configuração ausente, inválida ou GUID vazio fecha as duas rotas com 404 e impede a emissão ops. No processo administrativo autorizado, use os serviços do Host configurado. O exemplo emite apenas leitura.

```csharp
var platform = services.GetRequiredService<PlatformTenant>();
var issuer = services.GetRequiredService<ApiClientIssuer>();
var issued = await issuer.IssueAsync(platform.Id, [Scopes.OutboxRead]);
var token = issued.TakeToken();
```

Transfira o token uma única vez ao cofre local sem imprimir ou versionar. Para escrita, emita outra credencial com `Scopes.OutboxWrite`. Não misture com escopos de lojista. Não há emissão HTTP de credenciais ops.

1. Com Bearer de leitura, consulte `GET /v1/ops/tenants/<GUID_ALVO>/outbox/dead?limit=50`. Para continuar, acrescente `&cursor=<NEXT_CURSOR>` no mesmo tenant.
2. Após corrigir a causa, com Bearer de escrita envie `POST /v1/ops/tenants/<GUID_ALVO>/outbox/<GUID_EVENTO>/replay` com `Content-Type: application/json` e `{"reason":"<MOTIVO_SEM_DADOS_SENSIVEIS>"}`. Use 1 a 200 caracteres em uma linha.
3. O 202 confirma o reagendamento. A entrega é assíncrona. Confira a quarentena após falhas ou timeout. O sexto replay de evento novamente morto retorna 409. Consulte os controles e riscos no [ADR-012](../architecture/adr/012-platform-operations.md).

## Serviço de IA compatível com a API da OpenAI (configuração)

Só a configuração existe por enquanto: o Host valida e registra `OpenAiCompatibleOptions`; nenhum cliente HTTP nem chamada a modelo foi implementado (ADR-004: IA fora do fluxo crítico, sem acesso ao banco financeiro). Qualquer serviço que fale o protocolo Chat Completions da OpenAI serve, basta apontar o endereço.

| Chave | Obrigatória | Padrão | Regra |
|---|---|---|---|
| `Ai:OpenAi:Model` | sim, para ativar | — | até 128 caracteres: letras, dígitos, `- _ . / :` |
| `Ai:OpenAi:BaseUrl` | não | `https://api.openai.com/v1/` | `https` em qualquer host; `http` só em loopback (`localhost`, `127.0.0.1`, `::1`); sem credenciais, query, fragmento ou `..` |
| `Ai:OpenAi:TimeoutSeconds` | não | 30 | de 1 a 120 |
| `OPENAI_API_KEY` | sim, para ativar | — | **somente variável de ambiente**; nunca em arquivo, Git, log ou mensagem de erro |

Sem nenhuma chave `Ai:OpenAi:*` a IA fica desligada e o Host sobe normalmente. Com a seção presente e configuração inválida, o Host falha na inicialização com mensagem genérica que não repete o endereço nem a chave.

```powershell
$env:OPENAI_API_KEY = "<sua chave>"   # não commitar
dotnet run --project src/Triway.Pay.Host -- --Ai:OpenAi:Model=<modelo> --Ai:OpenAi:BaseUrl=<endereco-da-api>
```
