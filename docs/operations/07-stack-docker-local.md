# Stack Docker local (laboratório)

> **Imagem de laboratório, não é imagem de produção.** O `docker-compose.lab.yml` define `ASPNETCORE_ENVIRONMENT=Development` para o Host porque é o único modo em que o ProductionGuard deixa subir; a imagem em si não fixa o ambiente, então sem a variável o padrão é Production e o Host se recusa a subir até existirem adaptadores reais ([ADR-032](../architecture/adr/032-host-operability.md), [ADR-034](../architecture/adr/034-stack-docker-laboratorio.md)). Somente dados sintéticos.

## Subir e derrubar

Pré-requisitos: Docker com Compose v2 e Windows PowerShell 5.1 ou superior. Na raiz do repositório:

```powershell
.\scripts\lab-compose.ps1                  # build, sobe, espera /health/ready e mostra o estado
.\scripts\lab-compose.ps1 -Down            # derruba contêineres e rede, mantém o volume do banco
.\scripts\lab-compose.ps1 -Down -Volumes   # derruba e apaga também o banco
```

O script gera a senha do PostgreSQL, o Bearer do simulador e o segredo de webhook em memória, só para o processo, e nunca os grava. Como a senha é nova a cada execução, uma subida exige volume vazio: se `triway-lab-stack_pgdata` existir, o script manda usar `-Down -Volumes` antes. Ele só mexe no projeto compose `triway-lab-stack`; o `triway-local` e outros contêineres não são tocados. Para `docker compose` manual, defina `LAB_PG_PASSWORD`, `LAB_PSP_TOKEN` e `LAB_WEBHOOK_SECRET` (mínimo 32 caracteres) no ambiente da sessão, com valores temporários, e use `-p triway-lab-stack -f docker-compose.lab.yml`.

## O que sobe

| Serviço | Porta na máquina | Observação |
| --- | --- | --- |
| `postgres` (17) | `127.0.0.1:55433` | volume nomeado `pgdata`; usuário `postgres`, banco `triway` |
| `migrate` | nenhuma | tarefa única: aplica as migrations e termina |
| `host` | `127.0.0.1:5090` | `/health/live`, `/health/ready` e a API; Kestrel escuta `0.0.0.0:8080` só dentro do contêiner |
| `localpsp` | nenhuma | divide o namespace de rede do Host e escuta `127.0.0.1:5081` desse namespace (ADR-024) |

O Host usa `Psp__Mode=Fake`, `Psp__Provider=LocalPsp` e `App__LocalDev=true` (necessário ao webhook do PSP local). O tenant sintético `5a143b44-6309-484b-b997-652e0d2665e1` é semeado na partida. Para criar pagamentos, emita uma credencial no banco como em [04-app-local](04-app-local.md), trocando `docker exec triway-local` por `docker exec triway-lab-stack-postgres-1`. Endurecimento: usuário `app`, rootfs somente leitura, `cap_drop: ALL`, `no-new-privileges`, limites de memória e CPU, `restart: "no"`, logs de até 2 x 5 MB.

## O que a stack não é

Não é produção nem base para implantação: sem TLS, proxy, KMS, IdP, anel de chaves persistente, varredura de vulnerabilidades da imagem, assinatura ou registro. A KEK e a proteção de dados são efêmeras (reiniciar o Host invalida sessões e segredos de webhook). A senha e os tokens ficam visíveis em `docker inspect` na máquina local. O login local do app exige HTTPS e origem em loopback; a stack é só HTTP e a porta publicada chega ao Host pelo gateway do Docker, então ele não é usável aqui (não verificado por tentativa de login); a API com Bearer funciona. O laboratório de cenários (ADR-033) ainda não está integrado: ao entrar na `main`, ele deve apontar para `127.0.0.1:5090`, sem subir Host e PSP nativos, e isso exigirá um parâmetro para aceitar URL e connection string já existentes.

## Problemas comuns

- **Volume já existe**: `.\scripts\lab-compose.ps1 -Down -Volumes` e suba de novo.
- **Porta 5090 ou 55433 ocupada**: outro processo a usa; encerre-o ou edite `ports` em `docker-compose.lab.yml`.
- **Host não fica pronto**: `docker compose -p triway-lab-stack -f docker-compose.lab.yml logs host migrate` (com as três variáveis `LAB_*` definidas). Mensagem do ProductionGuard indica `ASPNETCORE_ENVIRONMENT` diferente de Development.
- **Aviso `libgssapi_krb5.so.2` no log do Host**: o Npgsql tenta carregar a biblioteca de Kerberos (ausente na imagem) e segue sem ela; é inofensivo, a conexão usa senha.
- **Build sem rede**: o restore do NuGet precisa de acesso ao nuget.org; as imagens base já devem estar locais.
- **Finais de linha**: o `Dockerfile` precisa de LF (`.gitattributes` fixa `eol=lf`); o resto do repositório usa CRLF na árvore de trabalho do Windows (o índice do Git guarda LF).
