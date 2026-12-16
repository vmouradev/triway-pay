# ADR-017 — Núcleo de conciliação financeira

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

Proposta de 2026-12-15 para B18, spec 007. Responsável pela revisão humana: Victor Moura.

## Contexto e decisão

A primeira fatia compara extratos sintéticos com expectativas já selecionadas pelo chamador para o provedor e período. O módulo depende apenas da biblioteca base. A porta `IStatementReader` separa o domínio do [CSV v1](../../engineering/reconciliation-csv-v1.md). O adaptador puro fica na mesma biblioteca, sem I/O. O formato exige cabeçalho fixo, UTF-8, vírgula, datas ISO e inteiros com sinal em unidades mínimas. A soma em Int128 evita estouro intermediário nos limites definidos. Cada moeda deve fechar independentemente antes da criação do extrato.

O SHA-256 da biblioteca padrão sobre todos os bytes, incluindo versão e provedor, identifica o extrato. A coleção imutável por tenant devolve o mesmo estado no replay. A evidência aponta para o digest e a linha física quando única, ou para o arquivo quando há várias linhas ou nenhuma. O caso é identificado por tenant, extrato e referência. O digest pode correlacionar arquivos e não concede acesso.

## Matching e revisão

O núcleo recusa lotes com candidatos de outro tenant. Agrupa os dois lados por referência ordinal exata e percorre as chaves em ordem ordinal. Cada grupo produz uma decisão e preserva todos os elementos ordenados.

1. Referência repetida no extrato gera DuplicadaNoExtrato. Grupo sem linha gera CandidatoSemLinha.
2. Com uma linha, várias opções geram Ambiguo mesmo se uma coincidir em valor. Nenhuma opção gera LinhaSemCandidato.
3. Com um par, comparar moeda e depois valor com sinal. Diferenças geram MoedaDivergente ou ValorDivergente. Só igualdade completa gera match com confiança de 100% pela regra exata. A data é evidência e não desempata.

Reordenar registros mantém as decisões de negócio. A identidade binária e as posições físicas acompanham o arquivo recebido. Cada caso entra em revisão antes da decisão final. Cada transição válida acrescenta ao histórico autor, caso, evidência, estados e, na resolução, decisão e eventual motivo. Aprovar exige motivo e valor explícito não nulo em uma moeda presente no caso. A rejeição encerra sem ajuste.

O ajuste é uma proposta de dados. Só o contador poderá definir a política de diferenças, contas, contrapartidas e autorização para um lançamento balanceado. Não há chamada ao Ledger, escrita financeira ou resolução automática.

## Alternativas e riscos

- Normalizar e ordenar antes do hash juntaria arquivos com evidências físicas diferentes. A identidade binária distingue até mudanças de quebra de linha.
- Escolher a opção mais próxima em data ou valor poderia ocultar divergências. A regra conservadora aumenta a fila quando o provedor reutiliza referências.
- O estado em memória exige conservar a versão retornada. Não arbitra concorrência, reinício ou reuso de estados antigos. Uma etapa futura deve impor unicidade por tenant e fonte versionada, controle de versão do caso e gravação atômica do histórico e outbox conforme ADR-002 e ADR-006.
- A futura integração deve obter tenant e autor da identidade autorizada. A exceção operacional do ADR-012 é restrita ao outbox. TC-08 de ponta a ponta e TC-16 persistente continuam pendentes.

## Evidência

`Triway.Pay.Modules.Reconciliation.Tests` cobre replay, limites, fuzz, totais, isolamento de lotes, permutações e transições. `ModuleDependencyTests` verifica isolamento do módulo. A proposta depende de revisão humana antes de qualquer integração financeira.

## Limites aceitos após a revisão independente

- **Fingerprint é hash dos bytes:** o mesmo extrato exportado de novo com CRLF em vez de LF, com linhas reordenadas ou com quebra final extra gera outro `StatementId` e é aceito como novo. A idempotência do TC-16 vale para reenvio idêntico byte a byte e, por ora, só em memória. Uma chave canônica (provedor, período, linhas ordenadas) e a unicidade no banco ficam para a fatia de persistência.
- **Casos duplicados entre extratos:** o `CaseId` inclui o `StatementId`; a mesma divergência em extratos distintos (ou períodos sobrepostos) vira dois casos, cada um podendo receber um ajuste aprovado. A persistência precisa de unicidade por (tenant, referência, moeda) entre extratos antes de qualquer lançamento.
- **Segregação de funções:** quem inicia a revisão não pode aprovar o caso (`SelfApproval`). Rejeitar continua permitido ao mesmo autor.
- **Ajuste:** para `ValorDivergente` o ajuste deve ser exatamente a diferença (valor do extrato menos valor esperado, na moeda da linha). Nos demais tipos o ajuste é uma proposta explícita do aprovador, validada só quanto a valor não nulo e moeda presente; os limites de alçada dependem de política humana.
- **Rejeição sem motivo e auditoria sem horário:** o registro de auditoria é um dado de domínio sem timestamp; quem persistir deve carimbar o horário. O motivo é texto livre de até 200 caracteres sem controle de PII; a política de redação é pendente.
- **Moedas:** o leitor não valida a moeda contra um catálogo nem as casas decimais; os valores são sempre inteiros em unidades mínimas.
- **Candidatos:** candidatos fora do período do extrato ou duplicados idênticos viram `CandidatoSemLinha` ou `Ambiguo`, de forma conservadora.
