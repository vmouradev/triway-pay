# ADR-033 — Laboratório de simulação local

**Status** — Aceita como referência do portfólio em 2026-12-17 (ADR-027). Decisão de um único mantenedor, redigida por agente, sem revisão independente.

## Contexto

Os testes automatizados cobrem módulos e fluxos isolados. Falta uma forma de quem adota o projeto ver o sistema real funcionando de ponta a ponta, como um lojista, e conferir que os invariantes financeiros se mantêm no banco depois de uma sequência realista de chamadas, sem depender de PSP real nem de dinheiro.

## Decisão

1. **Ferramenta.** `tools/Triway.Pay.Lab` (console, net10.0), caixa-preta: fala só com a API HTTP e lê o banco por SQL. Não referencia o domínio nem módulos; a única dependência é Npgsql na versão já usada no repositório. Segue o padrão de `tools/Triway.Pay.AuditVerify` (lock file, `Directory.Build.props`, entra na solução e na CI pelos testes). Um teste de arquitetura garante que nenhum projeto de `src` a referencie e que ela referencie só Npgsql.
2. **Cenários** implementam `ICenario` e ficam em `CenarioRegistry` (S1 a S6: idempotência concorrente, ciclo do pagamento, estorno, isolamento, credenciais, rate limit). Webhooks do PSP e conciliação entram em fatia posterior.
3. **Verificador de invariantes** (I1 a I7): consultas `SELECT` nomeadas que devolvem as linhas violadoras, executadas em transação `READ ONLY` com o papel `lab_reader` quando existir. A evidência de falha é contagem e identificadores truncados.
4. **Ambiente.** `scripts/lab.ps1` reutiliza o container descartável `triway-local`, cria apenas o banco `triway_lab` e os papéis `lab_app` e `lab_reader` com senhas aleatórias por execução, inicia o simulador de PSP e o Host em Development em portas livres de `127.0.0.1`, e encerra só os processos que iniciou.
5. **Credencial inicial.** Como a API não emite o primeiro token de um tenant, o laboratório semeia tenant e credencial sintéticos por SQL no banco `triway_lab`, o mesmo caminho já documentado em `docs/operations/04-app-local.md`. Os tokens vivem só em memória e as credenciais semeadas são revogadas ao final.
6. **Trava.** O Lab recusa `LAB_BASE_URL` e hosts de banco que não sejam `127.0.0.1` ou `localhost`. O Host continua protegido pelo `ProductionGuard` (ADR-032): o PSP local e o login local não sobem fora de Development.

## Consequências e limites

- Um PASS prova apenas que os cenários e invariantes listados se sustentaram em uma execução local contra o simulador. Não prova PSP real, extrato real, escala, PCI, LGPD nem segurança contra atacantes; a lista completa está em `docs/operations/06-laboratorio-local.md`.
- A semeadura por SQL grava credenciais sem o registro de auditoria da emissão. Aceito porque o banco é dedicado e descartável; a emissão por API é exercitada em S5.
- S2 e S3 dependem do tenant local fixo e das regras de valor do simulador (final `05` captura, múltiplos de 100 estornam).
- O verificador depende do esquema atual (nomes de tabela e de estados). Mudanças de esquema exigem atualizar as consultas; o teste de integração com PostgreSQL real quebra se elas divergirem.
- I4 trata estornos em voo como reservados; se a política mudar, a invariante muda junto.

## Alternativas

Referenciar os módulos para chamar casos de uso diretamente foi descartado: perderia a prova de que a API HTTP e a autenticação funcionam. Um endpoint administrativo de emissão inicial de credencial foi descartado por ampliar a superfície de produção apenas para uma ferramenta de desenvolvimento.
