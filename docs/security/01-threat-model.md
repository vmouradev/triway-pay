# Threat Model — STRIDE e ameaças de IA

Ativos: dinheiro do cliente no PSP, integridade de ordens/journals, credenciais, PII, disponibilidade, provas, corpus IA e reputação. Atores: usuário externo, lojista malicioso, operador privilegiado, serviço comprometido, PSP, agente/LLM manipulado. Fronteiras: internet/API, API/DB, broker/workers, PSP/webhooks, IA/modelo, KMS/testemunha, CI/CD/produção. Escopo: ambientes próprios/autorizados.

| ID | Ameaça | Controle principal | Evidência requerida | Residual |
|---|---|---|---|---|
| T01 | Identidade/API key roubada | escopos, rotação, MFA admin, limites | revogação e acesso negado | abuso antes da revogação |
| T02 | Acesso cross-tenant | autorização objeto + tenant, RLS opcional | testes negativos API/cache/queue/RAG | falha de configuração |
| T03 | Duplicação/replay financeiro | idempotência persistente, consulta PSP | testes concorrentes e de crash | provedor sem garantia |
| T04 | Webhook falso ou atrasado | autenticação PSP, assinatura, dedup, versão | contrato e replay sintético | comprometimento PSP |
| T05 | Adulteração de journal | append-only, checkpoints testemunhados | verificador detecta alteração | janela pré-checkpoint |
| T06 | Chave de assinatura comprometida | KMS, segregação, rotação, revogação | simulação de revogação | assinatura indevida pré-detecção |
| T07 | Bots/abuso automatizado inclusive IA | quotas, WAF, sinais comportamentais | carga controlada, falsos positivos | adaptação adversária |
| T08 | Injeção de prompt direta/indireta | dados não confiáveis, ACL, tool gateway | nenhuma escrita não autorizada | conteúdo enganoso |
| T09 | Exfiltração via LLM ou tools | minimização, egress, DLP e allowlist | canários sintéticos | inferência indireta |
| T10 | Envenenamento de documentos | proveniência, revisão, versionamento | rollback do corpus | fonte legítima comprometida |
| T11 | SSRF em webhook/documento | destinos allowlist/validação egress | testes internos autorizados | mudança DNS |
| T12 | Supply chain/CI | dependências fixadas, scans, revisão, credenciais curtas | SBOM e logs de pipeline | vulnerabilidade zero-day |
| T13 | DDoS/custo de IA | limites, circuit breaker, orçamento | teste de saturação | ataque superior à capacidade |
| T14 | Abuso interno/estorno | segregação, aprovação, auditoria | testes de workflow | conluio |
| T15 | Backup comprometido | criptografia, conta distinta, restore | exercício de restauração | perda antes do RPO |

Classificar probabilidade/impacto 1–5 por ambiente, atribuir responsável, prazo e aceitação residual. Críticos não seguem para produção. Não prometer identificar com certeza se ataque foi gerado por IA; defender comportamento observável. Atualizar threat model a cada nova superfície e incidente.
