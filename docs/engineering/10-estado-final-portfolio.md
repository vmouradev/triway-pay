# Estado final do portfólio (2026-12-16)

Este documento resume, de forma verificável, o que existe e o que não existe no Triway Pay. É um projeto de portfólio: sem dinheiro real, sem PSP real, sem produção, sem certificação ([ADR-027](../architecture/adr/027-portfolio-scope-decisions.md)). Retrato do que está na `main` após o merge dos PRs #78 a #89.

## Estado por spec

| Spec | Feito (no código, com testes) | Fora de escopo do portfólio | Observações |
|---|---|---|---|
| 001 Motor de pagamentos | Domínio, persistência, API, estorno, recuperação de estados após resultado incerto, adaptador do simulador local | PSP real | PR #84 alinha a spec |
| 002 Razão financeiro | Lançamentos balanceados de captura e estorno, leitura por API, ensaio de backup e restore | Validação contábil, PITR, RPO/RTO | PR #79 |
| 003 Identidade | Credenciais com escopos, rotação com transição, auditoria, gestão por rotas com anti-escalada | OIDC/MFA, expiração automática, interface no app, revogação em cascata | PRs #87 (e #73, já mesclado) |
| 004 Eventos e webhooks | Outbox, relay, caixa de entrada, entrega assinada, ingestão do PSP local, reativação no app | Validação de egress em ambiente de implantação | PR #80 alinha a spec |
| 005 Razão criptográfico | Merkle, checkpoints, provas, verificador offline, medição de throughput e lag | KMS/HSM, testemunha externa | PR #85 |
| 006 App do lojista | Pagamentos, razão, conciliação, webhooks, documentação da API | OIDC/MFA, E2E de teclado | PR #84 |
| 007 Conciliação | Importação CSV sintético, candidatos dos pagamentos capturados do tenant, fila de revisão, exportação, lançamento de ajuste com limite e unicidade | Leitores reais (PSP, PDF, OFX), extrato real, segundo aprovador | #83, #89 |
| 008 Compilador de contexto | Núcleo, ACL, busca, validação de saída, avaliação determinística | Integração com LLM, busca vetorial, endpoint do copiloto | PR #86 |
| 009 Segurança de IA (VAEP) | Núcleo simulado, threat model, suíte adversarial defensiva | Execução real, aprovador autenticado | PR #82 |
| 010 Risco e defesa | Regras e avaliação sintéticas | Cyber range, baseline real, alertas | PR #81 |
| 011 PSP em produção | Simulador local, testes de contrato, webhook do simulador | PSP real, contratos, homologação, piloto | PR #81 |
| 012 SaaS comercial | Nada | Tudo | Hipótese de produto (PR #81) |

Rate limit geral: feito (ADR-028).

## Riscos conhecidos e decisões que seguem abertas

- **Revisão humana:** os PRs #78, #83, #87 e #89 tocam dinheiro, autorização e chaves. Duas revisões independentes por agente não substituem revisão humana.
- **Atrás de proxy:** o limite por IP depende de `ForwardedHeaders` com proxies conhecidos; não existe neste projeto (ADR-028).
- **Credencial com `credentials:manage` vazada** pode emitir credenciais filhas que sobrevivem à revogação do pai (ADR-030).
- **Ajuste de conciliação:** critério de linha aproximado, sem backfill das decisões antigas, sinal informado pelo operador (ADR-029).
- **Dataset de avaliação** pequeno, sintético e escrito por quem escreveu o núcleo.
- **Código legado** `PaymentGateway.*` removido na limpeza de portfólio (continua no histórico do Git).
- **Medições** são de ambiente de desenvolvimento, não benchmark.

## Como verificar

```bash
DOTNET_PROCESSOR_COUNT=2 dotnet test Triway.Pay.sln -m:1
```

Esperado: 16 projetos com `Passed!` e nenhuma falha. Os testes de integração exigem Docker (Testcontainers).
