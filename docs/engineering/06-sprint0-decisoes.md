# Sprint 0 (B01) — Rascunho de Decisões, Runtime .NET e Revisão do Backlog

> **STATUS: PROPOSTA / RASCUNHO — NÃO RATIFICADO**
> Este documento é exclusivamente uma **PROPOSTA** elaborada para apoiar a tarefa **B01** da Sprint 0. Nenhuma cláusula da Constituição, ADR, licença, namespace, versão de runtime ou alteração de backlog foi ratificada por este arquivo. Toda ratificação depende de decisão explícita do mantenedor (**Victor Moura**).

**Referências consultadas:**
- Governança: `AGENTS.md`, `.specify/memory/constitution.md`
- Produto: `docs/product/02-prd.md`, `docs/product/03-releases.md`, `docs/product/05-decisoes-abertas.md`
- Arquitetura e ADRs: `docs/architecture/01-system-design.md`, `docs/architecture/03-data.md`, `docs/architecture/adr/README.md`, `ADR-001` a `ADR-005`
- Engenharia, Segurança e Operações: `docs/engineering/01-auditoria-inicial.md`, `docs/engineering/03-backlog.md`, `docs/security/03-appsec.md`, `docs/operations/01-infrastructure.md`, `docs/operations/02-sre.md`, `specs/README.md`

---

## 1. Decisões Abertas (D-01 a D-12) — Recomendações e Decisões Humanas `[PROPOSTA]`

Princípio orientador (`05-decisoes-abertas.md` e Constituição VIII): **não bloquear o sandbox (R0) por decisões comerciais futuras, mas bloquear publicação/produção nos respectivos gates**, sem que agentes assumam decisões regulatórias, financeiras, jurídicas ou de licenciamento.

| ID | Tema (Gate) | Recomendação curta (`PROPOSTA`) | O que precisa de decisão humana (Victor Moura) |
|---|---|---|---|
| **D-01** | Reuso do repositório atual *(Sprint 0)* | Tratar o diretório atual como **greenfield** caso o código de `vmouradev/payment-gateway` não exista localmente ou não agregue núcleo aproveitável; se existir código prévio, importá-lo antes de B02 preservando histórico Git para rodar o inventário de `01-auditoria-inicial.md`. | Confirmar se fornecerá o clone/código de `vmouradev/payment-gateway` ou se autoriza partida greenfield oficial a partir deste baseline documental. |
| **D-02** | Nome e marca *(Lançamento)* | Manter **Triway Pay** como codinome técnico provisório e usar o namespace neutro/modular `Triway.Pay.*` durante R0/R1, isolando textos de marca em configuração de UI/docs. | Decidir o nome comercial definitivo após busca no INPI, registro de domínio e validação jurídica de inexistência de conflito/vínculo com terceiros. |
| **D-03** | Licença *(Publicação)* | Manter repositório **privado / "Todos os direitos reservados" (sem arquivo `LICENSE` OSI aberto)** durante R0 até definir a estratégia Open Core, exigindo apenas dependências terceiras permissivas (MIT/Apache-2.0/BSD). | Definir titularidade autoral, modelo de licenciamento (proprietário, Apache-2.0/MIT total, ou Open Core com verificador CLI aberto e núcleo fechado) antes de abrir o repositório. |
| **D-04** | PSP inicial *(R1/R2)* | Implementar exclusivamente o **adaptador `psp-fake` determinístico** em R0 (cobrindo sucesso, recusa, timeout/`Unknown` e webhook fora de ordem via `ADR-005`), adiando SDK de PSP real para R1/R2. | Escolher o 1º PSP real candidato para o piloto (ex.: Asaas, Efí, Pagar.me, Stripe ou Mercado Pago) avaliando Pix, checkout hospedado, sandbox, webhooks assinados, idempotência e taxas. |
| **D-05** | Modelo de fluxo de dinheiro *(R2)* | Operar estritamente como **orquestrador técnico não custodial** (`ADR-005`), onde o lojista possui conta/contrato direto no PSP e a plataforma apenas orquestra chamadas e concilia fatos observados. | Aprovar modelo contratual/regulatório com assessoria jurídica (regras do Bacen/arranjos/subadquirência vs. provedor de tecnologia SaaS) antes de qualquer transação real em R2. |
| **D-06** | Infraestrutura *(R1)* | Padronizar **Docker Compose local + CI efêmero em GitHub Actions** no R0 (`PostgreSQL`, `RabbitMQ`, `Redis` opcional), sem Terraform/cloud paga até concluir o fluxo financeiro de sandbox. | Definir provedor cloud (ex.: AWS `sa-east-1` ou `us-east-1`), teto de orçamento mensal de staging/piloto e política de residência de dados antes do deploy de R1. |
| **D-07** | Retenção e dados pessoais *(R1)* | Aplicar **minimização estrita desde o schema inicial**: zero PAN/CVV, PII segregada dos fatos contábeis (`journals`/`audit_events`), hashes/provas sem PII e logs redigidos por padrão. | Aprovar inventário LGPD (ROPA), bases legais, DPA padrão e prazos formais de retenção/anonimização por tabela/categoria com revisão jurídica antes de ingerir extratos reais em R1. |
| **D-08** | LLM e provedor *(IA real)* | Isolar IA atrás de porta abstrata (`ContextCompiler` + cliente substituível) **100% read-only e fora do caminho crítico de pagamento** (`ADR-004`), usando mocks/fixtures determinísticos em testes de R0. | Escolher provedor/modelo para R1/R3, aprovar DPA corporativo (zero treinamento com dados de clientes), residência de dados e orçamento/quotas por tenant. |
| **D-09** | Algoritmos e chaves *(CryptoLedger)* | Adotar **SHA-256 (Merkle tree RFC 6962-like) + Ed25519 ou ECDSA P-256** via bibliotecas padrão consolidadas, canonicalização JSON determinística (RFC 8785 / JCS) e abstração `ICheckpointSigner` (dev local vs. KMS em cloud) conforme `ADR-003`. | Aprovar o algoritmo de assinatura padrão, provedor de KMS, arquitetura/conta isolada da testemunha independente e eventual revisão criptográfica externa. |
| **D-10** | Limites de estorno/risco *(R2)* | Embutir no domínio políticas configuráveis e **restritivas por padrão** (estorno acumulado `<=` valor capturado com lock/reserva atômica, teto por operação/dia e bloqueio de fallback automático em estado `Unknown`). | Definir alçadas de aprovação (maker-checker / segregação de funções entre operador e aprovador) e limites financeiros default para clientes piloto em R2. |
| **D-11** | SLO e suporte *(Contrato)* | Instrumentar desde R0 os **SLIs base** (`02-sre.md`: disponibilidade da API excluindo falha externa do PSP, latência p95 de aceitação, idade de `Unknown`/outbox/DLQ) como metas internas não contratuais. | Definir janela oficial de atendimento, capacidade real de plantão (sem prometer 24/7 sem equipe) e cláusulas de SLA/exclusões antes de assinar acordo de piloto/produção. |
| **D-12** | Horas de dedicação *(Planejamento)* | Planejar sprints curtas por **entregáveis e gates verificáveis** (tarefas de 4–12 h com fatia vertical mínima em R0: Pix simulado ponta a ponta), evitando compromissos por data fixa no calendário. | Confirmar disponibilidade semanal real (hipótese atual: 20 h/semana) e prioridade entre portfólio/empregabilidade imediata (R0) vs. piloto comercial (R1/R2). |

---

## 2. Versão do .NET — Divergência Documentação (`.NET 10`) vs. SDK Local (`11.0.100`) `[PROPOSTA]`

### Diagnóstico
- **Documentação atual (`docs/architecture/01-system-design.md`):** especifica *"Monólito modular .NET 10, EF Core, PostgreSQL"*.
- **Ambiente local verificado (`dotnet --list-sdks`):** possui apenas o SDK **`11.0.100`** (`C:\Program Files\dotnet\sdk`), sem SDK `10.0.x` instalado lado a lado.
- **Impacto:** `.NET 10` é a linha **LTS (Long-Term Support)**, enquanto `.NET 11` é linha **STS / mais recente**. Em projetos financeiros, reprodutibilidade de build (`B02`), suporte de pacotes (EF Core, Npgsql, Testcontainers, analisadores SAST/SCA) e imagens base de container/CI exigem definição explícita via `global.json` e `TargetFramework`.

### Opções avaliadas (`PROPOSTA`)

| Opção | Configuração técnica | Prós | Contras / Riscos |
|---|---|---|---|
| **Opção A (Recomendada)** | **Target `net10.0` (LTS) + instalar SDK `10.0.x` local e fixar `global.json` (`10.0.x`, `rollForward: latestFeature`)** | Alinha código, documentação, containers e runners de CI em versão **LTS**; máxima compatibilidade com EF Core 10, Npgsql, ferramentas de cobertura/SAST e ambientes cloud; build 100% determinístico entre máquina local e CI. | Exige instalar o SDK `.NET 10` lado a lado na máquina local (operação simples e sem remover o SDK 11). |
| **Opção B (Transição rápida)** | **Target `net10.0` (LTS) compilado pelo SDK `11.0.100` (`global.json` com `10.0.100` e `rollForward: major`)** | Funciona imediatamente na máquina atual sem instalar novo SDK, mantendo binários/contratos em `net10.0` e CI rodando SDK `10.0.x`. | Diferença de versão de compilador/analisadores Roslyn entre dev local (SDK 11) e CI (SDK 10) pode gerar avisos ou comportamentos sutis distintos; exige runtime 10 para rodar `dotnet test` local sem roll-forward de runtime. |
| **Opção C** | **Migrar documentação e projetos para `net11.0` + `global.json` em `11.0.100`** | Usa nativamente o SDK já instalado localmente sem downloads adicionais. | Ciclo de suporte mais curto (STS); possível defasagem de bibliotecas terceiras, imagens Docker enxutas, scanners SCA/SAST ou runners gerenciados de CI; exige atualizar docs/ADRs. |

### Recomendação (`PROPOSTA`)
- **Adotar a Opção A (`net10.0` LTS com `global.json` fixado em `10.0.x`)**, instalando o SDK `.NET 10` lado a lado antes ou no início de **B02**.
- Caso não se deseje instalar o SDK 10 imediatamente no host, usar temporariamente a **Opção B** apenas em ambiente local com testes executados via container Docker `.NET 10` até alinhar o SDK.
- **Decisão humana necessária:** Victor Moura escolher entre **Opção A**, **Opção B** ou **Opção C** e autorizar registro em `global.json` + ADR curto (`ADR-006 — Runtime .NET e Política de Build Reproduzível`).

---

## 3. Lacunas Identificadas no Backlog (`03-backlog.md`) e Proposta de Ajustes `[PROPOSTA]`

A revisão cruzada entre `02-prd.md`, `01-system-design.md`, `03-data.md`, `03-appsec.md`, `01-infrastructure.md`, `specs/README.md` e `03-backlog.md` revelou **6 lacunas estruturais** (além de tarefas com estimativa acima do teto de 8–12 h definido no próprio cabeçalho do backlog):

### 3.1 Análise das 6 lacunas obrigatórias

1. **Inversão de dependência entre `B04` e `B05` (Tenant usado antes de existir):**
   - *Problema:* Em `03-data.md`, todas as tabelas financeiras e de idempotência (`payments`, `payment_attempts`, `refunds`, `idempotency_records`) possuem `tenant_id NOT NULL` e chaves compostas vinculadas a `tenants(id)`. Porém, no backlog atual, `B04` (*PostgreSQL migrations e idempotência persistente*, dep. `B03`) executa antes de `B05` (*Identidade e tenant*, dep. `B02`).
   - *Ajuste proposto:* Inverter a ordem para que **Identidade e Tenant** venha **antes** das migrations de Pagamentos/Idempotência (renomeando/reordenando `B05` → **`B04`** e `B04` → **`B05`**), garantindo que `tenants`, `memberships`, `api_clients` e resolução de tenant autenticado existam antes das FKs e constraints de `idempotency_records` e `payments`.

2. **Ausência de tarefa para o módulo `Connect` (`provider_accounts`):**
   - *Problema:* `01-system-design.md` define o módulo `Connect` (`src/Triway.Pay.Modules/Connect`) como dono de `provider_accounts` (`tenant_id, id, provider, secret_ref, capabilities`), e `03-data.md` vincula `payment_attempts.provider_account_id` e `provider_events.provider_account_id` a ele. Não há tarefa correspondente no backlog.
   - *Ajuste proposto:* Inserir **`B05A` — Módulo Connect (`provider_accounts`, resolução de `secret_ref` e registro de capabilities/adaptadores)** dependendo de `B03` e do novo `B04` (Identidade/Tenant), e tornando-o pré-requisito explícito de `B06` (*POST/GET payments + PSP fake*) e `B11` (*Webhooks ingress/egress*).

3. **Lacuna de rastreabilidade de `NFR-08` (Scan e SBOM) em `B02`:**
   - *Problema:* `B02` (*Build reproduzível e CI básico*) exige apenas *"build/test automatizados"*, deixando descobertos `NFR-08` (*nenhuma vulnerabilidade crítica/alta explorável sem decisão documentada*), `01-infrastructure.md` (*build/test/scan → SBOM*) e `03-appsec.md` (*SAST/SCA/secret scanning, SBOM, pin de actions*).
   - *Ajuste proposto:* Atualizar o escopo de `B02` (ou desmembrar **`B02A` — DevSecOps CI: SAST, SCA, secret scanning e SBOM**) para gerar SBOM (CycloneDX/SPDX), validar licenças/pacotes vulneráveis (`dotnet list package --vulnerable --include-transitive`), rodar secret scanning e pinar GitHub Actions por SHA desde a Sprint 0.

4. **Ausência de tarefa dedicada para o SDK TypeScript (`FR-22`):**
   - *Problema:* `FR-22` (*SDK TypeScript e documentação OpenAPI*, P1, Release **R0**, aceite: *"Exemplo de integração executável e testes de contrato"*) não aparece no título/escopo direto de `B12` (*Dashboard Blazor e documentação OpenAPI*, que já está superdimensionada em 20–30 h), enquanto `specs/006-merchant-portal/spec.md` menciona o SDK como "opcional", conflitando com o PRD.
   - *Ajuste proposto:* Manter `B12` focado em Portal Blazor + especificação OpenAPI v1 (idealmente subdividido em `B12.1` e `B12.2` para respeitar 8–12 h) e criar **`B12A` — SDK TypeScript (`integrations/sdk-typescript`), exemplo executável e testes de contrato OpenAPI (`FR-22`)**, dependendo de `B06`, `B11` e `B12`, bloqueando `B17` (*Release sandbox R0*).

5. **Ausência de tarefa para Exportação de Evidências e Relatórios (`FR-23` / `NFR-09`):**
   - *Problema:* `FR-23` (*Exportação de evidências e relatórios*, P1, Release **R1**, *"Exportação autorizada, versionada e verificável"*) e `NFR-09` (*Exportações paginadas/assíncronas, acessíveis e com limites por tenant*) aparecem espalhados nas specs `005` e `007`, mas sem item de backlog próprio nem orçamento de horas.
   - *Ajuste proposto:* Criar **`B18A` — Exportação assíncrona, limitada por tenant e verificável de evidências e relatórios (`FR-23`, `NFR-09`)**, dependendo de `B15` (CryptoLedger/testemunha) e `B18` (Conciliação), como pré-requisito do gate `B20` (R1).

6. **Ausência de tarefa para Restauração e Ensaio de RPO/RTO (`NFR-05`):**
   - *Problema:* `NFR-05` exige *"Meta inicial piloto RPO <= 15 min e RTO <= 4 h; testar restauração e reconciliar operações no intervalo"*, reforçado em `01-infrastructure.md` (*"Testar restore antes de aceitar clientes"*) e `02-sre.md` (runbook de perda de DB). Não existe tarefa no backlog para automatizar backup/PITR e executar o game day de restore + reconciliação de janela incerta.
   - *Ajuste proposto:* Criar **`B13A` — Backup/PITR, ensaio automatizado de restauração (RPO <= 15 min, RTO <= 4 h) e runbook de reconciliação pós-restore (`NFR-05`)**, dependendo de `B09` (Ledger) e `B13` (Observabilidade/runbooks), bloqueando `B20` (R1) e `B21` (R2).

---

### 3.2 Tabela Consolidada de Ordem e IDs Propostos `[PROPOSTA]`

> **Nota sobre IDs:** Mantemos abaixo sufixos (`B02A`, `B05A`, `B12A`, `B13A`, `B18A`) e a troca explícita `B04 ⇄ B05` para preservar a rastreabilidade com as specs `001..012` existentes; se o mantenedor preferir, os IDs podem ser renumerados sequencialmente (`B00..B28`) no momento da ratificação.

| ID Proposto | ID Atual | Tarefa (`PROPOSTA`) | Dep. Propostas | Horas | Requisitos cobertos / Aceite |
|---|---|---|---|---:|---|
| **B00** | B00 | Auditoria somente leitura + gap report | — | 4–8 | Inventário aprovado (`D-01`) |
| **B01** | B01 | Ratificar constituição, specs, ADRs, runtime .NET e licença/namespace | B00 | 3–5 | ADRs/decisões e backlog ratificados |
| **B02** | B02 | Build reproduzível (`global.json`), estrutura base e CI de build/test | B00, B01 | 6–8 | Build/test determinísticos no CI |
| **B02A** *(novo)* | — | **Pipeline DevSecOps: SCA, SAST, secret scanning e geração de SBOM** | B02 | 4–6 | **`NFR-08`**: CI falha em vuln crítica/segredo; SBOM gerado por build |
| **B03** | B03 | Domínio `Money`, `PaymentOrder` e state machine | B01 | 8–12 | Testes de invariantes monetárias e transições |
| **B04** *(era B05)* | **B05** | **Identidade, `tenants`, `memberships`, `api_clients` e isolamento de tenant** | B02 | 10–14 | **`FR-01`, `NFR-01`**: migration base de tenant + acesso cruzado negado |
| **B05** *(era B04)* | **B04** | **Migrations PostgreSQL de pagamentos e idempotência persistente por tenant** | B03, **B04** | 10–14 | **`FR-03`, `NFR-02`**: FKs com `tenant_id`, concorrência e conflito de payload |
| **B05A** *(novo)* | — | **Módulo `Connect`: `provider_accounts`, contrato de PSP e `secret_ref`** | B03, **B04** | 6–10 | **`FR-04` / System Design**: contas de provedor por tenant sem segredo em claro |
| **B06** | B06 | `POST/GET /v1/payments` + adaptador `psp-fake` | **B05, B05A** | 10–14 | **`FR-02`, `FR-04`**: fluxo síncrono/assíncrono inicial e contrato |
| **B07** | B07 | Outbox relay + RabbitMQ + Inbox idempotente | B06 | 12–16 | **`FR-06`**: crash/reentrega sem duplicação *(sugerido dividir em B07.1/B07.2)* |
| **B08** | B08 | Worker de tentativa, tratamento de `Unknown` e consulta de confirmação | B07 | 10–14 | **`FR-08`**: timeout, estado `Unknown` visível e reconciliação ativa |
| **B09** | B09 | Ledger contábil balanceado e atomicidade estado + journal + outbox | B08 | 12–18 | **`FR-05`**: journal único balanceado por evento *(dividir se >12 h)* |
| **B10** | B10 | Refund total/parcial e reserva transacional concorrente | B09 | 10–16 | **`FR-09`**: soma de estornos limitada à captura sob concorrência |
| **B11** | B11 | Webhooks ingress (PSP) e egress assinado (lojista) | B08, **B04, B05A** | 12–18 | **`FR-07`, `FR-08`**: verificação de assinatura, replay e dedup |
| **B12** | B12 | Dashboard Blazor (`merchant-portal`) e publicação OpenAPI v1 | B06, B09, B11 | 16–24 | **`FR-10`**: jornada ponta a ponta *(recomenda-se quebrar em B12.1 API/OpenAPI e B12.2 UI)* |
| **B12A** *(novo)* | — | **SDK TypeScript (`integrations/sdk-typescript`), exemplo executável e contract tests** | B06, B11, B12 | 6–10 | **`FR-22`**: pacote TS tipado, teste de contrato contra OpenAPI e demo |
| **B13** | B13 | Observabilidade OpenTelemetry, métricas SLIs e runbooks operacionais | B07, B09 | 10–14 | Trace ponta a ponta, alertas de fila/`Unknown` e redaction de logs |
| **B13A** *(novo)* | — | **Backup/PITR, ensaio de restore (RPO <= 15m / RTO <= 4h) e reconciliação de janela** | B09, B13 | 8–12 | **`NFR-05`**: restore automatizado medido em ambiente isolado + relatório |
| **B14** | B14 | CryptoLedger local (Merkle + canonicalização) e CLI verificador offline | B09 | 16–24 | **`FR-13`**: adulteração detectada *(recomenda-se quebrar em B14.1 núcleo e B14.2 CLI)* |
| **B15** | B15 | Testemunha independente, assinatura via KMS/signer e rotação de chaves | B14 | 10–16 | **`FR-13`**: consistência append-only e detecção de chave/rollback inválido |
| **B16** | B16 | Cyber Range isolado e bateria progressiva de carga (`100..1000 req/s`) | B11, B15 | 16–24 | **`FR-20`, `NFR-03`, `NFR-04`**: relatório reproduzível de saturação e segurança |
| **B17** | B17 | Release Sandbox (**R0**) e estudo de caso reproduzível | B12, **B12A**, B16 | 10–14 | Demo completa R0, CI/SBOM verdes e pacote de evidências |
| **B18** | B18 | Importação somente leitura de extratos e motor de conciliação | B09, **B05A** | reestimar | **`FR-11`, `FR-12`**: importação idempotente e fila de divergências |
| **B18A** *(novo)* | — | **Exportação assíncrona, paginada e verificável de evidências e relatórios** | B15, B18 | 8–12 | **`FR-23`, `NFR-09`**: pacotes assinados/versionados com quotas por tenant |
| **B19** | B19 | `ContextCompiler` e copiloto somente leitura | B18 | reestimar | **`FR-17`, `NFR-10`**: avaliação de IA aprovada, zero escrita, ACL por tenant |
| **B20** | B20 | Descoberta comercial e gate do Piloto Leitura (**R1**) | B17, **B13A, B18A** | reestimar | Acordo piloto, LGPD (`D-07`), restore (`NFR-05`) e gates R1 aprovados |
| **B21** | B21 | Primeiro PSP real, checkout hospedado e homologação (**R2**) | B20, **B05A** | reestimar | **`FR-14`**: parecer jurídico (`D-05`), pentest e gates R2 aprovados |
| **B22** | B22 | Billing SaaS, onboarding, planos/quotas e operação de suporte | B20 | reestimar | **`FR-21`**: entitlements server-side e SLO/suporte (`D-11`) |
| **B23** | B23 | Multi-PSP, smart routing, Risk Engine, VAEP e integrações ERP (**R3**) | B21, B19 | reestimar | **`FR-15..19`, `FR-25`**: specs e gates individuais aprovados |

**Impacto na estimativa R0 (`PROPOSTA`):** As novas tarefas de R0 (`B02A`, `B05A`, `B12A`, e opcionalmente `B13A` antecipada para R0/R1) adicionam **16–26 h** (ou **24–38 h** com `B13A`), mantendo o esforço total dentro da faixa planejada de **250–400 h** de `03-releases.md` quando considerada a reserva de integração.

---

## 4. Checklist de Aprovação para o Mantenedor (Victor Moura) `[PROPOSTA]`

> Nada abaixo está aprovado. Para concluir formalmente a tarefa **B01**, o mantenedor deve revisar e marcar/responder os itens a seguir:

### A. Governança, Constituição e Marca/Licença
- [ ] **Constituição v0.1 (`.specify/memory/constitution.md`):** Aprovar os princípios I a IX como vigentes (ou indicar emendas).
- [ ] **Origem do código (`D-01`):** Confirmar partida **greenfield** neste repositório **OU** disponibilizar o clone de `vmouradev/payment-gateway` antes de iniciar `B02`.
- [ ] **Nome e Namespace (`D-02`):** Aprovar `Triway.Pay.*` como namespace raiz provisório para soluções, pacotes e assemblies em R0.
- [ ] **Licença e visibilidade (`D-03`):** Confirmar manutenção do repositório **privado e sem licença open-source permissiva pública** até definição da estratégia Open Core (permitindo apenas dependências MIT/Apache-2.0/BSD).
- [ ] **Cadência de planejamento (`D-12`):** Confirmar hipótese de dedicação semanal (~20 h/semana) e priorização do corte mínimo de R0 (Pix simulado ponta a ponta).

### B. Arquitetura e Runtime
- [ ] **ADRs iniciais (`ADR-001` a `ADR-005`):** Ratificar mudança de status de `proposto` para `aceito` (ou registrar ressalvas).
- [ ] **Versão do .NET (Seção 2):** Escolher oficialmente:
  - [ ] **Opção A (Recomendada):** `net10.0` (LTS) + instalação local do SDK `10.0.x` + `global.json` estrito;
  - [ ] **Opção B:** `net10.0` (LTS) com `rollForward: major` no SDK `11.0.100` local e SDK `10.0.x` no CI;
  - [ ] **Opção C:** Migrar projeto e documentação para `net11.0` (SDK `11.0.100`).
- [ ] **Criptografia base de R0 (`D-09`):** Autorizar SHA-256 + JCS (RFC 8785) + Ed25519 (ou ECDSA P-256) atrás de `ICheckpointSigner` para `B14`/`B15`.

### C. Reordenação e Completude do Backlog
- [ ] **Inversão `B04 ⇄ B05`:** Aprovar que **Identidade e Tenant** preceda **Migrations de Pagamentos e Idempotência**.
- [ ] **Inclusão de `B02A` (`NFR-08`):** Aprovar SAST/SCA/secret scanning e geração de SBOM no CI desde a Sprint 0.
- [ ] **Inclusão de `B05A` (Módulo `Connect`):** Aprovar tarefa dedicada para `provider_accounts` e abstração de segredos antes de `B06`.
- [ ] **Inclusão de `B12A` (`FR-22`):** Confirmar SDK TypeScript como entregável obrigatório de **R0** (alinhando `spec 006` ao PRD) ou rebaixá-lo formalmente para R1 no PRD.
- [ ] **Inclusão de `B13A` (`NFR-05`) e `B18A` (`FR-23`/`NFR-09`):** Aprovar ambas como gates obrigatórios antes de **R1 (`B20`)**.
- [ ] **Estratégia de numeração:** Escolher entre manter IDs com sufixo (`B02A`, `B05A`, `B12A`, `B13A`, `B18A`) para não quebrar referências atuais das specs, ou renumerar todo o `03-backlog.md` e atualizar `specs/001..012`.

### D. Gate de Saída de B01
- [ ] **Autorização de edição pós-rascunho:** Após marcar as decisões acima, autorizar explicitamente a atualização dos arquivos normativos (`.specify/memory/constitution.md`, `docs/architecture/adr/*`, `docs/product/05-decisoes-abertas.md`, `docs/engineering/03-backlog.md` e `specs/*`) e a abertura da tarefa **B02**.
