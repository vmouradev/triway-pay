# ADR-035 — Modelo HTTP v1 de PSP

Proposta para revisão humana. Complementa os ADRs 006, 023, 024, 025 e 032 e a spec 011.

## Contexto

Ao recuperar uma tentativa em Processing, o processador consulta a chave persistida e pode chamar Create novamente quando recebe Unknown. O contrato interno não distingue uma ausência definitiva de uma consulta indisponível. O modelo deve funcionar após reinício sem depender de um histórico local de chamadas.

## Decisão

O modo Http é explícito e exclusivo de Development. O Host registra uma conta sintética por configuração, vinculada ao tenant autorizado e à URL base. O padrão Fake e a seleção de LocalPsp continuam iguais. A porta IPaymentProvider e a API pública permanecem compatíveis.

O [protocolo modelo v1](../../operations/10-integrando-um-psp.md) consulta antes de cada escrita. Autoriza POST somente após ausência explícita da chave na mesma conta. O PSP deve arbitrar atomicamente chamadas concorrentes com a mesma chave e conferir o conteúdo. Uma duplicidade provoca nova consulta. Falha de comunicação ou confirmação insuficiente mantém Unknown. Sem fallback.

## Consequências

Há uma leitura extra mesmo na primeira escrita. Indisponibilidade da consulta pode impedir o envio. Um 404 comum, consistência eventual e expiração da chave impedem deduzir ausência. O fornecedor precisa comprovar a semântica no sandbox antes de qualquer uso. Mudança de URL muda a conta. Trocar o token por um de outra conta na mesma URL é proibido operacionalmente e não pode ser detectado pelo modelo.

A suíte IPaymentProviderContract substitui PaymentProviderContractTests como referência do ADR-023. Não há credencial de fornecedor, webhook real, despacho novo ou liberação para produção.
