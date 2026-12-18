# ADRs — decisões propostas

ADRs 001 a 006 seguem propostos; os ADRs 007 a 026 foram aceitos como referência do portfólio em 2026-12-16 ([ADR-027](027-portfolio-scope-decisions.md)). Cada ADR deve registrar contexto, opções, decisão, consequências, evidências, responsável e data.

| ADR | Decisão | Alternativa / consequência |
|---|---|---|
| [001](001-modular-monolith.md) | Monólito modular + workers | Microsserviços prematuros elevam coordenação |
| [002](002-payment-consistency.md) | Idempotência persistente e outbox | Cache isolado não garante unicidade |
| [003](003-verifiable-audit.md) | Log verificável com testemunha | Blockchain externa só após justificar |
| [004](004-ai-boundary.md) | IA fora do fluxo crítico | Autonomia direta eleva risco |
| [005](005-payment-provider.md) | PSP contratado e checkout hospedado | Integração direta aumenta escopo |
| [006](006-ports-and-adapters.md) | Portas e adaptadores | Mais projetos e contratos para manter |
| [007](007-webhook-signature.md) | Assinatura HMAC e política de destino de webhook | Formato próprio exige ratificação |
| [008](008-outbox-quarantine.md) | Quarentena e retry do outbox | Ordem só por agregado; eventos mortos exigem alerta |
| [009](009-webhook-delivery-retry-and-lease.md) | Retry de 24 a 72 h e lease nas entregas | Menos conexões presas; reenvio após lease expirado |
| [010](010-webhook-secrets.md) | Segredo por endpoint com envelope encryption | Depende do KMS escolhido |
| [011](011-suspended-tenant-status.md) | 401 para autenticação, 403 para tenant suspenso | Muda contrato atual |
| [012](012-platform-operations.md) | Operações da plataforma e replay auditado | Acesso entre tenants restrito à credencial ops |
| [013](013-webhook-endpoint-auto-disable.md) | Desativação automática de endpoint de webhook | Aviso por outros endpoints, API e log |
| [014](014-merchant-app-authentication.md) | Autenticação de usuários do app por porta, vínculo no banco e cookie (BFF) | Login local só em dev; OIDC e MFA pendentes |
| [015](015-crypto-ledger-core.md) | Núcleo verificável offline | Revisão criptográfica independente pendente |
| [016](016-audit-persistence.md) | Persistência append-only, sequência por tenant e lock por log | Escrita serializada e testemunha externa pendente |
| [017](017-reconciliation-core.md) | Conciliação pura com CSV sintético e revisão | Ajuste sem postagem, persistência no ADR 021 |
| [018](018-context-compiler-core.md) | ContextCompiler em memória | ACL antes e depois da busca, evidências redigidas e validação de saída |
| [019](019-risk-engine-core.md) | Núcleo determinístico de risco | Proposta com quota fixa e avaliação sintética |
| [020](020-vaep-core.md) | Núcleo VAEP em simulação | Política e aprovação por digest, sem escrita real |
| [021](021-reconciliation-persistence-api.md) | Persistência e API de conciliação | Proposta para CSV sintético, sem postagem contábil |
| [022](022-primary-database.md) | Banco principal relacional e NoSQL pontual | PostgreSQL como fonte de verdade financeira |
| [023](023-psp-operation-key-strategy.md) | Chave de operação e consulta antes de reenviar | Proposta para adaptadores de PSP, sem escolher o provedor |
| [024](024-local-psp-simulator.md) | Simulador local de PSP | Adaptador HTTP, consulta por chave e execução restrita a Development |
| [025](025-local-psp-webhook.md) | Webhook de entrada do PSP local | Proposta de autenticação por assinatura e reconsulta por conta |
| [026](026-api-credential-rotation.md) | Rotação e auditoria de credenciais de API | Proposta de transição com os mesmos escopos e registro de último uso |
| [027](027-portfolio-scope-decisions.md) | Decisões de escopo do portfólio | Sem PSP real, sem produção; registra papéis, rotação e ratificação |
| [028](028-general-rate-limit.md) | Limite geral da API e do Host | Cotas locais por cliente ou IP e cota independente para avisos do PSP |
| [029](029-reconciliation-adjustment-posting.md) | Lançamento de ajuste de conciliação, limite e unicidade | Aceita como referência do portfólio; sem segundo aprovador, critério de linha aproximado |
| [030](030-credential-management-routes.md) | Rotas de gestão de credenciais de API | Escopo credentials:manage fora dos papéis, anti-escalada, token único e limite por tenant |
| [031](031-reconciliation-candidate-source.md) | Fonte de candidatos da conciliação | Aceita como referência do portfólio; pagamentos capturados via simulador local, período de até 93 dias e 10.000 candidatos |
| [032](032-host-operability.md) | Operabilidade do Host | Aceita como referência do portfólio; sondas de saúde, proxy confiável, cabeçalhos, trava contra componentes de desenvolvimento e encerramento gracioso |
| [033](033-local-simulation-lab.md) | Laboratório de simulação local | Aceita como referência do portfólio; cenários de ponta a ponta contra a API e verificador de invariantes somente leitura, só em loopback |
| [034](034-stack-docker-laboratorio.md) | Stack Docker de laboratório | Aceita como referência do portfólio; imagem em Development por desenho, não é imagem de produção, LocalPsp só no loopback do Host |
| [035](035-http-psp-template.md) | Modelo HTTP v1 de PSP | Proposta para Development, consulta antes de cada escrita e confirmação de ausência |
| [036](036-hosted-checkout.md) | Checkout hospedado | Página pública por token assinado, sem login nem JavaScript |
