# SRE, observabilidade e runbooks

SLIs: disponibilidade da API (requisições válidas bem-sucedidas/total elegível), latência de aceitação, taxa de erros, tempo confirmação PSP, idade de Unknown/outbox/fila/DLQ, divergências, atraso de checkpoint, falhas de verificação, erros de autorização e custo/latência IA. Não misturar recusa financeira legítima com erro técnico. Não colocar PII em labels de alta cardinalidade. CorrelationId/traceId vinculam jornada sem expor dados.

Metas piloto: SLO 99,9% API mensal (definir janela/exclusões), RPO <=15min, RTO <=4h; medir antes de contrato. Alertas por sintomas e consumo de error budget; estabelecer contato/plantão real e horário de suporte. Nenhum compromisso 24/7 sem capacidade.

| Incidente | Ação inicial | Recuperação e evidência |
|---|---|---|
| PSP indisponível/timeout | abrir incidente, breaker, suspender tentativas incertas | consultar PSP por referência, reconciliar, retomar elegíveis; sem fallback cego |
| Fila acumulada | checar idade e capacidade, pausar replay indiscriminado | escalar após diagnóstico, dedup, validar backlog |
| Divergência contábil | bloquear ajustes automáticos, preservar dados | reconciliar fontes, aprovar journal compensatório |
| Prova inválida | isolar área afetada, congelar publicação, preservar checkpoints | auditor independente, validar testemunha/chaves, reconstituir sem sobrescrever |
| Chave comprometida | revogar e restringir acesso, preservar evidência | rotação, publicar histórico de confiança e revisar intervalo |
| Vazamento/tenant | conter acesso e revogar credenciais, acionar segurança/jurídico | determinar impacto e comunicação aplicável, remediar e retestar |
| IA suspeita | desabilitar ferramentas/IA, manter caminho financeiro | revisar bundle, política e corpus; reavaliar antes de reativar |
| Perda DB | declarar incidente, impedir operações inconsistentes | restore testado, reconciliação de efeitos PSP posteriores ao backup |

Formato de incidente: ID, severidade, início UTC, impacto, responsável, evidências, ações, recuperação, comunicação, causa contribuidora, tarefas pós-incidente. Exercício de mesa e restore periódico. Não deletar evidências, não divulgar dados sensíveis.
