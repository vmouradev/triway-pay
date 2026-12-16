# Triway Pay

Gateway de pagamentos API-first em .NET 10, desenvolvido como **projeto de portfólio**.

> **Aviso de veracidade.** Este projeto não processa dinheiro real, não está integrado a nenhum PSP real, não foi auditado nem certificado (PCI DSS, LGPD ou outro) e não está em produção. O único provedor de pagamento é um **simulador local** (`tools/Triway.Pay.LocalPsp`). O plano contábil e a política de estorno não foram validados por contador. As decisões de projeto estão em [ADR-027](docs/architecture/adr/027-portfolio-scope-decisions.md).

## O que existe hoje

Monólito modular (ADR-001) com portas e adaptadores (ADR-006), PostgreSQL 17 e testes automatizados em 16 projetos (unitários, contrato, arquitetura e integração com Testcontainers).

| Módulo | Estado |
|---|---|
| Payments | Pagamentos Pix simulados, estorno total e parcial, idempotência persistente, outbox |
| Connect | Porta `IPaymentProvider`, adaptador Fake e adaptador HTTP para o simulador local, incluindo webhook de entrada assinado (HMAC) |
| Ledger | Razão de partidas dobradas em unidades mínimas, lançamentos de captura e de estorno, leitura por API |
| Reconciliation | Importação, casamento e revisão de divergências, exportação CSV |
| Webhooks | Entrega assinada ao lojista com retentativas, segredos cifrados (Vault Transit local) e desativação automática |
| Audit | Log verificável com árvore de Merkle, checkpoints assinados e verificador offline |
| Identity | Credenciais de API com escopos, usuários do app, rotação de credencial com período de transição e trilha de auditoria |
| Risk, Context Compiler, Ai, Vaep | Núcleos de domínio e contratos; a IA não escreve em dados financeiros |
| App | Interface do lojista em Blazor SSR (login local de desenvolvimento, pagamentos, razão, conciliação) |

## O que não existe

PSP real, pagamento com cartão (nenhum PAN é armazenado), checkout hospedado de produção, cobrança e planos comerciais, KMS de produção, OIDC/MFA, implantação e observabilidade de produção (sem RabbitMQ, Redis, Prometheus ou Grafana).

## Como executar localmente

Pré-requisitos: .NET 10 SDK e Docker. Passo a passo em [docs/operations/01-executar-localmente.md](docs/operations/01-executar-localmente.md) e [docs/operations/04-app-local.md](docs/operations/04-app-local.md).

Para subir toda a stack (PostgreSQL, Host e PSP local) em contêineres com um comando, use `scripts/lab-compose.ps1` ([guia](docs/operations/07-stack-docker-local.md)). É uma imagem de laboratório, não de produção: o Host roda em Development de propósito e recusa iniciar em Production (ADR-032, ADR-034).

```bash
DOTNET_PROCESSOR_COUNT=2 dotnet test Triway.Pay.sln -m:1
```

## Laboratório de simulação local

Ferramenta de desenvolvimento (`tools/Triway.Pay.Lab`) que roda cenários de ponta a ponta contra a API local como um lojista simulado e confere invariantes no banco (razão balanceado, outbox, estornos, auditoria).
Suba tudo e rode com `pwsh scripts/lab.ps1` (PSP local, Host em Development e o banco dedicado `triway_lab`; só em loopback, nunca contra ambiente real).
Veja [docs/operations/06-laboratorio-local.md](docs/operations/06-laboratorio-local.md) e o [ADR-033](docs/architecture/adr/033-local-simulation-lab.md), inclusive o que ele não prova.

## Documentação

[docs/README.md](docs/README.md): visão, PRD, arquitetura, segurança, ADRs, specs e backlog. O código segue [AGENTS.md](AGENTS.md) e a [constituição](.specify/memory/constitution.md). A referência da API está em [docs/api/openapi.json](docs/api/openapi.json).

## Licença

[MIT](LICENSE). Isto não é uma garantia de adequação para produção: leia o aviso de veracidade no início deste arquivo.
