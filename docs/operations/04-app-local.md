# App: login local e sessão (desenvolvimento)

## Abrir no navegador

Prepare o PostgreSQL descartável, defina `ConnectionStrings__Payments` e aplique as migrations conforme o [guia local](01-executar-localmente.md). Com o certificado de desenvolvimento HTTPS confiável, inicie o Host na raiz da solução em PowerShell.

```powershell
$env:DOTNET_ENVIRONMENT = "Development"
$env:Psp__Mode = "Fake"
$env:App__LocalDev = "true"
dotnet run --project src/Triway.Pay.Host -- --urls https://localhost:7080
```

Abra [o login local](https://localhost:7080/app/login) e escolha **Entrar no app**. O formulário envia o token antiforgery e abre **Pagamentos**. Acesse também [a entrada do app](https://localhost:7080/app) com a sessão ativa. Use **Sair** para encerrar a sessão por POST com antiforgery e voltar ao login. Ao encerrar o Host, remova a opção com `Remove-Item Env:App__LocalDev`.

O login cria o vínculo sintético, sem gerar pagamentos. A lista pode estar vazia. Para ver conteúdo, entre uma vez e rode o script de dados sintéticos (14 pagamentos em estados variados, só para este tenant local): `Get-Content scripts/dev-seed-payments.sql | docker exec -i triway-local psql -U postgres -d triway`. Ele é idempotente e **nunca deve ser usado fora do banco descartável de desenvolvimento**. Use o filtro de estado, avance em páginas de até 25 itens e abra um pagamento pelo identificador. As datas estão em UTC. Se o cursor expirar após reiniciar o Host, refaça o filtro. Em caso de indisponibilidade, informe ao suporte a referência exibida na tela.

Esta fatia de leitura em Blazor SSR estático funciona sem JavaScript ou SignalR. Ficam pendentes Overview, Refund, Ledger, Reconciliation, Audit, OIDC, MFA e E2E de teclado automatizado.

## Pix com PSP local por HTTP

Use uma sessão nova de PowerShell 7.4 ou superior no Windows, na raiz do repositório. Prepare o banco descartável `triway-local` e as migrations do [guia local](01-executar-localmente.md). Mantenha `ConnectionStrings__Payments` definida e o certificado HTTPS de desenvolvimento confiável. Pare o Host anterior. Use somente dados sintéticos, sem destinos de webhook externos. O [ADR-024](../architecture/adr/024-local-psp-simulator.md) descreve os limites.

### Iniciar os dois processos

O processo do simulador recebe um token aleatório de teste pelo ambiente. Sem token configurado ele gera um valor que não exibe. O Host mantém o modo de desenvolvimento explícito. Sem `Psp__Provider`, o adaptador continua sendo Fake.

```powershell
dotnet build Triway.Pay.sln
$env:DOTNET_ENVIRONMENT = "Development"
$env:Psp__LocalPsp__BaseUrl = "http://127.0.0.1:5081"
$env:Psp__LocalPsp__Token = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:Webhook__Secret = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:Webhook__Url = "http://127.0.0.1:5080/v1/psp/webhooks/localpsp"
$env:Webhook__Duplicate = "false"
$psp = Start-Process dotnet -WindowStyle Hidden -PassThru -Environment @{ ConnectionStrings__Payments = $null } -ArgumentList @(
  "tools/Triway.Pay.LocalPsp/bin/Debug/net10.0/Triway.Pay.LocalPsp.dll", "--urls", $env:Psp__LocalPsp__BaseUrl)
Remove-Item Env:Webhook__Url, Env:Webhook__Duplicate
$env:Psp__Mode = "Fake"
$env:Psp__Provider = "LocalPsp"
$env:App__LocalDev = "true"
$server = Start-Process dotnet -WindowStyle Hidden -PassThru -ArgumentList @(
  "src/Triway.Pay.Host/bin/Debug/net10.0/Triway.Pay.Host.dll", "--urls", "https://localhost:7080;http://127.0.0.1:5080")
```

Os dois processos herdam o mesmo `Webhook__Secret` de teste com pelo menos 32 caracteres, separado do Bearer. O simulador aceita apenas HTTP em 127.0.0.1 ou localhost. Para testar a deduplicação, defina `Webhook__Duplicate` como `"true"` antes de iniciá-lo. Sem `Webhook__Url` ele não envia avisos. O Host só registra a rota com LocalPsp, `App__LocalDev=true` e segredo configurado. A porta HTTP também expõe as outras rotas em loopback. Use HTTPS para login e API e nunca exponha as portas por túnel. Veja o [ADR-025](../architecture/adr/025-local-psp-webhook.md).

Aguarde a inicialização e entre em [login local](https://localhost:7080/app/login). O login de Viewer apenas lê. Para criar pagamentos pela API, provisione uma credencial sintética com escopo mínimo no PostgreSQL descartável. Somente o hash entra no banco. Não imprima as variáveis.

```powershell
$tenant = "5a143b44-6309-484b-b997-652e0d2665e1"
$client = [Guid]::NewGuid().ToString("N")
$bytes = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
$digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
$secret = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+','-').Replace('/','_')
@"
INSERT INTO api_clients (tenant_id, client_id, key_hash, scopes, created_at)
SELECT id, '$client', decode('$digest','hex'), ARRAY['payments:write'], now()
FROM tenants WHERE id = '$tenant' AND status = 'Active' AND plan = 'localdev';
"@ | docker exec -i triway-local psql -v ON_ERROR_STOP=1 -U postgres -d triway
```

### Criar e confirmar

Confira se o comando anterior retornou `INSERT 0 1`. A API retorna 202 com o ID. Em [Pagamentos](https://localhost:7080/app/payments), atualize a página após alguns segundos. O ciclo local só processa o tenant sintético ativo com `App__LocalDev=true` e `Psp__Provider=LocalPsp`.

```powershell
function New-LocalPix([long]$amountMinor) {
  $headers = @{ Authorization = "Bearer tpk_${client}_$secret"; "Idempotency-Key" = [Guid]::NewGuid().ToString("N") }
  $body = @{ amountMinor = $amountMinor; currency = "BRL"; method = "pix" } | ConvertTo-Json
  Invoke-RestMethod https://localhost:7080/v1/payments -Method Post -Headers $headers -ContentType application/json -Body $body
}
$pix = New-LocalPix 102
$pix.id
```

Quando aparecer como pendente, consulte a operação no simulador pelo ID local sem hífens e confirme pelo ID do PSP. O cabeçalho de conta pertence apenas ao simulador. Nunca o envie para a API do Host.

```powershell
$scope = "localpsp:" + ([Guid]$tenant).ToString("N")
$hash = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($scope))
$account = [Guid]::new([byte[]]$hash[0..15]).ToString("N")
$sandbox = @{ Authorization = "Bearer $env:Psp__LocalPsp__Token"; "X-Local-Account" = $account }
$base = $env:Psp__LocalPsp__BaseUrl
$key = "payment-" + ([Guid]$pix.id).ToString("N")
$operation = Invoke-RestMethod "$base/v1/payments?externalReference=$key" -Headers $sandbox
Invoke-RestMethod "$base/sandbox/payments/$($operation.id)/confirm" -Method Post -Headers $sandbox
New-LocalPix 103
New-LocalPix 104
```

Atualize a tela após a confirmação do Pix de 102 centavos. O aviso assinado dispara uma consulta imediata e só a resposta do PSP permite registrar a captura. Se o aviso se perder, o ciclo local volta a consultar após um minuto da tentativa inicial. Os finais 03 e 04 devolvem HTTP 504 no simulador. A consulta imediata confirma captura para 103 e recusa sem efeito para 104. Se a consulta falhar, o resultado fica incerto, sem novo envio. Os finais 01 e 05 simulam recusa e captura imediatas.

### Encerrar

Revogue o cliente sintético, encerre os processos e feche a sessão dedicada para descartar as variáveis. Descarte também o banco de teste. A conta local é estável. Reiniciar o simulador apaga as operações e os avisos em fila.

```powershell
"UPDATE api_clients SET revoked_at = now() WHERE tenant_id = '$tenant' AND client_id = '$client';" |
  docker exec -i triway-local psql -U postgres -d triway
Stop-Process -InputObject $server,$psp
Remove-Item Env:Psp__LocalPsp__Token, Env:Psp__LocalPsp__BaseUrl, Env:Psp__Provider, Env:App__LocalDev
Remove-Variable bytes, secret, sandbox
```

## Webhooks no app

O login local cria um Viewer. Para conferir a tela, use um vínculo sintético de Admin de lojista já provisionado no PostgreSQL descartável. O escopo `webhooks:read` é reavaliado em cada requisição. Viewer e Operator não veem o link e recebem 403 nas duas rotas. O Admin da plataforma também não tem esse escopo.

Em [Webhooks](https://localhost:7080/app/webhooks), confira os endpoints, eventos assinados e estados. A URL mostra apenas esquema, host e caminho. Um endpoint desativado informa data UTC e motivo, quando registrado. Depois de corrigir o receptor, abra o detalhe com `webhooks:write`, selecione **Reativar endpoint** e confira o estado após o redirecionamento (ADR-013).

Abra o identificador para consultar `/app/webhooks/{id}`. A página mostra até 25 entregas por vez em ordem decrescente de criação, com estado, tentativas, próxima tentativa em UTC e último resultado. Use **Próxima página** para avançar. Se o cursor for inválido, recomece pelo link na tela. Endpoints ausentes e de outro tenant recebem o mesmo 404. Em caso de indisponibilidade, informe a referência ao suporte.

## Sessão e limites de acesso

A matriz de papéis (Viewer, Operator, Admin) e o mapeamento para escopos **aguardam revisão humana** (autorização, AGENTS.md).
Proposta para revisão humana de autorização. Contrato inicial do app, sem alteração da API v1. Ver specs 003 e 006, ADRs 006, 011 e 012 e seção 2 do conselho.

O autenticador local prova apenas a origem local da requisição. Qualquer processo com acesso ao loopback pode usá-lo. Usar somente em máquina isolada, sem proxy, com PostgreSQL de desenvolvimento já migrado. Habilitar explicitamente com `App__LocalDev=true` e `Development`. O Host semeia um tenant sintético e um Viewer sem reativar cadastros. Fora de Development, a opção impede a inicialização.

Em HTTPS local, GET em `/app/login` com `Accept: text/html` fornece a página explicativa. Para clientes de teste, use `Accept: text/plain` para obter o token antiforgery como texto. Mantenha os cookies e envie esse texto em `X-CSRF-TOKEN` no POST sem corpo para o mesmo caminho. Para sair, repita GET e POST em `/app/logout` com a sessão ativa. Os POSTs válidos sem corpo retornam 204. O cookie de sessão dura até 15 minutos, sem renovação automática. As chaves efêmeras existentes invalidam sessões ao reiniciar. Logout remove o cookie do navegador. Uma cópia anterior pode valer até expirar se o vínculo continuar ativo.

A política `AppUser` usa somente o cookie. Em cada requisição protegida, o par exato de emissor e sujeito resolve usuário e tenant ativos no banco. A sessão fica vinculada aos IDs originais. O Host recompõe `tenant_id`, identificador de usuário e claims `scope`. A API continua exigindo Bearer. Sem sessão válida, inclusive em caso de suspensão, o app responde 401. Com login local ativo, GETs HTTPS protegidos em `/app` que aceitam explicitamente HTML redirecionam para `/app/login` sem aproveitar URLs de retorno. O 403 de serviço do ADR-011 permanece inalterado.

Viewer lê pagamentos e casos de conciliação. Operator também escreve pagamentos e pode importar extratos. Admin do lojista acumula essas permissões e lê e administra webhooks. Nenhum papel recebe `reconciliation:decide`. A [API de conciliação](../architecture/adr/021-reconciliation-persistence-api.md) exige credencial de serviço com escopo explícito. Somente Admin no tenant configurado da plataforma recebe os escopos de outbox. Nenhuma rota financeira ou de operações aceita esta sessão. OIDC, MFA e autorização de futuras operações exigem revisão própria.

A migration aditiva permite Down com tabela vazia. Após provisionamento, corrigir por nova migration para preservar vínculos.

## Limites e riscos conhecidos (revisão independente)

- **Admin da plataforma tem só `ops:*`**: no tenant da plataforma, o papel `Admin` recebe apenas os escopos de operação, nunca misturados com pagamentos ou webhooks (mesma regra das credenciais de serviço).
- **Diretório indisponível**: se o banco falhar durante a revalidação da sessão, o cookie é rejeitado (falha fechada, sem 500).
- **Não colocar o login local atrás de túnel ou proxy local**: a checagem usa o IP remoto de loopback e `Development`, mas o cabeçalho `Host` é controlado pelo cliente; um túnel que reescreva o `Host` para `localhost` entregaria o usuário sintético a terceiros.
- **Chaves do Data Protection** (cookie e antiforgery) não estão configuradas: com chaves efêmeras ou várias instâncias, as sessões quebram. Resolver antes de qualquer uso fora do modo local.
- **Um vínculo por usuário** (`(issuer, subject)` é chave primária); `user_id` não é único e não há índice por `tenant_id` (listar usuários de um tenant exigirá um).
- Os testes de `LocalAuthenticator` exercitam ambiente, HTTPS, host e IP remoto. `UserDirectoryTests` verifica a negação de vínculo desativado, tenant suspenso e papel inválido no PostgreSQL. O último caso usa uma tabela temporária na conexão de teste para simular um valor que a restrição da tabela real rejeita.
