# Como integrar um PSP

O [modelo HTTP v1](../architecture/adr/035-http-psp-template.md) exercita a porta `IPaymentProvider` em Development. Use uma base descartável, identidade de teste e dados sintéticos. A suíte funciona sem credenciais de fornecedor, Docker ou banco.

## 1. Verifique as capacidades antes de escrever o adaptador

Obtenha a documentação versionada do fornecedor e registre, para pagamento e estorno, os limites de valor, moedas, autenticação, formato de chave, retenção da idempotência, consulta por chave e por referência, estados transitórios e finais, duplicidade e prazo de conciliação. Confirme se duas escritas simultâneas com a mesma chave têm um único efeito e se a consulta distingue ausência definitiva de atraso de indexação. Se faltar essa distinção, interrompa o reenvio e encaminhe o caso para conciliação.

Para um protocolo diferente, use `src/Triway.Pay.Modules/Connect.HttpPsp` como exemplo e implemente as quatro operações em um adaptador próprio. Mantenha a composição no Host e os consumidores dependentes de Connect. Registre a versão, o contrato de erros e a estratégia de migração em ADR. Não altere o significado de um estado já usado por tentativas abertas.

## 2. Configure a conta de teste

Exemplo de configuração do Host para um servidor de teste que implemente o protocolo abaixo. A URL é ilustrativa. Substitua o GUID pelo tenant sintético habilitado e forneça o token separadamente.

```json
{
  "Psp": {
    "Mode": "Http",
    "Http": {
      "TenantId": "11111111-1111-4111-8111-111111111111",
      "BaseAddress": "https://sandbox.invalid/api/",
      "TimeoutSeconds": 10,
      "StatusMap": {
        "paid": "Captured",
        "held": "Authorized",
        "waiting": "Pending",
        "denied": "Declined",
        "late": "Expired",
        "void": "Cancelled",
        "uncertain": "Unknown"
      }
    }
  }
}
```

- Defina `Psp__Http__Token` no ambiente do processo ou injete `Psp:Http:Token` por configuração protegida. Gere um valor efêmero para a simulação. Nunca inclua o token na URL, Git, linha de comando, logs, traces ou evidências. O cliente envia Bearer, sem cookies, proxy ou redirecionamentos.
- Use HTTPS. HTTP é permitido apenas em loopback. O limite por requisição é de 1 a 120 segundos, com padrão de 10. Uma operação pode fazer mais de uma requisição. A resposta tem limite de 64 KiB.
- Remova `Psp:Provider` ao selecionar Http. Para voltar ao padrão de desenvolvimento, configure `Psp:Mode=Fake` e omita `Psp:Provider`. O simulador LocalPsp usa o modo Fake com `Psp:Provider=LocalPsp` e seu próprio protocolo.
- O Host resolve uma conta para Pix e estorno, só para o tenant configurado. A identidade autenticada determina o tenant da requisição. A conta deriva do tenant e da URL base e usa o código de conciliação `httppsp`. Rotacione o token apenas para a mesma conta. Preserve o acesso à conta original enquanto houver pendências. Trocar a URL muda o identificador da conta.
- A seleção liga o adaptador aos processadores existentes. O disparo automático de pagamentos do LocalPsp e seu webhook continuam exclusivos do simulador. O worker de estornos existente pode processar pendências. Para um piloto, defina explicitamente o disparo autorizado e a recuperação de pagamentos, o cadastro persistente por conta e a referência ao cofre.

## 3. Implemente e confira o protocolo v1

Os caminhos são relativos à URL base. A chave vem da operação persistida. Aceite identificadores de 1 a 128 caracteres em `A-Z a-z 0-9 _ . -`, exceto ponto e ponto duplo isolados.

| Operação | Requisição | Vínculo |
| --- | --- | --- |
| Consulta por chave | `GET v1/payments?externalReference={key}` | A mesma chave do pagamento ou do estorno |
| Consulta por referência | `GET v1/payments/{id}` | ID retornado pelo PSP |
| Criação | `POST v1/payments` | `Idempotency-Key` igual a `externalReference` |
| Estorno | `POST v1/payments/{captureId}/refunds` | ID da captura original e chave própria do estorno |

Exemplo de corpo de criação para R$ 1,05. No estorno, preencha `captureId` e use a chave do estorno também no cabeçalho.

```json
{"externalReference":"payment-example","amountMinor":105,"currency":"BRL","captureId":null}
```

Exemplo de resposta de sucesso. O modelo exige JSON estrito, valores positivos em centavos BRL como inteiros de 64 bits, sem conversão ou arredondamento. Os estados do fornecedor são comparados com a grafia exata da tabela. `Captured` em um estorno confirma o próprio estorno.

```json
{"id":"op-7","status":"paid","externalReference":"payment-example","amountMinor":105,"currency":"BRL","captureId":null,"isFinal":true}
```

1. Antes de cada POST, consulte a chave. Se a operação existir, confira valor, moeda e captura e devolva o estado atual. Conteúdo divergente gera conflito. Só um GET com 404 e corpo `{"externalReference":"payment-example","isAbsent":true}` para a chave consultada confirma ausência neste protocolo. A consulta pública de uma chave ausente devolve `Unknown`.
2. Em `Processing`, o processador pode chamar `Create` com a mesma chave após uma consulta `Unknown`. A segunda consulta do adaptador impede envio sem confirmação de ausência, inclusive após reinício. A garantia contra corrida entre GET e POST depende da idempotência atômica no PSP.
3. Em duplicidade 409, consulte novamente. Só aceite recusa em 4xx no POST com 422, dados correspondentes, `isFinal=true` e status mapeado para `Declined`. Uma recusa não definitiva permanece incerta.
4. Em falha de transporte, timeout, 5xx, resposta inválida ou status desconhecido, mantenha `Unknown`. Propague cancelamento do chamador. Consulte na conta e chave originais antes de qualquer decisão. Nunca gere outra chave ou mude de PSP para contornar incerteza.

## 4. Execute a suíte

```powershell
dotnet restore Triway.Pay.sln --locked-mode
dotnet build Triway.Pay.sln --no-restore
dotnet test tests/contract/Triway.Pay.Modules.Connect.ContractTests --no-build
dotnet test tests/architecture/Triway.Pay.Architecture.Tests --no-build
```

Herde de `IPaymentProviderContract` no projeto de contrato. Implemente `CreateScenario()` com uma instância isolada por teste, uma função que conte os efeitos efetivamente aplicados e uma função que induza perda de resposta ou erro de transporte. Veja a implementação do Fake no mesmo arquivo. O LocalPsp sobe Kestrel em porta dinâmica. O modelo usa um servidor em memória. Adapte `CapturableAmount` e `ExactAmount` aos limites do sandbox, reservando margem de um centavo. O valor grande padrão é exclusivo dos testes sintéticos. Nunca envie esse valor a um fornecedor.

A suíte verifica replay com contagem de efeitos, chaves distintas, conflito de conteúdo, consultas, cancelamento, falha sem confirmação, precisão de centavos e estornos. Os testes HTTP verificam também a tabela de estados, erros e a perda da resposta após aplicação. Esses testes locais não demonstram durabilidade, concorrência distribuída, validade das credenciais, liquidação, segurança do webhook ou conformidade PCI do fornecedor.

## 5. Integre o webhook e homologue

Crie uma rota específica do fornecedor. Use a [estratégia do webhook local](../architecture/adr/025-local-psp-webhook.md) como referência. Verifique a assinatura dos bytes originais conforme o protocolo contratado, limite o corpo, valide a janela temporal e deduplique eventos persistentemente por provedor e ID. Resolva a conta a partir da identidade verificada. Reconsulte a tentativa pela chave e conta originais antes de atualizar o estado. Teste assinatura inválida, repetição, ordem invertida e perda de eventos. O modelo HTTP não implementa essa rota.

### Checklist antes de solicitar aprovação humana

- [ ] Validar contrato, ambiente isolado, limites, capacidades e checkout hospedado. Revisar escopo PCI com o responsável e manter PAN e CVV fora do sistema.
- [ ] Separar tokens por conta e ambiente, chaves de assinatura e segredos de saída. Ensaiar rotação, revogação, isolamento entre tenants e inspeção de logs sem material sensível.
- [ ] Executar a suíte no sandbox autorizado. Testar simultaneidade, timeout após efeito, reinício entre envio e gravação, retenção expirada e consulta indisponível.
- [ ] Confirmar recusa definitiva, pendência, autorização, expiração, cancelamento, estornos parciais e totais, duplicidades e entrega do webhook.
- [ ] Conciliar extrato por tenant, conta, moeda, valor e referência com capturas, estornos e lançamentos. Investigar divergências e manter fila de pendências com responsáveis e prazos.
- [ ] Ensaiar suspensão de novos envios mantendo consulta à conta original. Registrar evidências sanitizadas, riscos residuais e aprovações de dinheiro, autorização e chaves conforme [prontidão operacional](03-production-readiness.md).

## Destino da chamada

O adaptador HTTP modelo valida o destino em dois momentos. Ao carregar a configuração, recusa endereços IP internos (10/8, 172.16/12, 192.168/16, 169.254/16, 100.64/10, IPv6 local e únicos-locais) e nomes sem domínio. Em cada conexão, resolve o nome, recusa a conexão se **qualquer** endereço resolvido for interno e conecta direto no IP aprovado, o que impede o DNS rebinding. HTTP só é aceito para loopback, em Development; nesse modo, só endereços de loopback são aprovados.

Limites: o adaptador modelo não escolhe entre IPv4 e IPv6 por latência (tenta os endereços aprovados em ordem) e não valida o certificado além do padrão do .NET. Um PSP real pode exigir porta TLS diferente de 443; isso é permitido aqui, ao contrário de uma política mais restritiva por porta.
