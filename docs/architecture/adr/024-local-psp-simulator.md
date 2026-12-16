# ADR-024 — Simulador local e adaptador HTTP de PSP

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

**Proposta para revisão humana** · Spec 011 · ADRs 006 e 023

## Finalidade

Exercitar o contrato de pagamento e estorno com falhas HTTP reproduzíveis, sem escolher fornecedor. A simulação não constitui integração real, sandbox de fornecedor ou homologação.

## Decisão

O executável independente em `tools` aceita apenas Development e Kestrel HTTP em 127.0.0.1. Usa um Bearer de teste compartilhado. Sem configuração gera um token efêmero que não exibe. A porta pode variar. O Host mantém a proteção existente `Development` com `Psp:Mode=Fake`. A seleção `Psp:Provider` usa Fake por padrão e admite LocalPsp. Apenas a composição em src conhece o adaptador. O cliente aponta para o loopback IPv4, sem proxy, cookies ou redirecionamento.

Cada conta usa a chave original em `Idempotency-Key` e `externalReference`. O POST de estorno usa o ID da captura e uma chave nova. Cada POST tem replay do resultado inicial. A consulta mostra o estado atual. Conflito de conteúdo retorna 422. Duplicidade de referência (409), resposta ilegível, erro de transporte ou 5xx levam a uma consulta pela mesma chave. Sem confirmação, o resultado é Unknown. Mesmo uma chamada posterior com essa chave incerta só consulta. Cancelamento do chamador é propagado. Não há fallback.

O Host deriva o escopo de simulação da conta do tenant e o transmite em `X-Local-Account`. Esse seletor só distingue cenários dentro do simulador compartilhado. Qualquer detentor do Bearer de teste controla todas as contas sintéticas. A API continua exigindo identidade e escopo de escrita.

Com LocalPsp e `App:LocalDev`, o Host processa até 20 pagamentos Created do tenant sintético ativo por ciclo de três segundos. A API continua respondendo 202. O processador existente consulta tentativas abertas após um minuto, na conta original. O app continua apenas lendo.

## Limites e riscos

- Somente BRL, valores inteiros positivos em centavos, sem arredondamento. Sem rede Pix, liquidação, checkout, webhooks de PSP, PAN ou CVV.
- HTTP local sem TLS. Usar banco descartável, dados sintéticos e tokens aleatórios. Não expor por túnel ou proxy. O Host pode enviar webhooks para destinos cadastrados.
- Estado, chaves e reservas em memória sem expiração. Reiniciar o simulador perde os efeitos. Reiniciar o Host troca as contas efêmeras e pode deixar tentativas antigas sem resolução. Usar uma base limpa em cada demonstração.
- O cenário 04 registra uma recusa consultável, sem débito. Um 404 isolado não prova recusa. A recuperação em lote pode atrasar com muitas tentativas abertas.
- A [demonstração local](../../operations/04-app-local.md) e os testes de contrato não validam idempotência, segurança nem disponibilidade de um fornecedor.
