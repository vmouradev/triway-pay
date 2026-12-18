# Modelo de domínio e regras financeiras

## Contextos delimitados

Payments: PaymentOrder, PaymentAttempt, Refund. Ledger: Journal, LedgerEntry, Account. Merchant: Tenant, Merchant, ProviderAccount. Reconciliation: Statement, StatementLine, Match, Discrepancy. Trust: AuditEvent, Checkpoint, Proof. Risk: RiskAssessment. AI: ContextBundle, ExecutionIntent, AuthorizationReceipt. Comunicação por contratos e eventos, não entidades compartilhadas.

## Objetos de valor

Money(amountMinor: int64, currency: ISO 4217); inicialmente BRL. Valores de pagamento positivos e limitados por política; taxas/ajustes têm tipo explícito. Validar overflow e escala, arredondar por política de negócio, não por conveniência. TenantId, PaymentId, ProviderReference, IdempotencyKey, CorrelationId. IDs não conferem autorização.

## Estados

```mermaid
stateDiagram-v2
    [*] --> Created
    Created --> Processing
    Processing --> Pending
    Processing --> Authorized
    Processing --> Captured
    Processing --> Declined
    Processing --> Unknown
    Processing --> Expired: PSP informa expiração
    Processing --> Cancelled: PSP informa cancelamento
    Pending --> Captured
    Pending --> Declined
    Pending --> Unknown
    Pending --> Expired
    Authorized --> Captured
    Authorized --> Cancelled
    Unknown --> Captured: confirmação PSP
    Unknown --> Declined: confirmação PSP
    Unknown --> Pending: confirmação PSP
    Unknown --> Expired: confirmação PSP
    Unknown --> Cancelled: confirmação PSP
    Captured --> PartiallyRefunded
    Captured --> Refunded
    PartiallyRefunded --> Refunded
```

Diagrama simplificado: tentativas e refunds têm estados próprios, PSPs podem ter estados específicos mapeados explicitamente. Transições permitidas usam versão do agregado e regras; mensagem fora de ordem não regride captura. `Unknown` indica efeito externo incerto; consultar PSP com referência estável antes de novo envio. Autorização não é captura nem liquidação; chargebacks e disputas são objetos separados previstos em R3.

## Invariantes

- Uma chave idempotente por tenant/operação identifica um único pedido lógico; corpo diferente gera conflito.
- Uma tentativa em andamento ou incerta por pagamento; nova tentativa somente após confirmação de ausência de efeito ou recusa elegível e política PSP.
- Refund pendente ou confirmado reserva parte do valor capturado; soma não excede valor capturado. Timeout mantém reserva até esclarecer resultado.
- Journal balanceado por moeda e tenant; immutable por política operacional, sem `UPDATE` de lançamentos; correção cria journal inverso ou compensatório com referência.
- Toda alteração de estado guarda origem, motivo, tempo, versão e identificador do evento.
- Transições não dependem de texto produzido por LLM.

## Exemplo contábil ilustrativo (visão do lojista, validar com contador)

| Evento | Débito | Crédito | Centavos |
|---|---|---|---:|
| Captura | Recebíveis PSP | Vendas/clearing | 10000 |
| Taxa confirmada | Despesa de taxa | Recebíveis PSP | 300 |
| Liquidação | Banco do lojista | Recebíveis PSP | 9700 |

Total por journal deve balancear. Estorno e chargeback têm contabilização separada conforme situação de liquidação. Não confundir projeção contábil com fundos mantidos pelo gateway. Extrato confirma liquidação; captura não autoriza presumir recebimento bancário.
