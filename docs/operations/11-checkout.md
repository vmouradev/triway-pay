# Checkout Pix hospedado

## Habilitar no laboratório

O checkout vem desligado. Siga o [guia do PSP local](04-app-local.md#pix-com-psp-local-por-http) com PowerShell 7, banco descartável e dados sintéticos. Depois de iniciar o simulador e antes de iniciar o Host, configure no processo do Host:

```powershell
$env:Checkout__Enabled = "true"
$env:Checkout__PublicBaseUrl = "https://localhost:7080"
$env:Checkout__TokenMinutes = "60"
$env:Checkout__SigningKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
```

Mantenha `Development`, `Psp__Mode=Fake`, `Psp__Provider=LocalPsp` e `App__LocalDev=true` para o despacho automático do tenant sintético. Use o papel padrão com worker, ou suba o worker correspondente. Só o papel de API serve a página. O provedor Fake sozinho não inicia esse despacho. O Host mantém os bloqueios de produção do projeto.

A origem pública precisa ser HTTPS, sem caminho, usuário, senha, query ou fragmento. HTTP só em loopback de desenvolvimento. Use uma chave aleatória exclusiva de pelo menos 32 bytes em Base64, diferente dos segredos do PSP e dos webhooks. Distribua a mesma chave às réplicas que servem links. Nunca a imprima ou versione. A troca invalida todos os links anteriores. Para desativar, remova as quatro variáveis e reinicie o Host.

## Testar uma cobrança

1. Provisione a credencial sintética do guia local com `payments:write`. Envie `POST /v1/payments` com autorização, uma nova `Idempotency-Key` e o corpo abaixo. Guarde a resposta em memória, sem registrá-la.

   ```json
   {"amountMinor":1202,"currency":"BRL","method":"pix","merchantReference":"Pedido 1048"}
   ```

2. O HTTP 202 mantém `Location` e `statusUrl`. Quando habilitado, inclui `checkoutUrl` e usa `Cache-Control: no-store`. Entregue o link só ao pagador. A consulta GET da API não devolve esse campo. Uma repetição idempotente aceita pode gerar novo prazo para a mesma ordem.
3. Abra o link sem login. O final 02 deixa o LocalPsp pendente. QR e texto codificam a referência sintética do simulador. **Não são um BR Code bancário.** Use **Simular pagamento do cliente**. O formulário envia um POST à mesma página com uma prova antifalsificação vinculada ao link e à referência. A confirmação chama o sandbox na conta original e solicita a reconsulta pelo fluxo do PSP. A página só mostra sucesso depois da leitura de Captured. O final 01 permite ver a recusa.

## Estados

| Situação | O que o cliente vê |
| --- | --- |
| Created, Processing, Pending sem referência ou leitura ainda ausente no journal Primary | Preparando seu pagamento |
| Leitura ausente no journal Primary e item rejeitado de forma permanente pelo drain (`processing_failed` ou `rejected_by_policy`, registrado em `payment_ingest_rejections`) | Não foi possível processar (final, sem atualização automática, nenhum valor cobrado) |
| Pending com referência | QR, Pix copia e cola somente leitura e prazo aproximado do link |
| Authorized ou Unknown | Em análise, com orientação para não pagar de novo |
| Captured | Pagamento confirmado, valor e comprovante curto |
| Declined, Expired ou Cancelled | Recusa genérica, expiração ou cancelamento e orientação ao cliente |
| PartiallyRefunded ou Refunded | Estorno parcial ou integral |

As três primeiras linhas atualizam a cada três segundos, sem JavaScript. As demais param. O modelo de tenant não guarda nome. A página usa um apelido curto derivado e exibe a referência do pedido se houver. Use apenas referências públicas. O comprovante curto é informativo.

## Segurança e limites

- A URL tem formato `{origem}/checkout/{paymentId}?t={token}`. O token v1 autentica tenant, pagamento e vencimento com HMAC-SHA256. O prazo é de 5 a 1440 minutos, padrão 60. A expiração do link gera 404, independentemente do estado financeiro. Uma cobrança Expired só aparece com link válido.
- Quem possuir o link pode ler a página até o vencimento. A assinatura não cifra o conteúdo. Exclua a query e o corpo do 202 de logs, métricas, histórico compartilhado, analytics e proxies. O Host restringe telemetria e envia no-store, no-referrer, nosniff, DENY e CSP sem scripts ou frames. A página ignora cookies e Bearer.
- A cota anônima do [ADR-028](../architecture/adr/028-general-rate-limit.md) é compartilhada por IP e instância. O padrão de `RateLimiting__Anonymous__PermitPerMinute` é 60. Uma aba aberta consome cerca de 20 leituras por minuto. HTTP 429 inclui Retry-After. Considere NAT, proxies confiáveis e IPv6 /64.
- Nenhum pagamento real. Não exponha o laboratório. Revise autorização, chaves, reconciliação e isolamento antes de qualquer uso externo.

## Pagamento aceito na fila e rejeitado depois

Em modo `Primary` a API responde 202 antes de o pagamento chegar ao banco. O valor acima do limite da política já é recusado na API (422), antes da fila. O que ainda pode falhar depois do aceite é um item que o drain não consegue gravar após 5 entregas; nesse caso o drain registra a rejeição em `payment_ingest_rejections`, o checkout mostra "Não foi possível processar" e `GET /v1/payments/{id}` passa a responder **410 Gone**, sem `Retry-After`. Uma `Idempotency-Key` reutilizada com outro corpo (`conflict`) não é registrada, porque o identificador do pagamento é o do primeiro pedido, que é legítimo.

Link inv�lido, expirado ou de pagamento inexistente responde 404 com uma p�gina de layout pr�prio ("Link indispon�vel"), id�ntica em todos os casos, para n�o revelar se o pagamento existe. Sem corpo vazio: o cliente v� a identidade visual e a instru��o de pedir um novo link ao lojista.

![Link indispon�vel](../images/checkout-link-indisponivel-500x900.png)
