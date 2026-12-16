# ADR-023 — Chave de operação e consulta antes de reenviar nos adaptadores de PSP

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

**Proposta.** Pendente de ratificação humana, como os demais ADRs. Não escolhe o PSP (spec 011).

## Contexto

O contrato `IPaymentProvider` pressupõe uma chave de operação estável (`OperationKey`) por operação lógica, `Create` idempotente, `Query` por chave e por referência, e `Unknown` como resultado que nunca autoriza reenvio nem fallback. A verificação nas páginas oficiais ([comparação de PSPs](../../operations/04-psp-comparison.md)) mostrou que **nenhum provedor lido oferece, com certeza, criação idempotente com repetição do resultado e consulta pela mesma chave**: o Mercado Pago exige `X-Idempotency-Key`; Efí e Asaas só oferecem identificador do cliente (`txid`, `externalReference`) e consulta por ele, sem replay; o estorno parte do id do PSP em todos.

## Decisão

1. A `OperationKey` do Triway Pay é a **única fonte** do identificador do cliente enviado ao PSP (`X-Idempotency-Key`, `external_reference`, `externalReference`, `txid`, `code` ou o campo equivalente do provedor escolhido). O adaptador mapeia, nunca gera outra chave.
2. Cada adaptador implementa **consultar antes de reenviar**: antes de qualquer reenvio de `Create` ou `Refund` após erro, timeout ou resposta duplicada, consulta o PSP pela chave do cliente. Se existir, devolve o resultado existente; só reenvia se o PSP confirmar a ausência definitiva.
3. Erro de duplicidade do PSP (por exemplo `txid_duplicado`, `devolucao_id_duplicado`) é traduzido para "já existe, consultar", **nunca** para falha nem para novo envio.
4. Sem confirmação definitiva o adaptador devolve `Unknown`. Não há fallback para outro PSP nem novo envio automático (AGENTS.md).
5. O estorno localiza o pagamento do PSP pela chave do cliente da captura e só então usa o id do PSP; a chave do estorno é outra `OperationKey`, também mapeada ao identificador do cliente da devolução.
6. A suíte `PaymentProviderContractTests` é o critério de aceite: o adaptador só é aceito se passar nela contra o sandbox do provedor, incluindo repetição da mesma chave e chave com valor diferente.

## Consequências

- Provedor sem idempotência de criação fica elegível, porém exige mais testes de homologação de repetição e de timeout, e a janela de consulta (por exemplo 3 meses de busca no Mercado Pago) vira limite documentado do adaptador.
- A escolha do PSP deve pesar quanto cada um atende 1 a 6 sem lógica extra.
- Nenhuma mudança de código nesta etapa.

## Alternativas

- **Gerar chave própria por adaptador:** duplica o conceito, quebra a correspondência com a consulta e a conciliação.
- **Repetir o `Create` e aceitar duplicidade:** viola idempotência de dinheiro.
- **Fallback para outro PSP em incerteza:** proibido pelo AGENTS.md.

## Riscos

Limites de comprimento e alfabeto do identificador do cliente variam por provedor (por exemplo 64 caracteres no Mercado Pago, 52 no `code` do Pagar.me): a `OperationKey` pode precisar de codificação determinística e testada por adaptador. Não verificado: comportamento real de repetição em cada sandbox.
