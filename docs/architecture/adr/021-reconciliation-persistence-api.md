# ADR-021 — Persistência e API de conciliação

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

Proposta de 2026-12-15 para B21, spec 007. Revisão humana pendente. A postagem no ledger, o limite de ajuste e a unicidade entre extratos, tratados abaixo como pendentes, foram decididos no [ADR 029](029-reconciliation-adjustment-posting.md).

## Fronteira

O Host de desenvolvimento com PSP Fake compõe a API, as portas de Application e o adaptador de Payments.Persistence conforme o [ADR 006](006-ports-and-adapters.md). O núcleo permanece sem dependências externas. O [CSV sintético v1](../../engineering/reconciliation-csv-v1.md) não contém expectativas contábeis. Ainda não há mapeamento autorizado de provedor, período e referência para o ledger. O matcher recebe candidatos vazios. Cada referência única gera LinhaSemCandidato e cada referência repetida gera DuplicadaNoExtrato. Não inferir match pela data nem aceitar expectativas do cliente.

O importador inicia a revisão no mesmo ato. O domínio valida cada decisão conforme o [ADR 017](017-reconciliation-core.md). Aprovar exige autor distinto, motivo e ajuste explícito não zero em moeda da divergência. Rejeitar dispensa motivo e pode ser feito pelo importador autorizado. ValorDivergente exige exatamente extrato menos ledger com sinal, na moeda da linha. Essa regra continua no núcleo. Antes de habilitar candidatos, persistir também o conjunto de expectativas usado no matching e ampliar os tipos permitidos na tabela.

## Contrato v1

As rotas exigem credencial de serviço. Tenant e autor vêm do principal autenticado. Todas as respostas usam Cache-Control no-store. Ver [OpenAPI](../../api/openapi.json).

| Operação | Escopo | Comportamento |
| --- | --- | --- |
| POST /v1/reconciliation/imports | reconciliation:write | text/csv UTF-8 até 1.048.576 bytes, inclusive sem Content-Length. 202 após commit com digest e contagens. 413 por excesso, 415 por tipo, 400 com categoria e linha sem eco do CSV. |
| GET /v1/reconciliation/cases | reconciliation:read | Estado InReview ou Resolved, limite de 1 a 100 com padrão 25, UUID crescente. Cursor exclusivo assinado por HMAC-SHA256 vinculado ao tenant e ao filtro. |
| GET /v1/reconciliation/cases/export | reconciliation:read | CSV UTF-8 com CRLF, filtro de estado e paginação interna da listagem. Até 10.000 casos, com `X-Export-Truncated: true` apenas se houver mais. |
| POST /v1/reconciliation/cases/{id}/decisions | reconciliation:decide | JSON estrito até 16 KiB. Aprovado com reason, amountMinor e currency ou Rejeitado sem ajuste. 200 na resolução, 403 na autoaprovação, 404 para caso ausente ou alheio, 409 em disputa. |

O anexo `reconciliation-cases.csv` contém `id,state,currency,amountMinor,statementId,reference`. A listagem não expõe datas. Moeda e valor inteiro em unidades mínimas ficam vazios sem ajuste. Textos seguem o escape da RFC 4180 e recebem apóstrofo inicial se começarem por `=`, `+`, `-`, `@`, tabulação, CR ou LF. O log operacional registra apenas tenant e contagem.

São registros sem efeito financeiro. A chave de importação é o SHA-256 dos bytes por tenant. A chave da resolução é o caso por tenant. Não se exige Idempotency-Key. Um replay de decisão requer o mesmo autor e os mesmos dados. A chave do cursor dura uma instância. Reinício exige nova listagem e alterações concorrentes podem mudar as páginas.

## Persistência e alternativas

Em vez de deduplicar em memória, a restrição única arbitra importações concorrentes. Em READ COMMITTED, INSERT ON CONFLICT aguarda o concorrente e uma consulta subsequente recupera o recibo original. Extrato, linhas, casos e transições iniciais compartilham uma transação. Cada consulta usa tenant explícito e os vínculos usam chaves compostas, seguindo o filtro dos adaptadores existentes. Não há RLS nativo nesta fatia.

O estado deriva do histórico. A transição InReview nasce com a importação. Um INSERT condicional grava no máximo uma transição Resolved por caso, incluindo o ajuste, sem sobrescrever decisões. A trilha local registra cliente, horário do banco, estados, decisão, motivo quando aplicável e evidência via caso, digest e linhas físicas. Gatilhos barram UPDATE, DELETE e TRUNCATE. Não há emissão de evento externo, prova Merkle, alteração de pagamento, chamada ao PSP ou postagem no ledger. O Down só aceita tabelas vazias. Após ingestão, preservar os registros e corrigir com migration adicional.

## Riscos e decisões humanas

- A matriz proposta do [app](../../operations/04-app-local.md) permite leitura ao Viewer, Operator e Admin do lojista e importação ao Operator financeiro e Admin do lojista. Admin da plataforma continua só com operações. Nenhum papel recebe decisão automaticamente. Definir quem pode receber o escopo separado e como comprovar pessoas distintas. Dois clientes podem pertencer à mesma pessoa.
- O contador precisa definir alçadas, limites, contas e contrapartidas. Ajuste é apenas dado. Nunca postar sem aprovação contábil e autorização específica. Mudanças de ordem ou quebras de linha geram novos extratos. Antes de qualquer postagem, resolver sobreposição e garantir unicidade entre extratos por tenant, referência e moeda.
- Definir retenção, descarte, acesso e redação de motivos com jurídico e segurança. O digest pode correlacionar arquivos. Guardam-se campos estruturados e totais, sem cópia do corpo bruto. Usar apenas dados sintéticos.

## Revisão independente: limites aceitos e pré-requisitos (decisão humana)

- **(Superado pelo [ADR 031](031-reconciliation-candidate-source.md).)** **Não concilia de ponta a ponta:** a importação roda o matcher com lista de candidatos vazia; toda linha vira caso (`LinhaSemCandidato` ou `DuplicadaNoExtrato`) e nunca há correspondência automática. A fonte de candidatos do ledger depende de decisão e de nova fatia. O `202` indica importação commitada, não conciliação.
- **Sem cota por tenant:** cada CSV de bytes distintos grava até 10.000 linhas e 10.000 casos, em tabelas imutáveis. Antes de produção: cota e retenção por tenant (decisão humana). O corpo é lido em buffer limitado (1 MiB); `ArrayPool` fica como otimização futura.
- **Auditoria:** a trilha atual é `review_transitions` e `imported_by`; nada vai ao audit log Merkle da spec 005. A integração é pré-requisito antes de qualquer uso financeiro.
- **Segregação de funções:** a rejeição pode ser feita pelo importador e não registra motivo; a auto-aprovação compara só o `client_id` (uma pessoa com duas credenciais passa); o ajuste de `LinhaSemCandidato` não tem limite. `reconciliation:decide` não é concedido a nenhum papel até decisão humana.
- **Integridade só na aplicação:** "aprovador diferente do importador" e a ordem de estados são garantidas pelo `INSERT…SELECT`, não por CHECK; uma escrita direta no banco as contorna.
- **Cursor:** a chave HMAC é aleatória por instância; com várias réplicas ou após reinício um cursor válido retorna 400. Chave compartilhada exige decisão sobre gestão de segredos.

## Concorrência da exportação CSV

Cada chamada lê até 100 páginas em sequência e monta até 10.000 linhas em memória. Após autenticação e autorização, o middleware do ASP.NET Core limita as exportações simultâneas por tenant do `AuthenticatedContext` em cada instância da API. O padrão é 2. Se definido, `Reconciliation:Export:MaxConcurrent` deve ser um inteiro entre 1 e 20 ou a inicialização falha.

Sem fila, o excedente recebe HTTP 429 com código `ExportConcurrencyLimit` e `Retry-After: 1`. O middleware libera a vaga ao finalizar a resposta, inclusive em caso de exceção ou cancelamento. As instâncias não compartilham cotas. O [ADR-028](028-general-rate-limit.md) acrescenta uma cota por minuto, inclusive nesta rota. Quando ela se esgota, o 429 é genérico e a espera pode superar um segundo.

O segundo sugerido para concorrência pode ser curto para exportações longas. A cota por minuto não impõe um teto de vagas simultâneas entre tenants.
