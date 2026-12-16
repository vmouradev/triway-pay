# ADR-034 — Stack Docker de laboratório

**Status** — Aceita como referência do portfólio em 2026-12-17 (ADR-027). Decisão de um único mantenedor, redigida por agente, sem revisão independente de segurança ou de operações.

## Contexto

O laboratório e os testes de ponta a ponta precisam de toda a stack (PostgreSQL, Host e simulador de PSP) subindo do zero com um comando, sem depender do SDK na máquina nem de passos manuais. O ProductionGuard (ADR-032) impede o Host de iniciar fora de Development enquanto existirem componentes só de desenvolvimento, e hoje todos existem: não há adaptador de PSP, KMS, IdP nem anel de chaves reais. O ADR-024 exige que o simulador escute só em 127.0.0.1.

## Decisão

1. **Imagem de laboratório, não de produção.** O `docker-compose.lab.yml` define `ASPNETCORE_ENVIRONMENT=Development` para o Host, o único modo em que o ProductionGuard deixa subir. **A imagem não fixa o ambiente**: sem a variável o padrão do runtime é Production e o Host (e o simulador) se recusam a subir, o que foi verificado rodando a imagem sem variável (saída 1 com a mensagem do ProductionGuard). Isso não contorna a trava: quem levar a imagem para fora do compose não obtém um Host em modo de desenvolvimento. A imagem leva `LABEL` de laboratório. Nada aqui autoriza chamar a imagem de pronta para produção.
2. **Um Dockerfile, dois alvos** (`host` e `localpsp`). Compartilham o restore em camada própria (modo travado, `--locked-mode`, contra os `packages.lock.json`), o publish Release e a base de runtime. Dois arquivos duplicariam esse trecho. As bases são fixadas por tag e digest (sdk:11.0, aspnet:10.0, postgres:17), como no `docker-compose.vault.yml`.
3. **Endurecimento.** Usuário `1654` (o `app` da base, numérico), sistema de arquivos somente leitura com `tmpfs` em `/tmp` (`noexec,nosuid,nodev`, 64 MB), `pids_limit: 256`, `init: true`, `cap_drop: [ALL]`, `no-new-privileges`, limites de memória e CPU, `restart: "no"`, logs com tamanho máximo, sem símbolos de depuração (`DebugType=none`), `ENTRYPOINT` direto. O healthcheck usa `bash` e `/dev/tcp` (a imagem não tem curl e nenhum pacote é instalado) e exige 200 em `/health/ready`.
4. **Rede.** O Host publica só `127.0.0.1:5090` e o PostgreSQL só `127.0.0.1:55433` (o `triway-local` usa 55432). O Kestrel escuta `0.0.0.0:8080` dentro do contêiner. O LocalPsp usa `network_mode: "service:host"` e escuta apenas `127.0.0.1:5081` desse namespace: o Host o alcança e nada mais, nem a máquina anfitriã nem outros contêineres. Como a imagem base define `ASPNETCORE_HTTP_PORTS`, que o simulador recusa, o `ENTRYPOINT` dele usa `env -u` para removê-la.
5. **Migrações.** O Host nunca migra na partida; um serviço de tarefa única (`migrate`, a mesma imagem com o comando `migrate`) roda antes e o Host depende de seu término com sucesso.
6. **Segredos só em tempo de execução.** Senha do banco, Bearer do simulador e segredo de webhook são gerados por `scripts/lab-compose.ps1` em memória e passados por variável de ambiente; o compose os exige sem padrão. Ficam visíveis em `docker inspect` na máquina local, risco aceito para um laboratório descartável com dados sintéticos. `App__LocalDev=true` é necessário para o webhook do PSP local; o login local do app exige HTTPS e loopback, e a stack é só HTTP, então não é usável aqui (não verificado por tentativa de login).

## Limites

Defeitos achados na revisão de segurança e corrigidos: Development embutido na imagem (M1) e `.dockerignore` sem padrões recursivos para `.env`, certificados e `appsettings.*.local.json` (M2). Limites aceitos, de laboratório: todos os serviços estão na rede padrão, que tem saída para a internet; o simulador, dentro do namespace de rede do Host, alcança o Postgres (sem credencial) e a internet; Host e `migrate` conectam como superusuário `postgres`; recriar só o serviço `host` deixa o simulador com namespace de rede órfão, então suba sempre a stack inteira (o script faz isso); o Host em Development expõe superfície de desenvolvimento em `127.0.0.1:5090` a qualquer usuário local da máquina; o SDK da cadeia de build é o 11.0 (`global.json`) com destino `net10.0`, e os digests das três bases foram obtidos no dia do download, não verificados por assinatura.

Sem TLS, sem proxy, sem imagem do app Blazor separada, sem multiarquitetura, sem verificação de vulnerabilidades da imagem, sem assinatura nem publicação em registro. Banco e chaves são descartáveis (anel de proteção de dados e KEK efêmeros: reiniciar o Host invalida sessões e segredos de webhook). Não é base para implantação. A integração com o laboratório de cenários (ADR-033) fica como item documentado enquanto ele não estiver na `main`.

## Consequências

Subir e derrubar a stack é reproduzível e isolado do `triway-local`. Quem trocar o Host para produção precisa de um Dockerfile e de uma composição próprios, depois de substituir os componentes da tabela do ADR-032.
