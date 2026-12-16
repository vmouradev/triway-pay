# VAEP — Verifiable AI Execution Protocol (proposta interna)

Objetivo: autorizar e auditar ações de agentes sem confiar na decisão do modelo. Nome e novidade científica não verificados. Inspirado em menor privilégio, autorização de capacidade e trilha criptográfica. Não implementar protocolo de assinatura próprio; usar bibliotecas/formatos revisados.

R0/R1: somente leitura. R3: primeiro em simulação; escrita real apenas após threat model, testes e aprovação específica.

## Intenção e recibo

`ExecutionIntent`: intentId, authenticatedActor, tenantId, action, targetId, canonicalParameters, contextBundleId/digest, policyVersion, createdAt, expiry, nonce. O agente sugere, serviço confiável resolve identidade e parâmetros reais. `AuthorizationReceipt`: intentDigest, actor, tenant, audience, action, target, decision, approvals, policyVersion, expiresAt, nonce, keyId, signature. Aprovação humana vinculada ao digest exato, não ao texto de explicação. Chave fora do LLM.

## Fluxo

1. Receber intenção, validar schema, identidade e escopo; carregar objeto e estado atual via serviço autorizado.
2. Aplicar política determinística (limite, tenant, cargo, ação, risco, estado); negar por padrão; exigir dupla aprovação quando política indicar.
3. Emitir recibo assinado de curta duração; registrar autorização e evidências. Aprovação não é garantia de execução.
4. Executor valida assinatura, audience, validade, nonce, digest, tenant, escopo atual e política vigente; revalida estado e limites financeiros. Consome nonce/idempotência atomicamente com solicitação local.
5. Se efeito PSP for incerto, usa fluxo normal de reconciliação; nunca reexecuta automaticamente com novo nonce. Registra resultado, decisão, política e referências em audit log/CryptoLedger.

## Aceite e residual

Rejeitar recibo alterado, expirado, reaproveitado, tenant/audience diferente, revogado, aprovação para parâmetros diferentes e mudança de estado. Testar concorrência de consumo, falha do KMS/policy engine, revogação após aprovação, acesso negado a ferramenta não listada. LLM comprometido pode produzir intenção enganosa; políticas, interface de aprovação com detalhes claros e limites reduzem impacto, mas não eliminam fraude/conluio. Nenhuma autorização depende de classificador ou LLM isoladamente.
