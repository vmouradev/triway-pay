# Registro de decisões abertas

Não bloquear o sandbox por decisões comerciais futuras; bloquear produção quando aplicável.

| ID | Decisão | Default proposto | Evidência necessária | Gate |
|---|---|---|---|---|
| D-01 | Reuso do repositório atual | Preservar histórico | Inventário, licença, build, tests | Sprint 0 |
| D-02 | Nome e marca | Triway Pay provisório | Busca INPI, domínios, análise jurídica | lançamento |
| D-03 | Licença | Não alterar até revisão | Licenças atuais, autoria, estratégia Open Core | publicação |
| D-04 | PSP inicial | Fake primeiro | Comparar sandbox, Pix, webhooks, idempotência e contrato | R1/R2 |
| D-05 | Modelo de fluxo de dinheiro | Não custodial, PSP contratado | Parecer jurídico e contratos | R2 |
| D-06 | Infraestrutura | Compose local, cloud mínima depois | Orçamento, região, risco e backup | R1 |
| D-07 | Retenção e dados pessoais | Minimização | Inventário LGPD, base legal, prazos | R1 |
| D-08 | LLM e provedor | Interface substituível, read-only | DPA, residência, custo, avaliação | IA real |
| D-09 | Algoritmos e chaves | SHA-256 + assinatura via KMS | revisão criptográfica, formato canônico | CryptoLedger |
| D-10 | Limites de estorno/risco | config restritiva | política do cliente e segregação de funções | R2 |
| D-11 | SLO e suporte | metas piloto | dados de carga, capacidade de plantão | contrato |
| D-12 | Horas de dedicação | 20 h/semana hipótese | disponibilidade real do fundador | planejamento |

Formato para fechar: data, decisor, opções, evidências, impacto, ADR vinculado e revisão necessária.
