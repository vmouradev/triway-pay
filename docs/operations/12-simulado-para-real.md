# Do simulado para o real

O Triway Pay sobe, por padrão, **tudo simulado** e funcional em Development: PSP, Pix, login do lojista, chaves e brokers locais. Cada peça simulada fica atrás de uma interface ou de uma chave de configuração, para a troca ser uma mudança de configuração mais um adaptador, e não uma reescrita.

Fora de Development o Host **recusa iniciar** enquanto houver componente simulado ativo (ADR-032, `ProductionGuard`). A mensagem de erro lista cada componente, a chave e a correção. Isso é de propósito: o simulado nunca vai para produção por engano.

## Matriz

| Peça | Simulado (padrão) | Como passar para o real | O que existe e o que falta |
| --- | --- | --- | --- |
| PSP | `Psp:Mode=Fake` com `Psp:Provider=LocalPsp` (simulador em `tools/Triway.Pay.LocalPsp`; o resultado depende dos centavos do valor) | Registrar um `IPaymentProvider` e um `IPaymentAccountResolver` do PSP contratado e remover `Psp:Mode=Fake` | Modelo HTTP em `Connect.HttpPsp` e suíte de conformidade prontos ([guia](10-integrando-um-psp.md)). **Falta** o mapeamento do PSP escolhido e a homologação. |
| Código Pix do checkout | `Checkout:PixPayload=Simulated` (BR Code com CRC válido e chave `simulado@triway.invalid`, que não resolve em nenhum banco). Só permitido em Development com `Psp:Mode=Fake` | `Checkout:PixPayload=Reference`: a página exibe a referência devolvida pelo PSP como código copia e cola | O PSP real precisa devolver o payload Pix como referência da criação. Se ele devolver outra coisa, registre um `ICheckoutPixPayload` próprio. |
| Nome do lojista no checkout | `Checkout:MerchantName` (opcional); sem ele, "Loja" mais um código curto derivado do tenant | Definir o nome real | **Falta** um campo de nome no cadastro do lojista; hoje o nome é uma configuração única. |
| Link do checkout | `Checkout:Enabled`, `Checkout:PublicBaseUrl`, `Checkout:SigningKey`, `Checkout:TokenMinutes` | Base pública HTTPS e chave de 32 bytes de um cofre | Pronto. O botão "Simular pagamento do cliente" só existe em Development com o simulador. |
| Login do lojista | `App:LocalDev` (usuário e tenant de desenvolvimento) | Implementar `IUserAuthenticator` com IdP (OIDC) e MFA e desligar `App:LocalDev` | **Não há** adaptador real neste repositório. |
| Chave de auditoria | `Lab:AuditKey` | Implementar `IAuditCommitmentKey` apoiado em KMS ou HSM | **Não há** adaptador real. |
| KEK dos webhooks | `Lab:WebhookKek` | `Webhooks:Vault:Address` e `Webhooks:Vault:KeyName` mais `VAULT_TOKEN`, ou outro KMS | Adaptador do Vault pronto (`Webhooks.Vault`). |
| Proteção de dados | Anel de chaves efêmero | Persistir o anel de chaves em armazenamento compartilhado e protegido | **Falta** configurar. |
| Fila de ingestão | Desligada (`PaymentIngest:Journal:Enabled`) | Redpanda/Kafka (`Provider=Kafka`) ou NATS, em `Spill` ou `Primary` | Pronto e testado. Ver [escala](07-escala-100k.md) e [Redpanda R3](09-redpanda-r3.md). |
| Telemetria | Desligada | `OTEL_EXPORTER_OTLP_ENDPOINT` | Pronto. Ver [observabilidade](08-observabilidade.md). |
| Caches de leitura e credencial | Desligados | `PaymentRead:CacheSeconds`, `Credentials:CacheSeconds` | Pronto. Cada um tem custo de consistência documentado em [escala](07-escala-100k.md). |

## Roteiro para o primeiro ambiente real

1. Escolha o PSP e siga o [guia de integração](10-integrando-um-psp.md) até a suíte de conformidade passar.
2. Configure IdP, KMS/HSM e Vault e implemente os dois adaptadores que faltam (`IUserAuthenticator`, `IAuditCommitmentKey`).
3. Troque as chaves da matriz e suba em Production: o `ProductionGuard` diz o que ainda está simulado.
4. Valide a homologação do PSP, a conciliação e o webhook do fornecedor num ambiente de teste do próprio PSP antes de qualquer valor real.
5. Comece com poucos lojistas e teto de valor (ver [prontidão para produção](03-production-readiness.md)).

## O que a simulação garante e o que não garante

Garante o comportamento do **sistema** diante de cada resultado possível do PSP (capturado, recusado, pendente, tempo esgotado), incluindo recuperação, idempotência e conciliação. Não garante o comportamento do **PSP real**: prazos, formatos, webhooks fora de ordem, limites e custos só se conhecem na homologação.
