# ADR-036 — Checkout Pix hospedado

Proposta para revisão humana no portfólio. Specs 001 e 006, ADRs 014, 024, 025, 027, 028 e 032.

## Decisão

Estender apenas a resposta 202 de criação da API v1 com a URI opcional `checkoutUrl`. O emissor recebe o tenant autenticado e o pagamento aceito. A configuração é explícita e desligada por padrão. Cada emissão tem prazo próprio, inclusive no replay. O contrato de consulta permanece igual.

O Host serve uma página Razor independente da sessão do app. A autoridade é a posse de um link de vida limitada. O formato v1 usa Base64URL do tenant e vencimento Unix em bytes de ordem de rede e HMAC-SHA256 sobre versão, finalidade, tenant, pagamento e vencimento. Comparação de tamanho fixo, falha uniforme antes da consulta, leitura por tenant e cota anônima. A assinatura fornece integridade. A URL contém material sensível e deve ficar fora dos registros. A rotação afeta todos os links.

O formulário local usa uma segunda assinatura com finalidade exclusiva e referência do PSP. Dispensa cookie de sessão ou de antiforgery. Apenas Development com LocalPsp permite confirmar uma tentativa pendente. O sandbox recebe a conta original, e o fluxo de atualização consulta a chave original. Somente o processador existente pode persistir a captura, com transição, ledger e outbox. Um resultado incerto nunca inicia outra cobrança.

## Dependência e limites

QRCoder 1.8.0 (MIT), fixado no Host, gera a matriz do QR. A saída Razor usa apenas coordenadas numéricas. O pacote preferido não estava no cache e o ambiente não alcançou o NuGet. A referência local é sintética. Não há BR Code real, consulta externa de nome do lojista ou nova persistência. Para reverter, desative o checkout e reinicie o Host. Veja o [procedimento de operação](../../operations/11-checkout.md).
