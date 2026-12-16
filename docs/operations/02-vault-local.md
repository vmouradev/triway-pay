# Vault Transit local para webhooks

**Somente para desenvolvimento e testes.** O modo dev é inseguro, usa HTTP, inicia destravado e mantém os dados na memória. Ao reiniciar, perde todas as versões da KEK e os envelopes antigos no PostgreSQL ficam ilegíveis. Use apenas dados descartáveis. Nunca reutilize tokens ou endereços de outros ambientes.

O [Compose](../../docker-compose.vault.yml) publica apenas `127.0.0.1:8200`. O processo escuta em todas as interfaces internas do contêiner. Mantenha a rede isolada. O driver de logs está desativado porque o Vault dev pode imprimir credenciais na inicialização. Quem controla o Docker pode ler as variáveis do contêiner. Não publique a saída de inspeção de ambiente ou de `docker compose config`.

## Subir e provisionar

Na raiz, em uma sessão PowerShell nova com Docker local, gere um token descartável. O placeholder `VAULT_TOKEN` do Compose é obrigatório e não tem valor padrão.

```powershell
$env:VAULT_ADDR = "http://127.0.0.1:8200"
$env:VAULT_TOKEN = [guid]::NewGuid().ToString("N")
docker compose -f docker-compose.vault.yml up -d
docker compose -f docker-compose.vault.yml port vault 8200
(Invoke-RestMethod "$env:VAULT_ADDR/v1/sys/health" -TimeoutSec 5).version
```

Aguarde o health retornar `2.2.2` antes de continuar. Na mesma sessão, habilite o engine uma única vez por instância nova e crie a chave derivada com os dois POSTs abaixo.

```powershell
$headers = @{ "X-Vault-Token" = $env:VAULT_TOKEN }
$request = @{ Method="Post"; Headers=$headers; ContentType="application/json"; TimeoutSec=5 }
Invoke-RestMethod @request "$env:VAULT_ADDR/v1/sys/mounts/transit" -Body '{"type":"transit"}' | Out-Null
Invoke-RestMethod @request "$env:VAULT_ADDR/v1/transit/keys/webhooks" -Body '{"type":"aes256-gcm96","derived":true,"exportable":false,"allow_plaintext_backup":false}' | Out-Null
(Invoke-RestMethod "$env:VAULT_ADDR/v1/transit/keys/webhooks" -Headers $headers).data |
    Select-Object type,derived,exportable,allow_plaintext_backup
```

Confirme `aes256-gcm96`, `True`, `False`, `False` nessa ordem. Após habilitar o engine, o provisionamento também pode ser feito por `EnsureKeyAsync`. Ele cria a chave de forma idempotente e consulta os metadados para recusar configurações incompatíveis. Execute antes de usar a porta. O modo local usa o token root temporário para provisionar e testar. Após provisionar, [configure o Host local](01-executar-localmente.md) para usar essa chave nas entregas.

```csharp
var options = new VaultTransitOptions(
    Environment.GetEnvironmentVariable("VAULT_ADDR") ?? "",
    "webhooks",
    Environment.GetEnvironmentVariable("VAULT_TOKEN") ?? "",
    environmentName);
using var kek = new VaultTransitKeyEncryptionKey(options);
await kek.EnsureKeyAsync();
```

O chamador deve obter `environmentName` do ambiente de execução confiável. Só `Development` e `Testing` são aceitos. O adaptador exige HTTPS fora de loopback. O [Transit](https://developer.hashicorp.com/vault/api-docs/secret/transit) recebe a DEK e o contexto em base64. A KEK permanece no cofre. A rotação preserva a leitura dos envelopes anteriores enquanto suas versões estiverem disponíveis e autorizadas para decrypt.

Para testar, rode `dotnet test Triway.Pay.sln --filter FullyQualifiedName~Vault`. O teste de integração inicia seus próprios contêineres em portas aleatórias e exige Docker. Para encerrar a instância manual e descartar as variáveis, execute na mesma sessão e feche o terminal.

```powershell
docker compose -f docker-compose.vault.yml down
Remove-Variable headers,request
Remove-Item Env:VAULT_TOKEN,Env:VAULT_ADDR
```

## Versão e licença

Imagem oficial `hashicorp/vault:2.2.2`, [versão estável consultada](https://releases.hashicorp.com/vault/) e confirmada com `docker pull` e `docker image inspect` em 2026-12-14. Digest observado (agora fixado no compose) `sha256:dfa48c2fa2b0099ccb47681ec5c4804bf5aec9d6879ecfee07ad4b92a5427ad6`.

O serviço local permite validar derivação, rotação e isolamento pela API real, sem SDK ou pacote NuGet novo. A [licença BUSL-1.1 do Vault](https://github.com/hashicorp/vault/blob/v2.2.2/LICENSE) parece permitir este uso interno e não competitivo (avaliação preliminar, não parecer jurídico), sujeito às condições da licença, incluindo restrições a ofertas concorrentes; a revisão de licenciamento pelo responsável continua pendente. [OpenBao](https://github.com/openbao/openbao) é uma alternativa com API compatível e licença MPL-2.0. A compatibilidade deste fluxo com OpenBao ainda precisa ser testada. A escolha de KMS, hospedagem, políticas de acesso, recuperação e revisão humana de chaves e licenciamento para produção seguem pendentes.
