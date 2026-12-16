# UX — portais e jornadas

Identidade provisória: Triway Pay, azul meia-noite e verde esmeralda, Engineered for Trust. Interface responsiva, contraste, navegação por teclado, foco visível e mensagens claras. Sem números fictícios apresentados como reais. Sandbox identificado em todas as telas.

| Tela | Função | Estados obrigatórios |
|---|---|---|
| Login/tenant | autenticação e seleção autorizada | carregando, expirado, negado |
| Overview | volume, aprovação, fila e PSP | vazio, indisponível, intervalo, atualizado em |
| Payments | lista/detalhe, filtro, timeline | pending, unknown, captured, declined, expired |
| Refund | solicitar e acompanhar | confirmação de valor, limite, autorização, pendência |
| Ledger | journals e entradas | débito/crédito, moeda, origem, compensação |
| Reconciliation | imports, matches e divergências | revisão, erro de arquivo, resolução auditada |
| Audit | prova, checkpoint e exportação | pendente de checkpoint, verificado, inválido |
| Developer | chaves, webhooks, OpenAPI | segredo mostrado uma vez, rotação, replay controlado |
| Copilot | consulta com fontes | falta de evidência, erro/limite, read-only |
| Security | alertas e histórico | severidade, responsável, evidência |

Jornada demo: criar Pix simulado → acompanhar estado e trace → simular timeout autorizado → confirmar estado sem duplicar → ver journal → verificar prova independente → receber webhook → conciliar extrato sintético. Não mostrar cartão real nem permitir payload arbitrário no demo. Checkout inicial redireciona para PSP hospedado quando integração real aprovada; não coletar PAN/CVV em formulário próprio.
