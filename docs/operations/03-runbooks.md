# Runbooks de operação

Procedimentos para os incidentes que o código já sabe sinalizar. Escritos a partir das rotas e regras da `main`; **não foram ensaiados em produção** (não existe produção) e dependem do que cada ADR lista como pendente. Nenhuma ação aqui deve ser feita por agente automatizado sem aprovação humana (AGENTS.md).

Convenções: rotas sob `/v1`; credenciais com os escopos citados; nunca registre segredos (`whsec_…`, tokens) em chamados, logs ou chats.

## 1. Evento morto no outbox (`dead`)

**Sinal:** evento com status `dead` após as tentativas de entrega do outbox (ADR-008). Hoje não há alerta automático; a checagem é manual ou por consulta.

1. Com credencial da plataforma (escopo `ops:outbox:read`, tenant da plataforma, ADR-012): `GET /v1/ops/tenants/{tenantId}/outbox/dead` (só metadados, sem payload).
2. Descubra a causa antes de reenviar (consumidor fora do ar, tipo de evento inválido). Reenviar sem corrigir a causa só gasta o limite.
3. Reenvio: `POST /v1/ops/tenants/{tenantId}/outbox/{eventId}/replay` (escopo `ops:outbox:write`) com `reason` de 1 a 200 caracteres, uma linha, sem caracteres de controle. O motivo e o operador ficam em `outbox_replays`, na mesma transação.
4. Limite: **5 reenvios por evento**. Ao atingir, não force: abra investigação (o evento tem defeito, não só falha transitória).
5. Pós: confirme que o evento saiu de `dead` e foi consumido. Sem confirmação, não repita.

**Riscos conhecidos:** operador lê metadados de qualquer tenant (leitura ainda sem trilha persistente); sem MFA nem aprovação em dois passos (ADR-012).

## 2. Endpoint de webhook desativado automaticamente

**Sinal:** evento `WebhookEndpointDisabled` recebido em **outro** endpoint ativo do tenant, ou `enabled: false` com `disabledReason` em `GET /v1/webhook-endpoints/{id}` (ADR-013). Critério: 10 falhas terminais seguidas e nenhuma entrega bem-sucedida há 5 dias ou mais.

1. Leia o endpoint (`webhooks:read`) e as entregas: `GET /v1/webhook-endpoints/{id}/deliveries?state=failed`.
2. Corrija o destino (URL fora do ar, certificado, firewall). O destino precisa passar na política anti-SSRF (ADR-007): `https`, IP público.
3. Reative: `POST /v1/webhook-endpoints/{id}/enable` (`webhooks:write`). Reativar não apaga entregas antigas.
4. Reenvie o que importa, uma entrega por vez: `POST /v1/webhook-endpoints/{id}/deliveries/{deliveryId}/redeliver` (limite de 10 reenvios por entrega; 409 se o endpoint estiver desativado).
5. Se falhar de novo 10 vezes, o endpoint se desativa outra vez; investigue em vez de repetir.

**Atenção:** a janela de 5 dias conta da primeira falha da sequência (ADR-013); um endpoint pouco usado pode desativar mais cedo do que o lojista espera.

## 3. Suspeita de vazamento de segredo de webhook

**Sinal:** `whsec_…` exposto, ou assinaturas inesperadas aceitas do lado do lojista.

1. Rotacione: `POST /v1/webhook-endpoints/{id}/secrets` (`webhooks:write`). O segredo novo aparece **uma única vez** na resposta (`Cache-Control: no-store`); entregue ao lojista por canal seguro.
2. O segredo antigo continua válido durante a sobreposição (mínimo 24 h, teto de 7 dias, no máximo 5 chaves válidas por endpoint) para o lojista trocar sem perder eventos.
3. **Vazamento confirmado:** aposente já o antigo, aceitando que entregas assinadas só com ele deixam de validar no lojista: `DELETE /v1/webhook-endpoints/{id}/secrets/{keyId}?immediate=true`.
4. Sem vazamento confirmado, aposente sem `immediate` e respeite a sobreposição.
5. Registre quem, quando e por quê. O motivo de operador não é armazenado pelas rotas de webhook (somente no outbox, caso 1).

## 4. Vault (KEK) indisponível

**Sinal:** criação ou rotação de segredo respondem `503`; entregas de webhook deixam de assinar.

1. Verifique o serviço (`/v1/sys/health`), o token (`VAULT_TOKEN`, expirado ou revogado) e a chave Transit (`Webhooks:Vault:KeyName`, existe e não foi deletada).
2. Não tente contornar com outra chave: os segredos são cifrados (AES-256-GCM) com DEK embrulhada pelo KEK, com contexto `tenant:<N>/endpoint:<N>`. Sem o KEK, o segredo não é recuperável.
3. Restaurado o Vault, as entregas pendentes seguem o ciclo normal de retentativa (janela de 24 h, ADR-009). Entregas esgotadas podem ser reenviadas (caso 2, passo 4).
4. **Chave Transit apagada ou perdida:** os segredos cifrados ficam irrecuperáveis. Rotacione o segredo de **todos** os endpoints afetados (caso 3).

**Limitação:** o ambiente local usa Vault em modo dev (memória, token root); reiniciá-lo perde a chave. Não é topologia de produção (docs/operations/02-vault-local.md).

## 5. Tenant suspenso (403)

**Sinal:** cliente recebe `403` com `tenant_suspended` (ADR-011) em qualquer escrita.

1. Confirme o status do tenant com o responsável pela conta; a suspensão não é automática.
2. A reativação é uma decisão de negócio/contrato, não de suporte técnico. Não mexa no banco para "destravar".

## 6. Decisão de conciliação recusada ou ajuste divergente do razão

**Sinal:** `POST /v1/reconciliation/cases/{id}/decisions` responde `422` com `AdjustmentOverLimit`, `AdjustmentCurrencyMismatch`, `AdjustmentAboveLineAmount` ou `AdjustmentLineAmountOutOfRange`, ou `409` com `LineAlreadyAdjusted`; ou a verificação de ajustes lista casos (ADR-029).

1. `422 AdjustmentOverLimit`: o valor absoluto do ajuste excede `Reconciliation:Adjustment:MaxMinor` (padrão 10000 unidades mínimas; inteiro de 1 a 10000000, valor inválido impede o Host de iniciar). Nada foi gravado. Não há segundo aprovador: escale fora do sistema (contador) e, se a política mudar, ajuste a configuração e reinicie. Não eleve o limite só para passar uma decisão.
1a. Demais `422`: moeda diferente da do razão do tenant (ou não suportada), valor absoluto acima do da linha do extrato, ou soma da linha fora do intervalo de int64. Nada é gravado e o caso continua em revisão: corrija o pedido (o sinal do ajuste é do operador e não é verificado contra o razão) ou rejeite o caso.
2. `409 LineAlreadyAdjusted`: a mesma linha (tenant, provedor, referência, moeda e valor) já foi ajustada por outro caso, possivelmente em outro extrato. O caso continua em revisão. Confirme o duplicado e **rejeite** este caso; se não for duplicado de fato (critério aproximado, ADR-029), escale, pois o sistema não tem exceção.
3. Verificação: `CaptureLedgerReconciliation.ListMismatchedReconciliationAdjustmentCaseIdsAsync(tenant)` lista aprovações sem exatamente um lançamento balanceado nas contas esperadas e rejeições com lançamento. Aprovações anteriores ao ADR-029 aparecem como sem lançamento (sem backfill). Correção é por lançamento compensatório novo, nunca por edição: o razão e o histórico são imutáveis.
4. A decisão não move dinheiro real nem chama o PSP; só escreve o razão interno do projeto de demonstração.

## 7. Suspeita de vazamento de credencial de API

**Sinal:** `tpk_…` exposto, ou uso inesperado da credencial.

1. Com uma credencial do mesmo tenant que tenha `credentials:manage`: `POST /v1/credentials/{clientId}/rotate` (ADR-030). O token novo aparece **uma única vez** (`Cache-Control: no-store`). A antiga vale durante a graça (`graceHours`, padrão 24).
2. **Vazamento confirmado:** use `{"graceHours": 0}` ou `POST /v1/credentials/{clientId}/revoke` para invalidar já. **Atenção: não há revogação em cascata.** Uma credencial vazada com `credentials:manage` pode ter emitido filhas que continuam válidas depois da revogação do pai: liste-as na auditoria (`api_client_audit`, campo de autor) e revogue cada uma. A rotação só alcança credenciais cujos escopos o chamador possui e respeita o limite de credenciais ativas (422); revogar libera vagas.
3. Se a credencial vazada tem `credentials:manage`, revogue também as emitidas por ela. Mantenha ao menos uma credencial com o escopo guardada em cofre, pois revogar a última encerra a gestão por API (a emissão volta ao canal interno).
4. Não há expiração automática: rotacione manualmente (recomendação de 90 dias, ADR-027). Sem interface no app.

## Não coberto ainda

Alerta de fila morta, métricas e traces (B13 parcial), falha de conexão com o PostgreSQL, indisponibilidade do PSP, backup e restauração. Cada um precisa de decisão de infraestrutura que o projeto ainda não tomou.

## HTTP 429

Respeite `Retry-After` em segundos e preserve a chave de idempotência nas escritas. `ExportConcurrencyLimit` indica vagas ocupadas. Para o limite geral, confira as [cotas por instância](../architecture/adr/028-general-rate-limit.md) e se o proxy concentra clientes em um IP. Os padrões por minuto são 600 por cliente, 60 por IP anônimo e 300 por IP do webhook. Alterações exigem reinício. As cotas não são compartilhadas entre réplicas.
