# PRD — requisitos rastreáveis

Estado: proposta. Todos os itens exigem spec, testes e evidências. P0/P1/P2/P3 seguem README. Release indica primeira entrega proposta.

| ID | Requisito / resultado | Prioridade | Release | Aceite resumido |
|---|---|---|---|---|
| FR-01 | Cadastro de tenant e credenciais segregadas | P0 | R0 | Tenant A não consulta nem altera objetos de B |
| FR-02 | Criar pagamento e consultar situação | P0 | R0 | Uma ordem, um identificador, estado persistido |
| FR-03 | Idempotência por tenant e operação | P0 | R0 | Repetição retorna mesmo resultado; payload diferente gera conflito |
| FR-04 | Adaptador de PSP simulado e contrato comum | P0 | R0 | Suporta sucesso, recusa, timeout e pendência |
| FR-05 | Ledger contábil balanceado | P0 | R0 | Débitos = créditos por moeda e evento |
| FR-06 | Outbox/Inbox e workers | P0 | R0 | Reentrega não duplica efeitos; recuperação testada |
| FR-07 | Webhooks de saída assinados | P0 | R0 | Entrega rastreável, replay controlado e assinatura verificável |
| FR-08 | Webhooks de PSP e consulta de confirmação | P0 | R0 | Assinatura/identidade verificadas; eventos repetidos e fora de ordem tratados |
| FR-09 | Estorno total/parcial | P0 | R0 | Soma de estornos não excede captura; estado incerto é reconciliado |
| FR-10 | Dashboard, filtros e trilha de auditoria | P0 | R0 | Operador acompanha uma transação ponta a ponta |
| FR-11 | Conector real de leitura de extratos | P0 | R1 | Importação autorizada e repetível sem movimentar dinheiro |
| FR-12 | Conciliação e fila de divergências | P1 | R1 | Casos de match/duplicidade/ausência classificados e revisáveis |
| FR-13 | CryptoLedger e verificador externo | P1 | R0/R1 | Prova de inclusão válida; alteração detectada contra checkpoint independente |
| FR-14 | PSP real com Pix ou checkout hospedado | P0 | R2 | Fluxo homologado com contrato, limites e gates aprovados |
| FR-15 | Segundo PSP e smart routing | P1 | R3 | Regras determinísticas de elegibilidade; failover somente após confirmação segura |
| FR-16 | Boleto, cartão, recorrência, split | P2 | R3 | Conforme capacidade/contrato do PSP e specs específicas |
| FR-17 | ContextCompiler e copiloto somente leitura | P1 | R1/R3 | Resposta com fontes autorizadas; sem ferramentas de escrita |
| FR-18 | AI Firewall e VAEP | P2 | R3 | Intenções não autorizadas negadas fora do LLM |
| FR-19 | Risk Engine | P2 | R3 | Score explicado, avaliação e revisão humana; sem bloquear só por LLM |
| FR-20 | Cyber Range isolado | P1 | R0 | Simulações defensivas com dados sintéticos, sem alvos externos |
| FR-21 | Billing SaaS, onboarding e planos | P0 | R2 | Entitlements server-side, faturamento e suporte definidos |
| FR-22 | SDK TypeScript e documentação OpenAPI | P1 | R0 | Exemplo de integração executável e testes de contrato |
| FR-23 | Exportação de evidências e relatórios | P1 | R1 | Exportação autorizada, versionada e verificável |
| FR-24 | Ancoragem blockchain e crypto agility | P3 | Pesquisa | Benchmark e modelo de confiança, sem dados pessoais on-chain |
| FR-25 | Integração ERP legado e automações | P2 | R3 | Contrato testado, credenciais limitadas e filas observáveis |

## Requisitos não funcionais

| ID | Meta candidata / critério |
|---|---|
| NFR-01 | Isolamento de tenant em 100% dos testes negativos definidos |
| NFR-02 | Zero efeitos financeiros duplicados nos testes de concorrência e replay |
| NFR-03 | Aceitação assíncrona da API p95 <= 200 ms a 100 req/s no ambiente de referência; não inclui PSP |
| NFR-04 | Teste progressivo 100/250/500/1000 req/s; publicar saturação e erros, não prometer throughput |
| NFR-05 | Meta inicial piloto RPO <= 15 min e RTO <= 4 h; testar restauração e reconciliar operações no intervalo |
| NFR-06 | Meta SLO 99,9% mensal para API sob controle da plataforma; medir indisponibilidade de PSP separadamente |
| NFR-07 | TLS, segredos em cofre, trilha de auditoria, MFA administrativo e revisão de acesso |
| NFR-08 | Nenhuma vulnerabilidade crítica ou alta explorável sem decisão de risco documentada; críticos bloqueiam produção |
| NFR-09 | Exportações paginadas/assíncronas, acessíveis e com limites por tenant |
| NFR-10 | Dependência de IA indisponível não impede caminho de pagamento; falha segura de autorização |
| NFR-11 | Dados financeiros e pessoais minimizados e segregados; retenção definida com jurídico |

## Jornada principal

Integrador cria pagamento com chave idempotente → API valida identidade e regra → registra ordem/outbox → worker chama PSP → estado é atualizado por resposta verificada ou reconciliação → ledger recebe evento confirmado → webhook notifica → dashboard e conciliação conferem valores → auditor verifica evidência. Estado `Unknown` é visível e operacionalmente tratado.
