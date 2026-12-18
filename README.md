<p align="center">
  <img src="src/Triway.Pay.App/Assets/triway-pay-logo.png" alt="Triway Pay" width="360">
</p>

<p align="center">
  <strong>Gateway de pagamentos API-first em .NET 10</strong><br>
  Pagamentos Pix simulados, razão contábil de partidas dobradas, conciliação, webhooks assinados e auditoria verificável.
</p>

<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="C#" src="https://img.shields.io/badge/C%23-14-7C3AED">
  <img alt="PostgreSQL 17" src="https://img.shields.io/badge/PostgreSQL-17-336791">
  <img alt="Blazor SSR" src="https://img.shields.io/badge/Blazor-SSR-512BD4">
  <img alt="Licença MIT" src="https://img.shields.io/badge/licen%C3%A7a-MIT-green">
</p>

---

> **Aviso de veracidade.** O Triway Pay não processa dinheiro real, não está integrado a nenhum PSP real, não foi auditado nem certificado (PCI DSS, LGPD ou outro) e não está em produção. O único provedor de pagamento é um **simulador local** (`tools/Triway.Pay.LocalPsp`). O plano de contas e a política de estorno não foram validados por contador. As decisões de escopo estão no [ADR-027](docs/architecture/adr/027-portfolio-scope-decisions.md).

## Sumário

- [O que é](#o-que-é)
- [O app do lojista](#o-app-do-lojista)
- [Checkout Pix](#checkout-pix)
- [Arquitetura](#arquitetura)
- [Fluxo de um pagamento](#fluxo-de-um-pagamento)
- [Tecnologias e por que cada uma está aqui](#tecnologias-e-por-que-cada-uma-está-aqui)
- [Garantias de engenharia](#garantias-de-engenharia)
- [Testes e qualidade](#testes-e-qualidade)
- [Como executar](#como-executar)
- [Resiliência e escala: o que foi medido](#resiliência-e-escala-o-que-foi-medido)
- [Do simulado para o real](#do-simulado-para-o-real)
- [O que não existe](#o-que-não-existe)
- [Documentação](#documentação)

## O que é

Um gateway de pagamentos construído como **monólito modular** com **portas e adaptadores**: cada módulo tem domínio próprio, sem dependência de framework, e conversa com o mundo externo (banco, PSP, cofre de chaves, IA) por interfaces trocáveis.

| Módulo | O que faz |
|---|---|
| **Payments** | Pagamentos Pix simulados, estorno total e parcial, idempotência persistente, outbox transacional e fila durável de entrada (journal) |
| **Connect** | Porta `IPaymentProvider`, adaptador Fake, adaptador HTTP de modelo para um PSP real (com testes de contrato e proteção contra SSRF) e webhook de entrada assinado |
| **Ledger** | Razão de partidas dobradas em unidades mínimas, lançamentos de captura e de estorno, consulta pela API |
| **Reconciliation** | Importação de extrato, casamento, revisão de divergências e exportação CSV |
| **Webhooks** | Entrega assinada ao lojista, com retentativas, segredos cifrados e desativação automática de endpoint |
| **Audit** | Log verificável com árvore de Merkle, checkpoints assinados e verificador offline |
| **Identity** | Credenciais de API com escopos, usuários do app e rotação de credencial com período de transição |
| **Risk, Context Compiler, AI, VAEP** | Núcleos de domínio e contratos; a IA só lê e nunca escreve em dados financeiros |
| **App** | Interface do lojista em Blazor com renderização no servidor |

## O app do lojista

Interface de consulta para o lojista: visão geral, pagamentos, lançamentos contábeis, conciliação, webhooks e documentação da API. Tudo é renderizado no servidor, **sem nenhuma linha de JavaScript**, sob uma política de segurança de conteúdo restrita.

<p align="center">
  <img src="docs/images/app-visao-geral.png" alt="Visão geral: total capturado, pagamentos que requerem atenção, recusados e distribuição por estado" width="900">
</p>

<table>
  <tr>
    <td width="50%"><img src="docs/images/app-pagamentos.png" alt="Lista de pagamentos com filtro por estado"></td>
    <td width="50%"><img src="docs/images/app-detalhe-pagamento.png" alt="Detalhe de um pagamento"></td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/app-login.png" alt="Tela de acesso local"></td>
    <td width="50%" align="center"><img src="docs/images/app-celular.png" alt="Lista de pagamentos no celular" width="220"></td>
  </tr>
</table>

<sub>Capturas do ambiente local, com dados sintéticos.</sub>

## Checkout Pix

Com o [checkout hospedado](docs/operations/11-checkout.md) habilitado, a criação de pagamento retorna `checkoutUrl`. O cliente abre o link sem login, vê o valor e acompanha o pagamento sem JavaScript. O QR do simulador usa dados sintéticos, e o Pix copia e cola só é simulado em Development (`Checkout:PixPayload=Simulated`); com `Reference`, o código vem do PSP. O link inválido, expirado ou de pagamento inexistente responde 404 com uma página própria e idêntica em todos os casos. Se o pagamento foi recusado na fila, a página informa que nenhum valor foi cobrado.

<p align="center">
  <img src="docs/images/checkout-aguardando-390x844.png" alt="Checkout Pix local aguardando pagamento" width="260">
  <img src="docs/images/checkout-confirmado-390x844.png" alt="Confirmação e comprovante do pagamento" width="260">
  <img src="docs/images/checkout-link-indisponivel-500x900.png" alt="Página de link indisponível" width="260">
</p>

## Arquitetura

```mermaid
flowchart LR
    subgraph Clientes
        L[Lojista via API]
        U[Lojista no app]
    end

    subgraph Host["Triway.Pay.Host (um processo)"]
        API["API REST /v1<br/>escopos, idempotência, limite de taxa"]
        APP["App Blazor SSR<br/>sem JavaScript"]
        subgraph Modulos["Módulos"]
            PAY[Payments]
            LED[Ledger]
            REC[Reconciliation]
            WH[Webhooks]
            AUD[Audit]
            IDN[Identity]
            CON[Connect]
        end
        BG["Serviços em segundo plano<br/>outbox, webhooks, estornos"]
    end

    DB[(PostgreSQL 17)]
    PSP[PSP simulado local]
    VAULT[Vault Transit]
    LOJ[Endpoint do lojista]

    L --> API
    U --> APP
    API --> PAY & LED & REC & IDN
    APP --> PAY & LED & REC & WH
    PAY --> CON --> PSP
    PSP -- webhook assinado --> API
    Modulos --> DB
    BG --> DB
    BG -- webhook assinado --> LOJ
    WH --> VAULT
```

- **Monólito modular** ([ADR-001](docs/architecture/adr/001-modular-monolith.md)): um único deploy, com as fronteiras entre módulos verificadas por testes de arquitetura.
- **Portas e adaptadores** ([ADR-006](docs/architecture/adr/006-ports-and-adapters.md)): trocar PostgreSQL, PSP ou cofre de chaves é escrever outro adaptador, sem tocar no domínio.
- **Clean Architecture**: endpoints finos chamam casos de uso; as regras de negócio ficam no domínio.

## Fluxo de um pagamento

```mermaid
sequenceDiagram
    autonumber
    participant L as Lojista
    participant API as API /v1
    participant DB as PostgreSQL
    participant R as Relay da outbox
    participant PSP as PSP simulado
    participant W as Entrega de webhooks

    L->>API: POST /v1/payments + Idempotency-Key
    API->>DB: pagamento + chave de idempotência + evento na outbox (mesma transação)
    API-->>L: 202 Accepted
    R->>DB: lê eventos pendentes (FOR UPDATE SKIP LOCKED)
    R->>PSP: solicita o pagamento
    PSP-->>API: webhook com X-Local-Signature
    API->>DB: captura + lançamento no razão + eventos (mesma transação)
    W->>DB: lê entregas pendentes
    W->>L: POST assinado (Triway-Signature, Triway-Event-Id)
```

Repetir a requisição com a mesma `Idempotency-Key` devolve o mesmo resultado, sem criar um segundo pagamento. Um resultado incerto do PSP **nunca** dispara uma nova tentativa automática em outro provedor.

## Tecnologias e por que cada uma está aqui

### Núcleo

| Tecnologia | Onde | Por quê |
|---|---|---|
| **.NET 10 / C#** | Todo o núcleo | Tipagem forte, desempenho e uma biblioteca padrão completa: criptografia, limite de taxa, health checks e proteção de dados vêm do próprio framework, sem pacotes extras |
| **ASP.NET Core Minimal APIs** | `Triway.Pay.Api` | Endpoints finos que delegam a casos de uso; contrato publicado em [OpenAPI](docs/api/openapi.json) |
| **Blazor SSR (renderização estática no servidor)** | `Triway.Pay.App` | Interface sem JavaScript: a CSP do app é `script-src 'none'` e o HTML sai pronto do servidor |
| **PostgreSQL 17** | Persistência | Transações ACID para dinheiro, `FOR UPDATE SKIP LOCKED` para filas no próprio banco e consistência forte no razão ([ADR-022](docs/architecture/adr/022-primary-database.md)) |
| **Entity Framework Core 10 + Npgsql** | `Payments.Persistence` | Mapeamento e migrações versionadas, com controle de concorrência otimista por token |

O código de produção depende de **apenas dois pacotes externos**: o EF Core e o driver Npgsql. Todo o resto vem do .NET.

### Segurança e criptografia

Só primitivas da biblioteca padrão do .NET, sem nenhum algoritmo próprio.

| Primitiva | Uso |
|---|---|
| **HMAC-SHA-256** | Assinatura dos webhooks enviados ao lojista (sobre `chave.evento.carimbo-de-tempo.corpo`), verificação do webhook de entrada do PSP e cursores de paginação à prova de adulteração |
| **AES-GCM** | Cifragem envelopada dos segredos de webhook: cada segredo tem a própria chave de dados, cifrada por uma chave mestra |
| **HashiCorp Vault Transit** | Chave mestra fora do banco, por meio de um adaptador HTTP ([ADR-010](docs/architecture/adr/010-webhook-secrets.md)) |
| **SHA-256 + árvore de Merkle** | Log de auditoria verificável: qualquer alteração em um evento quebra a prova de inclusão ([ADR-003](docs/architecture/adr/003-verifiable-audit.md)) |
| **ECDSA P-256** | Assinatura dos checkpoints do log de auditoria (chave local de desenvolvimento) |
| **ASP.NET Core Data Protection** | Cookie de sessão do app (`__Host-`, `HttpOnly`, `Secure`, `SameSite=Strict`) e proteção antiforgery |
| **Rate limiting (token bucket)** | Limite de taxa geral da API, com resposta 429 ([ADR-028](docs/architecture/adr/028-general-rate-limit.md)) |

Os tokens de API são guardados apenas como hash SHA-256. O tenant vem sempre da identidade autenticada, nunca do corpo ou de um cabeçalho enviado pelo cliente.

### Operação local

| Tecnologia | Uso |
|---|---|
| **Docker / Docker Compose** | Stack de laboratório com PostgreSQL, Host e PSP simulado: usuário não root, sistema de arquivos somente leitura, sem capabilities e portas só em loopback ([ADR-034](docs/architecture/adr/034-stack-docker-laboratorio.md)) |
| **PSP simulado** | `tools/Triway.Pay.LocalPsp`: simula pagamentos aceitos, recusados ou pendentes e envia webhooks assinados ([ADR-024](docs/architecture/adr/024-local-psp-simulator.md)) |
| **Laboratório de cenários** | `tools/Triway.Pay.Lab`: um lojista simulado roda cenários de ponta a ponta e confere invariantes no banco ([ADR-033](docs/architecture/adr/033-local-simulation-lab.md)) |
| **Verificador de auditoria offline** | `tools/Triway.Pay.AuditVerify`: confere provas de inclusão e assinaturas sem acesso ao sistema |
| **Health checks** | `/health/live` e `/health/ready`, cabeçalhos de proxy confiável e uma trava que impede subir em produção sem configuração segura ([ADR-032](docs/architecture/adr/032-host-operability.md)) |

## Garantias de engenharia

- **Dinheiro em inteiros.** Valores em unidades mínimas (`long`) com moeda explícita, nunca `float` ou `double`.
- **Partidas dobradas.** Todo lançamento é balanceado, e correções são lançamentos compensatórios, nunca edição.
- **Idempotência persistente.** A chave e o resultado ficam no banco, na mesma transação da escrita.
- **Outbox transacional.** Estado e evento são gravados juntos e os consumidores toleram duplicação. Não há promessa de *exactly-once* distribuído.
- **Isolamento por tenant.** Testado nas consultas da API e nas páginas do app.
- **Sem dados de cartão.** Nenhum PAN ou CVV é armazenado.
- **IA sem escrita.** O módulo de IA não acessa o banco financeiro nem credenciais, e não grava nada ([ADR-004](docs/architecture/adr/004-ai-boundary.md)).

## Testes e qualidade

**19 projetos de teste** com xUnit, **1.751 testes** na última execução completa (sem o ambiente Kafka; os testes contra um Redpanda real ficam pulados sem `TRIWAY_TEST_KAFKA_BOOTSTRAP`):

- **Unitários**: um por módulo de domínio, além do laboratório.
- **Contrato**: a API é conferida contra o [OpenAPI](docs/api/openapi.json) publicado, e o adaptador HTTP de PSP tem um kit de contrato reutilizável.
- **Arquitetura**: as fronteiras entre módulos e entre camadas, e a regra de que tecnologia (Kafka, NATS) só entra por adaptadores referenciados pelo Host, são verificadas automaticamente.
- **Integração e ponta a ponta**: PostgreSQL real em contêiner com **Testcontainers**, cobrindo também o app, o checkout, os cabeçalhos de segurança, o isolamento por tenant e as migrações (inclusive o script idempotente).

Não há pipeline de CI no repositório (foi removido no [PR #20](https://github.com/vmouradev/triway-pay/pull/20)): a verificação é local, com `dotnet test`. A compilação tem `NuGetAudit` ligado, com falha em vulnerabilidade de dependência (`NU1900`, `NU1905`), e as dependências ficam travadas por arquivos de lock.

## Como executar

Pré-requisitos: **.NET SDK** (versão em `global.json`) e **Docker**.

```bash
# Toda a suíte (o Docker precisa estar rodando para os testes de integração)
DOTNET_PROCESSOR_COUNT=2 dotnet test Triway.Pay.sln -m:1
```

```powershell
# Stack completa em contêineres: PostgreSQL, Host e PSP simulado
pwsh scripts/lab-compose.ps1

# Cenários de ponta a ponta com o lojista simulado
pwsh scripts/lab.ps1
```

Passo a passo: [executar localmente](docs/operations/01-executar-localmente.md), [app local](docs/operations/04-app-local.md), [stack Docker](docs/operations/07-stack-docker-local.md) e [laboratório](docs/operations/06-laboratorio-local.md). A stack de laboratório roda em Development de propósito, e o Host se recusa a iniciar em Production sem configuração segura.

## Resiliência e escala: o que foi medido

Medições em uma máquina de 4 núcleos (Host com 1,5 CPU, gerador de carga na mesma máquina, durabilidade do banco ligada). Detalhes, fontes e limites em [docs/operations/07-escala-100k.md](docs/operations/07-escala-100k.md).

| Capacidade | Como é atendida | Evidência |
| --- | --- | --- |
| Fila durável | Porta `IPaymentIngestJournal` com adaptadores Redpanda/Kafka e NATS; o 202 só sai depois do ack durável | 25,7 a 30,7 mil mensagens/s duráveis no journal; 1,7 a 2,8 mil criações/s por HTTP |
| Criação de pagamento nunca recusada por sobrecarga | O controle de admissão vale só para consultas (GET); a criação vai para a fila. Recusa por regra de negócio (limite da política) é outra coisa e responde 422, antes de enfileirar | testes de ponta a ponta com sobrecarga e recuperação |
| Pagamento enfileirado e depois recusado | O drenador registra a rejeição; `GET /v1/payments/{id}` responde 410 sem pedir nova tentativa e o checkout mostra a falha final | testes de integração e do checkout |
| Mensagem inválida | Mensagem malformada vai para a fila de mortos (DLQ) e o offset avança; falha permanente é tentada de novo e rejeitada depois de 5 entregas | teste contra um Redpanda real |
| Tentativas presas | A recuperação gira por `updated_at`, isola falha por item e permite expirar ou cancelar quando o PSP informa | testes de persistência e do processador |
| Migrações sem bloquear escrita | Índice criado com `CREATE INDEX CONCURRENTLY` antes do EF, com `lock_timeout` na migração | [doc 13](docs/operations/13-migracoes-online.md): 5 milhões de linhas, uma execução cada, nesta máquina |
| Resiliência | Falha do Postgres, do worker, do host e do Redpanda durante a carga | nenhum pagamento aceito perdido, nenhum duplicado, ledger zerado, auditoria contígua |
| Arquitetura hexagonal | Domínio e aplicação sem dependência de tecnologia; adaptadores só no Host | testes de arquitetura reprovam dependência indevida |
| DDD / clean architecture | Agregados, objetos de valor, camadas SharedKernel, Módulos, Persistência, Api, Host | testes de arquitetura de camadas |
| Escala | Papéis `api`, `worker` e `all`; drenadores paralelos; caches de leitura e de credencial opcionais | GET: de ~1,9 mil para ~4,3 mil respostas OK/s com cache de 5 s |

Não afirmamos 100 mil requisições por segundo: o documento de escala lista o que falta (partições e réplicas, shards por tenant, vários nós) e o que só pode ser provado em cluster. Os tópicos Kafka nascem com `ReplicationFactor=1` por padrão, o que significa que perder o broker perde pagamentos já aceitos; para qualquer ambiente fora de teste use 3 ([Redpanda R3](docs/operations/09-redpanda-r3.md)).

## Do simulado para o real

Tudo que toca o mundo externo roda simulado por padrão, com troca por configuração ou por um adaptador: PSP, Pix copia e cola, chave de auditoria, KEK, login. Fora de Development o Host **se recusa a iniciar** enquanto houver componente só de desenvolvimento ativo ([ADR-032](docs/architecture/adr/032-host-operability.md)). A matriz completa, com o que falta implementar (autenticação de usuário com OIDC e MFA, chave de auditoria em KMS ou HSM, mapeamento do PSP real), está em [Do simulado para o real](docs/operations/12-simulado-para-real.md).

## O que não existe

PSP real, pagamento com cartão, checkout hospedado de produção, cobrança e planos comerciais, KMS de produção, OIDC/MFA, limite de taxa distribuído, Saga de estorno e chargeback, vários nós ou regiões e revisão de segurança externa. A observabilidade emite métricas e traces OpenTelemetry, mas não inclui coletor, Prometheus ou Grafana. Esses pontos estão documentados como fora de escopo, não como prontos.

## Documentação

- [Visão geral da documentação](docs/README.md): visão, PRD, arquitetura, segurança, specs e backlog
- [Desenho do sistema](docs/architecture/01-system-design.md), [domínio](docs/architecture/02-domain.md), [dados](docs/architecture/03-data.md), [API](docs/architecture/04-api.md) e [eventos](docs/architecture/05-events.md)
- [36 ADRs](docs/architecture/adr/README.md), cada decisão técnica com o seu motivo
- [Do simulado para o real](docs/operations/12-simulado-para-real.md): o que roda simulado por padrão, como trocar cada peça e o que a proteção de produção bloqueia
- [Escala](docs/operations/07-escala-100k.md), [observabilidade](docs/operations/08-observabilidade.md) e [Redpanda R3](docs/operations/09-redpanda-r3.md): o que foi medido, como e quais os limites
- [Integrar um PSP](docs/operations/10-integrando-um-psp.md) e [checkout hospedado](docs/operations/11-checkout.md)
- [Migrações sem bloquear escritas](docs/operations/13-migracoes-online.md): índices criados de forma concorrente e o que fazer ao aplicar o script idempotente
- [Contrato OpenAPI](docs/api/openapi.json)
- [Regras de engenharia](AGENTS.md) e [constituição do projeto](.specify/memory/constitution.md)
- [Changelog](CHANGELOG.md) e [guia de contribuição](CONTRIBUTING.md)

## Licença

[MIT](LICENSE). A licença não é garantia de adequação para produção: leia o aviso de veracidade no início deste arquivo.
