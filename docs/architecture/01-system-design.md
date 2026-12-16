# System Design — arquitetura evolutiva

## Contexto e fronteiras

Triway Pay é software de orquestração. Lojista integra API, cliente final utiliza checkout hospedado do PSP, PSP executa autorização/captura/liquidação, plataforma registra o estado conhecido e concilia. Ledger representa fatos e obrigações observados, não saldo custodiado. O provedor é fonte externa a reconciliar, não uma garantia de que todos os seus eventos são verdadeiros.

```mermaid
flowchart TD
    ERP[ERP / loja] --> API[ASP.NET Core API]
    PORTAL[Portal Blazor] --> API
    API --> CORE[Payment / Ledger / Identity]
    CORE --> DB[(PostgreSQL + Outbox)]
    DB --> RELAY[Outbox relay]
    RELAY --> MQ[RabbitMQ]
    MQ --> WORK[Payment worker]
    WORK --> PSP[PSP fake / contratado]
    PSP --> HOOK[Webhook ingress]
    HOOK --> CORE
    MQ --> WH[Webhook worker]
    WH --> ERP
    MQ --> AUD[CryptoLedger worker]
    AUD --> WIT[Checkpoint independente]
    API --> READ[Read-only APIs]
    READ --> AI[Python / ContextCompiler]
    AI --> MODEL[LLM autorizado]
    CORE --> OBS[OpenTelemetry]
    WORK --> OBS
```

## Componentes

| Componente | Responsabilidade | Dados de propriedade |
|---|---|---|
| API | Autenticação, autorização, validação, contratos | Nenhum estado próprio |
| Payment | Ciclo de vida da ordem e tentativa | payments, attempts, refunds |
| Ledger | Lançamentos contábeis, invariantes | journals, entries |
| Identity/Tenant | Mapeamento de identidade, escopos, configuração | tenants, memberships, api_clients |
| Connect | Adaptadores e credenciais por referência | provider_accounts |
| Reconciliation | Match, divergências, ajustes autorizados | statements, matches, cases |
| Audit/Trust | Evidências, checkpoints e verificador | audit_events, commitments |
| Risk | Regras e scores consultivos | risk_assessments |
| AI | Recuperação e respostas com evidências | corpus versionado, avaliações |

## Decisões iniciais

Monólito modular .NET 10, EF Core, PostgreSQL; workers separados quando útil. RabbitMQ para trabalho assíncrono; Redis opcional para rate limits/cache, nunca única fonte de idempotência. Blazor para administração; React/TypeScript apenas se checkout demonstrativo ou SDK justificar. Python isolado para IA. Docker Compose local; cloud após validação. Usar interfaces específicas de casos de uso, sem compartilhamento indiscriminado de entidades ou acesso cruzado a tabelas.

A confirmação do estado de pagamento, journal associado e outbox correspondente devem ser atômicos no banco local enquanto coexistirem no monólito. Comunicação com PSP jamais participa da transação do banco. Se Ledger virar serviço, definir estados de contabilização pendente, reconciliação e garantias antes de extrair. Integrações externas são at-least-once; consumidores deduplicam.

## Estrutura candidata (adaptar ao inventário)

```
src/Triway.Pay.Api/
src/Triway.Pay.Modules/{Payments,Ledger,Identity,Connect,Reconciliation,Audit,Risk}/
workers/{Payment,Outbox,Webhook,Audit}/
apps/{merchant-portal,checkout-demo}/
intelligence/{context-compiler,copilot,evaluations}/
integrations/{psp-fake,sdk-typescript,legacy-erp}/
infrastructure/{compose,observability,cloud}/
tests/{unit,integration,contract,architecture,e2e,resilience,performance,security}/
```

Não criar projetos/pastas vazios para simular progresso. Definir interfaces de integração e dependências por ADR. Validar disponibilidade/licenças de bibliotecas no momento da instalação.
