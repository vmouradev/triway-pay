# Backlog inicial — ordem de execução

Estimativas em horas de trabalho efetivo com IA, sujeitas à auditoria. A tarefa deve fechar em diff pequeno; decompor se exceder 8–12 h. Dependências são propostas, não prova de implementação.

| ID | Tarefa | Dep. | Horas | Aceite |
|---|---|---|---:|---|
| B00 | Auditoria somente leitura + gap report | — | 4–8 | inventário aprovado |
| B01 | Ratificar constituição, specs e licença/namespace | B00 | 3–5 | ADRs/decisões registrados |
| B02 | Build reproduzível e CI básico | B00 | 6–10 | build/test automatizados |
| B03 | Domínio Money, PaymentOrder e state machine | B01 | 8–12 | testes de invariantes |
| B04 | PostgreSQL migrations e idempotência persistente | B03 | 10–16 | concorrência, conflito de payload |
| B05 | Identidade e tenant | B02 | 10–16 | acesso cruzado negado |
| B06 | POST/GET payments + PSP fake | B04,B05 | 10–16 | fluxo e contrato |
| B07 | Outbox relay + broker + inbox | B06 | 12–20 | crash/reentrega sem duplicação |
| B08 | Worker de tentativa/Unknown e confirmação | B07 | 10–16 | timeout e reconciliação |
| B09 | Ledger balanceado e atomicidade | B08 | 14–22 | journal único por evento |
| B10 | Refund e reserva concorrente | B09 | 12–20 | soma limitada à captura |
| B11 | Webhooks ingress/egress | B08,B05 | 12–20 | assinatura e dedup |
| B12 | Dashboard Blazor e documentação OpenAPI | B06,B09 | 20–30 | jornada completa |
| B13 | Observabilidade e runbooks | B07 | 10–16 | trace e alerta de fila |
| B14 | CryptoLedger local e verificador | B09 | 20–32 | adulteração detectada |
| B15 | Testemunha independente e rotação | B14 | 10–16 | consistência e chave errada |
| B16 | Cyber Range isolado e testes de carga | B11,B15 | 16–24 | relatório reproduzível |
| B17 | Release sandbox e estudo de caso | B12,B16 | 10–16 | demo e evidências |
| B18 | Importação extrato e conciliação | B09 | reestimar | read-only e divergências |
| B19 | ContextCompiler e copiloto read-only | B18 | reestimar | avaliação IA aprovada |
| B20 | Descoberta comercial e piloto leitura | B17 | reestimar | acordo e gates R1 |
| B21 | PSP real e homologação | B20 | reestimar | gates R2 aprovados |
| B22 | Billing/onboarding e suporte | B20 | reestimar | plano/quotas/contrato |
| B23 | Multi-PSP, risco, VAEP e expansões | B21,B19 | reestimar | specs separadas |

B00–B17 somam 197–315 h de tarefas diretas; adicionar reserva de integração, revisão e retrabalho para a faixa de planejamento R0 (250–400 h). Não contar espera de auditor externo como hora produtiva.

## Sprint 0 (primeira semana proposta)

B00, B01, início B02. Saída: inventário, matriz FR/NFR, build conhecido, riscos críticos e backlog revisado. Sprint 1: B03/B04; Sprint 2: B05/B06. Próximas sprints são planejadas após evidência; não tentar IA, blockchain ou múltiplos PSPs antes do primeiro fluxo financeiro consistente.
