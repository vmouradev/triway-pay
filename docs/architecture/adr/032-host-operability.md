# ADR-032 — Operabilidade do Host

**Status** — Aceita como referência do portfólio em 2026-12-17 (ADR-027). Decisão de um único mantenedor, redigida por agente, sem revisão independente de operações ou segurança.

## Contexto

Quem quiser levar o Host além do portfólio precisa de sondas de saúde confiáveis, de uma forma segura de ficar atrás de um proxy, de cabeçalhos de segurança nas respostas da API, de um encerramento que não corte trabalho em andamento e, sobretudo, de uma garantia de que nenhum componente só de desenvolvimento chegue a um ambiente que não seja Development. Este ADR não afirma que o projeto está pronto para produção: não há PSP real, KMS, IdP nem teste de carga (ADR-027).

## Decisão

1. **Saúde.** O health checks embutido do ASP.NET Core (já faz parte do framework compartilhado, sem pacote novo). `GET /health/live` não depende de nada e devolve 200. `GET /health/ready` verifica, com limite de 2 segundos, a conexão com o PostgreSQL e a ausência de migrações pendentes; qualquer falha devolve 503 com corpo vazio, sem motivo, versão, stack ou connection string. Ambas são anônimas, terminam no roteamento (`ShortCircuit`), logo ficam fora das cotas do ADR-028 e nunca consultam credenciais. Não constam do `openapi.json`, que descreve só a API de negócio (todas as operações exigem 429 e `x-required-scope`). O resultado de `/health/ready`, inclusive o negativo, é guardado por `Hosting:ReadinessCacheSeconds` (0 a 30, padrão 3, 0 desliga) e uma única verificação roda por vez: a sonda é anônima e sem cota, e sem isso cada chamada abriria uma conexão no pool do tráfego de negócio. O cabeçalho `Server` do Kestrel foi desligado.
2. **Proxy confiável.** `Hosting:TrustedProxies` (lista de IPs ou CIDRs, indexada ou separada por vírgulas) e `Hosting:ForwardLimit` (1 a 5, padrão 1). Vazio, o padrão, ignora `X-Forwarded-*`. Preenchido, aplica `X-Forwarded-For` e `X-Forwarded-Proto` somente de conexões vindas dos proxies listados (a lista substitui a confiança padrão em loopback), antes de qualquer outro middleware, de modo que a partição por IP do ADR-028 usa o cliente real. Valor inválido interrompe a inicialização e a mensagem cita só a chave. Redes `/0` são sempre recusadas; IPv4 menor que `/8` e IPv6 menor que `/32` só com `Hosting:AllowWideTrustedProxies=true` (padrão false), que é inseguro: entrega o IP de partição do rate limit a quem controla o cabeçalho. `ForwardLimit` maior que 1 só se usa com a cadeia de proxies fixa e conhecida, e todos os saltos devem estar listados.
3. **Cabeçalhos de segurança.** Fora de `/app`, o Host serve só JSON: `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer` e `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'`, inclusive em 401, 404 e 429. O app mantém a CSP própria e o `Cache-Control: no-store` já existentes; a CSP do app passou a admitir `img-src 'self'`, só para os dois PNG da marca servidos, sem autenticação (a tela de login os usa), por `/app/assets/{nome}` a partir de uma lista fixa embutida no assembly. Imagem de outra origem e `data:` continuam bloqueados. HSTS só fora de Development e com `Hosting:RequireHttps=true` (padrão false: o TLS termina no proxy, que deve emitir o HSTS). Usa o padrão do framework (30 dias, sem subdomínios).
4. **Trava de produção.** Fora de Development, o Host recusa iniciar enquanto qualquer componente da tabela abaixo estiver ativo, listando nome, chave de configuração e como substituí-lo, sem valores de configuração. Duas entradas valem em qualquer configuração (contas de PSP de desenvolvimento e proteção de dados efêmera); as demais dependem da configuração. A KEK de desenvolvimento conta como ativa sempre que `Webhooks:Vault:Address` e `Webhooks:Vault:KeyName` não estiverem as duas definidas. Hoje isso significa que nenhum ambiente fora de Development sobe: não existem adaptadores reais. O host legado `src/PaymentGateway.Api` não tem essa guarda: é código legado não implantável, fora de `Triway.Pay.sln`, sem Dockerfile e sem referência no CI (verificado por busca), e não foi alterado. Em Development nada muda.
5. **Encerramento.** `Hosting:ShutdownSeconds` (5 a 120, padrão 30) define o `HostOptions.ShutdownTimeout`; com valores altos (120, por exemplo) o orquestrador precisa de `terminationGracePeriod` maior, senão o processo leva SIGKILL antes de terminar. Os serviços de segundo plano (relay do outbox, estornos, entregas de webhook, despacho local) já honram o `CancellationToken`, com teste. Um ciclo em andamento termina ou é cancelado; o outbox tolera repetição (at-least-once).

### Componentes só de desenvolvimento

| Componente | Chave | O que a produção precisa (não existe neste repositório) |
| --- | --- | --- |
| Contas de PSP de desenvolvimento | `Psp:Mode`, `Psp:Provider` | Adaptador `IPaymentProvider` e `IPaymentAccountResolver` do PSP contratado, homologado |
| PSP Fake | `Psp:Mode=Fake` | O mesmo adaptador real |
| PSP local | `Psp:Provider=LocalPsp`, `Webhook:Secret` | Adaptador e webhook do PSP real (ADR-024 e 025) |
| Chave de auditoria de desenvolvimento | `Psp:Mode=Fake` | `IAuditCommitmentKey` apoiado em KMS ou HSM |
| KEK de desenvolvimento | ausência de `Webhooks:Vault:*` | Vault Transit ou outro KMS gerenciado |
| Login local | `App:LocalDev` | IdP (OIDC) com MFA |
| Tenant e usuário de desenvolvimento | `App:LocalDev` | Provisionamento real de tenants e usuários |
| Proteção de dados efêmera | sempre | Anel de chaves persistente e protegido, compartilhado entre instâncias |

## Consequências e limites

- A trava decorre de configuração e do que o Host registra: um novo componente de desenvolvimento precisa entrar em `ProductionGuard` (teste de inventário).
- A sonda `/health/ready` reflete banco e migrações, não o PSP nem o cofre. Restrinja-a à rede interna na borda (ADR-028).
- Não há métricas, tracing, nem teste de carga. Sem eles nada aqui autoriza uso real.
- `Hosting:TrustedProxies` deve listar os endereços reais do proxy; listar uma rede ampla devolve ao atacante o controle da partição por IP.
