# Laboratório de simulação local

Ferramenta de **desenvolvimento**: executa cenários de ponta a ponta contra a API HTTP do Host local, como um lojista simulado, e confere invariantes no banco ao final de cada cenário. Só dados sintéticos. O laboratório recusa qualquer alvo que não seja `127.0.0.1` ou `localhost` (API e banco) e nunca deve ser apontado para ambiente real. Decisão em [ADR-033](../architecture/adr/033-local-simulation-lab.md).

## Como rodar

Pré-requisitos: .NET 10 SDK, Docker e o container PostgreSQL descartável `triway-local` do [guia local](01-executar-localmente.md) em execução. Na raiz, em PowerShell (5.1 ou 7):

```powershell
pwsh scripts/lab.ps1                 # todos os cenários
pwsh scripts/lab.ps1 -Only S1,S4     # alguns
pwsh scripts/lab.ps1 -Reset          # recria só o banco triway_lab antes
```

O script (`scripts/lab.ps1`):

1. cria, no container existente, **somente** o banco `triway_lab` e os papéis `lab_app` (dono do banco) e `lab_reader` (só `SELECT`), com senhas aleatórias desta execução. Os demais bancos (como `triway`) não são tocados;
2. compila, aplica as migrations em `triway_lab`, inicia o simulador de PSP (porta livre a partir de 5091) e o Host em Development com `Psp__Provider=LocalPsp` e `App__LocalDev=true` (porta livre a partir de 5090), ambos em `127.0.0.1`;
3. roda `tools/Triway.Pay.Lab` e, no `finally`, para **apenas os processos que iniciou** (PIDs guardados) e revoga as credenciais que semeou. Senhas e tokens ficam só em variáveis do processo, nunca em arquivo; os logs do Host e do simulador vão para uma pasta temporária informada no fim.

Código de saída: `0` todos PASS, `1` alguma falha de cenário ou invariante, `2` ambiente indisponível ou configuração inválida.

Para rodar o executável direto (Host já em pé), defina `LAB_BASE_URL` (padrão `http://127.0.0.1:5090`), `LAB_DB_WRITE` (obrigatório, papel que semeia tenants e credenciais), `LAB_DB_READ` (opcional, papel só de leitura usado pelo verificador; sem ele o verificador usa `LAB_DB_WRITE`, mas só emite `SELECT` em transação `READ ONLY`), `LAB_LOCAL_PSP=1` (habilita S2 e S3) e `LAB_AUTH_LIMIT` (cota autenticada do Host, padrão 600, usada por S6). Depois `dotnet run --project tools/Triway.Pay.Lab -- run S1 S4` ou `-- list`.

### De onde vem a credencial

A API não tem emissão inicial: o primeiro token de um tenant sempre nasce por canal interno. O laboratório usa o mesmo caminho SQL já documentado em [04-app-local.md](04-app-local.md): insere o tenant (`plan` `lab`, ou `localdev` para o tenant local) e a credencial sintética (só o hash vai ao banco) no banco `triway_lab`. A escrita direta não gera registro de auditoria da emissão; isso vale apenas para o laboratório. Tudo o mais (emitir, rotacionar, revogar) é exercitado pela API em S5.

## Cenários

| Id | O que faz | Observação |
| --- | --- | --- |
| S1 | 20 criações simultâneas com a mesma `Idempotency-Key` e corpo igual: exatamente 1 pagamento. Mesma chave com corpo diferente: 409 | tenant próprio |
| S2 | Cria um Pix de 1005 centavos, espera `captured`, confere 1 lançamento de captura no razão e o evento `PaymentCaptured` no outbox | exige PSP local |
| S3 | Estorno parcial e total, repetição idempotente (mesma chave: mesmo estorno; valor diferente: 409), excesso de saldo 422, soma dos estornos = captura | exige PSP local |
| S4 | Dois tenants: leituras e estorno cruzados dão 404/403, lista e razão isolados, `X-Tenant-Id` e `tenantId` no corpo não mudam o tenant | tenants próprios |
| S5 | Emitir, rotacionar com transição (antiga e nova valem), revogar; escalada de escopo (`ledger:read`, `ops:*`, inexistente) negada; rotação e revogação cruzadas 404 (ADR-030) | tenants próprios |
| S6 | Estoura a cota de um cliente: 429 com `Retry-After`; outro tenant e `/health/live`/`/health/ready` seguem 200 | tenants próprios |

S2 e S3 rodam no tenant local fixo (`5a143b44-...`) porque o ciclo de captura do PSP local só processa esse tenant (`LocalPaymentDispatch`). O simulador captura na hora valores terminados em `05` e confirma estornos de valor múltiplo de 100 ou terminado em `05`. Sem `LAB_LOCAL_PSP=1` esses cenários aparecem como `SKIP` (não contam como falha, mas ficam visíveis).

Para criar um cenário novo, implemente `ICenario` (`Id`, `Nome`, `ExecutarAsync`) em `tools/Triway.Pay.Lab/Scenarios` e inclua-o em `CenarioRegistry`. Webhooks do PSP e conciliação ficam para a próxima fatia.

## Verificador de invariantes

Roda ao final de cada cenário, limitado aos tenants que ele usou (I7 é global). Cada invariante é uma consulta `SELECT` que devolve as linhas que **violam** a regra; o esperado é nenhuma. A conexão é de leitura (`lab_reader`) e cada consulta roda em transação `READ ONLY`.

| Id | Invariante |
| --- | --- |
| I1 | todo journal está balanceado (débitos = créditos por moeda) e tem lançamentos |
| I2 | nenhum `source_event_id` duplicado por tenant |
| I3 | todo pagamento capturado tem exatamente 1 lançamento de captura, com o valor capturado |
| I4 | soma dos estornos não falhos <= valor do pagamento |
| I5 | nenhum evento do outbox sumiu: todo pagamento tem `PaymentCreated`, todo capturado `PaymentCaptured`, todo estorno confirmado `RefundConfirmed`; nenhum evento é entregue e morto ao mesmo tempo. Informa as contagens pendente, entregue e morto |
| I6 | nenhuma tentativa `Captured` sem a transição `Captured` do pagamento |
| I7 | trilha de auditoria sem lacuna por tenant (de 1 a `last_seq`); a chave do tenant na auditoria é um hash, por isso a verificação é global |

Saída (resumida): `[PASS] S1 ...`, linhas `ok`/`FAIL` por verificação e uma linha de invariantes. Numa falha aparecem o nome da invariante e a evidência: contagem e identificadores truncados (8 caracteres), sem tokens nem dados pessoais.

Limites das invariantes: I1, I2 e parte de I3 são também garantidas por triggers e restrições do banco, então o laboratório confirma a garantia, não a substitui. I4 conta estornos em voo (`Requested`, `Processing`, `Pending`, `Unknown`) como reservados. A prova criptográfica da trilha (Merkle, assinatura) não é refeita aqui; use `tools/Triway.Pay.AuditVerify`.

## O que o laboratório NÃO prova

- Comportamento de um PSP real, de um extrato bancário real ou de liquidação: o PSP é o simulador local e os resultados dependem do valor (final `05`, múltiplos de 100).
- Escala, latência, carga sustentada ou cota distribuída: S6 e S1 usam dezenas a centenas de requisições em uma máquina e um processo.
- Conformidade (PCI DSS, LGPD), pentest, resistência a atacantes reais, ou segurança de rede e infraestrutura.
- Falhas de infraestrutura (queda de banco no meio de uma transação, reinício do Host, rede particionada) e a recuperação a partir delas.
- Webhooks do PSP e conciliação (próxima fatia).
- Que o sistema esteja pronto para produção. Um PASS significa apenas que os cenários e invariantes listados se sustentaram nesta execução.
