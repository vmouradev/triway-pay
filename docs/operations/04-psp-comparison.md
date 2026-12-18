# Comparação preliminar de PSPs para o piloto (spec 011)

Status: **rascunho para decisão humana**. Não escolhe o PSP. Pesquisa feita em 15/12/2026 em páginas oficiais públicas, sem login; o que não foi confirmado aparece como "não confirmado". Antes de decidir, confirmar tudo nas páginas oficiais, nos contratos e no sandbox de cada provedor. Nenhum preço, taxa ou prazo foi levantado.

## O que o Triway Pay exige de um adaptador

Vem do contrato `IPaymentProvider` e da suíte [`IPaymentProviderContract`](10-integrando-um-psp.md):

1. **Idempotência por operação lógica**: repetir `Create` ou `Refund` com a mesma chave não duplica efeito.
2. **Consulta por chave de operação**, para resolver resultado incerto (`Unknown`) sem reenviar nem fazer fallback.
3. **Autenticidade do webhook** verificável.
4. **Sandbox** utilizável para homologação sem dinheiro real.
5. **Pix** e checkout hospedado (sem coletar PAN/CVV).

## Achados por provedor (segunda rodada, páginas oficiais)

"Não confirmado" significa que não apareceu nas páginas lidas; não prova que a função não exista.

| Critério | Mercado Pago | Pagar.me v5 | Asaas | Efí (Pix) |
|---|---|---|---|---|
| Criação idempotente por chave do cliente | Sim: `X-Idempotency-Key` obrigatório em `POST /v1/payments` | Não confirmado. `code` do pedido (até 52 caracteres) é identificador, não chave de idempotência | Não encontrado. `externalReference` é campo livre, sem garantia de unicidade | Parcial: `txid` definido pelo cliente em `PUT /v2/cob/:txid`; reuso devolve erro 409, sem replay do resultado |
| Consulta pelo identificador do cliente | Sim: `GET /v1/payments/search?external_reference=` (janela padrão de 3 meses, máximo de 12) | Não confirmado | Sim: `GET /v3/payments?externalReference=` | Sim: `GET /v2/cob/:txid` |
| Estorno idempotente | `X-Idempotency-Key` obrigatório; sem valor = total, com valor = parcial. Parcial em Pix não confirmado | Não confirmado | Sem chave do cliente nem idempotência; Pix aceita estornos parciais até o total | `PUT /v2/pix/:e2eId/devolucao/:id` com `id` do cliente; reuso gera erro `devolucao_id_duplicado`. Parcial não confirmado textualmente |
| Autenticidade do webhook | Não confirmado (`x-signature` citado em guia, formato não lido) | Não confirmado | `authToken` de 32 a 255 caracteres; nome do cabeçalho não confirmado; sem HMAC, mTLS ou IP nas páginas lidas | mTLS obrigatório (cadeia pública da Efí), validação opcional por IP, HMAC é valor da URL e não assinatura; até 9 reenvios |
| Sandbox | Credenciais de teste; simulação de Pix não confirmada | Simulador de Pix: valor até R$ 500 aprova sozinho, acima falha | `api-sandbox.asaas.com`; endpoint de confirmar cobrança no sandbox | Homologação própria: cobrança de R$ 0,01 a R$ 10,00 confirma por webhook; acima disso fica ativa |

## Leitura para o Triway Pay

- Nenhum dos quatro oferece, com o que foi lido, exatamente o contrato do `IPaymentProvider` (criar de forma idempotente por chave do cliente e depois consultar por essa mesma chave). O Mercado Pago chega mais perto: idempotência obrigatória na criação e no estorno, e busca por `external_reference`.
- Efí e Asaas oferecem consulta por identificador do cliente, mas não replay idempotente: o adaptador teria de consultar antes de recriar e tratar o erro de duplicidade (`txid_duplicado`) como "já existe, consultar", nunca como falha.
- Nos quatro, o estorno parte do id do PSP; o adaptador precisa localizar o pagamento pela chave do cliente antes.
- A Efí exige certificado em todas as chamadas e mTLS no webhook: custo operacional maior, a pesar na decisão.
- Pagar.me ficou com várias lacunas de leitura, não necessariamente de funcionalidade.
- Consequência de desenho a registrar em ADR quando o PSP for escolhido: a chave de operação do Triway Pay deve ser enviada ao PSP como identificador do cliente (`external_reference`, `externalReference`, `txid` ou `code`) e o adaptador deve seguir "consultar antes de reenviar".

## Perguntas em aberto (humanas)

1. Qual parceiro/software house do piloto e qual PSP ele já usa? (A visão prevê PSP já contratado pelo cliente.)
2. Primeira integração limitada a Pix ou também checkout hospedado?
3. Há restrição contratual ou de custo para abrir conta sandbox?

## Fontes

- Mercado Pago: [Pix no Payment Brick](https://www.mercadopago.com.br/developers/pt/docs/checkout-bricks/payment-brick/payment-submission/pix), [chave de idempotência obrigatória](https://www.mercadopago.com.ar/developers/pt/news/2023/01/04/Idempotency-key-usage-will-be-mandatory)
- Asaas: [sandbox](https://docs.asaas.com/docs/sandbox), [webhooks](https://docs.asaas.com/docs/receba-eventos-do-asaas-no-seu-endpoint-de-webhook), [FAQ de webhooks](https://docs.asaas.com/docs/webhooks-faq), [eventos de crédito Pix](https://docs.asaas.com/docs/eventos-para-créditos-pix)
- Efí: [webhooks Pix](https://dev.efipay.com.br/en/docs/api-pix/webhooks/), [credenciais e certificado](https://dev.efipay.com.br/en/docs/api-pix/credenciais/), [envio de Pix](https://dev.efipay.com.br/en/docs/api-pix/envio-pagamento-pix/)
- Pagar.me: [criar pedido](https://docs.pagar.me/reference/criar-pedido-2.md), [webhooks](https://docs.pagar.me/docs/webhooks.md), [simulador de Pix](https://docs.pagar.me/docs/simulador-pix.md)
- Mercado Pago (referência): [criar pagamento](https://www.mercadopago.com.br/developers/pt/reference/online-payments/checkout-api-payments/create-payment/post), [buscar pagamentos](https://www.mercadopago.com.br/developers/pt/reference/online-payments/checkout-api-payments/search-payments/get), [estornar](https://www.mercadopago.com.br/developers/pt/reference/online-payments/checkout-api-payments/create-refund/post)
- Asaas (referência): [criar cobrança](https://docs.asaas.com/reference/criar-nova-cobranca.md), [listar cobranças](https://docs.asaas.com/reference/listar-cobrancas.md), [estornar](https://docs.asaas.com/reference/estornar-cobranca.md), [criar webhook](https://docs.asaas.com/reference/criar-novo-webhook.md), [confirmar no sandbox](https://docs.asaas.com/reference/confirmar-pagamento.md)
- Efí: [cobranças imediatas](https://dev.efipay.com.br/docs/api-pix/cobrancas-imediatas), [gestão de Pix](https://dev.efipay.com.br/docs/api-pix/gestao-de-pix)
