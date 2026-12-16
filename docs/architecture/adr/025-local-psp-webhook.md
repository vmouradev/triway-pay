# ADR-025 — Webhook de entrada do PSP local

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

**Proposta para revisão humana** · Specs 004 e 011 · ADRs 006, 010, 012, 023 e 024

## Decisão

O Host mapeia `POST /v1/psp/webhooks/localpsp` apenas em Development com o modo Fake já exigido, provedor LocalPsp, `App:LocalDev=true` e `Webhook:Secret` configurado com pelo menos 32 caracteres. Host e emissor rejeitam configuração ativa com segredo curto sem exibir o valor. A rota pertence à composição local e está em `x-development-paths` no OpenAPI. O contrato público de `MapTriwayPayApi` continua exigindo Bearer e escopo.

A identidade autenticada aqui é a do simulador. Como exceção à derivação direta do tenant da identidade, o Host verifica a assinatura e resolve a conta pelo mesmo mapeamento de `DevelopmentAccounts` aplicado aos tenants ativos. O seletor `X-Local-Account` do simulador passa a usar o ID estável da conta já registrado na tentativa. Reinicie o simulador com base descartável limpa ao trocar de versão. O custo de percorrer os tenants é aceitável apenas nesta demonstração.

O simulador assina o timestamp Unix em segundos, um ponto e os bytes exatos do JSON com HMAC-SHA256 e chave de teste em UTF-8, distinta do Bearer e das chaves de saída. O Host limita a leitura a 4096 bytes mais um byte de detecção, aceita diferença de até 300 segundos e compara os 32 bytes em tempo constante. O JSON estrito só admite `eventId`, `type` igual a `payment.updated`, `accountId` e `externalReference`. Não aceita tenant ou estado.

A consulta exige tenant ativo, conta e chave originais. A chave primária de `provider_events` reserva o par provedor e UUID antes da consulta. Conta ou tentativa desconhecida, duplicata e sucesso recebem o mesmo 204 vazio. Apenas o resultado de Query pode atualizar a tentativa aberta pelo processador existente, com controle de versão, transição, outbox e lançamento de captura. O aviso não inicia pagamento nem estorno.

## Falhas e limites

- Confirmação e finais 03 e 04 enfileiram avisos em memória. A fila sequencial comporta 1000 eventos e descarta o mais antigo quando cheia (`DropOldest`). Cada entrega usa até três tentativas com espera de 100 e 200 ms. A duplicação opcional repete o mesmo evento. Uma exceção inesperada interrompe apenas o evento atual e gera uma mensagem fixa sem dados da entrega.
- Uma reserva impede consultas simultâneas pelo mesmo evento. O Host mantém o recibo para `Processed` ou `AlreadyProcessed`. Em exceção ou outro resultado, registra a falha, tenta apagar o recibo pelo par provedor e UUID com prazo independente e devolve 503, assim como em falha antes da reserva. A reentrega do mesmo evento pode então repetir a consulta idempotente na conta original. Não há novo envio ao PSP.
- Guardar somente provedor, UUID e instante pelo restante da demonstração. Descartar a base ao fim da sessão. Em bases de teste reutilizadas, a limpeza manual pode remover recibos com mais de 24 horas. Reverter primeiro o Host e só então desfazer a migração, que descarta a deduplicação. Antes de reativar, trocar o segredo e reiniciar o simulador.
- HTTP em loopback sem TLS, sem proxy ou redirects no emissor. A chave compartilhada permite induzir consultas em qualquer conta sintética e consumir recursos. Há diferenças de tempo possíveis mesmo com respostas neutras. Não expor o Host ou o simulador. A integração real precisa de autenticação, rotação, limites, retenção e homologação próprios.

## Limites aceitos após a revisão independente

- A fila não é durável. Descarte, reinício, queda após a reserva ou falha ao liberar o recibo podem exigir recuperação periódica. A rota exige a configuração que registra `LocalPaymentDispatch`. O worker recupera apenas tentativas abertas do tenant sintético local ativo. A busca por conta ainda percorre os tenants ativos.
- A reconsulta disparada pelo aviso usa um prazo próprio de 30 segundos, desacoplado do cancelamento da requisição do remetente.

## Ajustes após a revisão do endurecimento

- O cliente do simulador espera 35 s, acima do prazo de 30 s da reconsulta do Host, para não reenviar um aviso enquanto a primeira reconsulta ainda roda (a duplicata receberia 204 e o aviso se perderia se a primeira falhasse).
- Falha ao liberar o recibo não esconde o erro original: é registrada como `payment.webhook.release_failed` e a exceção original é propagada; o recibo permanece e a recuperação de tentativas abertas cobre.
- O descarte da fila cheia do simulador (descarta o mais antigo) agora é escrito no erro padrão. As três tentativas com 100 e 200 ms cobrem só cerca de 300 ms de indisponibilidade do Host; falhas mais longas dependem da recuperação.
- Aceitos: o segredo mínimo conta caracteres, não entropia; com `LocalDev=false` a rota simplesmente não existe (404) sem aviso de configuração.
