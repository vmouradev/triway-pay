# Extrato sintético de conciliação v1

O adaptador `SyntheticCsvReader` recebe bytes e o identificador do tenant fornecido pelo chamador. O CSV não escolhe o tenant. Use apenas identificadores fictícios e opacos.

```csv
version,provider,from,to,reference,date,currency,amount_minor,total_minor
1,SIM,2026-01-01,2026-01-31,A,2026-01-02,BRL,10,6
1,SIM,2026-01-01,2026-01-31,B,2026-01-03,BRL,-4,6
1,SIM,2026-01-01,2026-01-31,C,2026-01-03,USD,9,9
```

O saldo líquido em BRL é 6 (10 menos 4). O saldo em USD é 9. A coluna final repete o total da respectiva moeda em cada linha.

## Contrato

- UTF-8 estrito sem BOM, cabeçalho literal acima, vírgula, LF ou CRLF, última quebra opcional. Sem aspas, escapes, espaços de preenchimento ou linhas vazias.
- Até 1.048.576 bytes, 1 a 10.000 registros além do cabeçalho e até 64 caracteres ASCII por campo.
- Versão literal `1`. Provedor e período constantes no arquivo. Datas ISO `yyyy-MM-dd`, com a data da linha dentro do período inclusivo.
- Provedor e referência seguem `[A-Za-z0-9][A-Za-z0-9._-]*`. A lista permitida impede inclusive prefixos de fórmula `=`, `+`, `-` e `@`. Moeda segue `[A-Z]{3}`, sem consulta a catálogo.
- Valores e totais são inteiros decimais em unidades mínimas, de −9223372036854775808 a 9223372036854775807. Sem sinal positivo, zeros à esquerda, fração, expoente ou arredondamento. Movimento positivo significa crédito e negativo significa débito. Só o total admite zero, escrito `0`.
- Qualquer erro rejeita o arquivo inteiro. `ImportError` contém categoria e linha física a partir de 1, sem reproduzir a entrada. Erro global usa 1, ausência de registro indica a próxima linha esperada e soma divergente indica o primeiro registro da moeda. A soma inclui as duplicatas para conferir o arquivo como recebido.

O leitor retorna um `Result`; prefira `Switch` para tratar sucesso e falha (`Value` e `Error` lançam se lidos no ramo errado). Em caso de sucesso, conserve o estado devolvido por `StatementImports.Add` para deduplicar reenvios byte a byte no mesmo tenant. Veja o [ADR 017](../architecture/adr/017-reconciliation-core.md).

## Importação HTTP

Envie os bytes em POST /v1/reconciliation/imports com Content-Type text/csv e escopo reconciliation:write. O teto de 1.048.576 bytes vale também para envio em blocos. Excedê-lo retorna 413 com código ByteLimit. CSV inválido retorna 400 com code e line. A resposta 202 contém statementId, lineCount e caseCount. Repetir os mesmos bytes no tenant devolve o mesmo recibo, inclusive após decisões. Não há necessidade de Idempotency-Key. O provedor e o período do extrato escolhem os candidatos: pagamentos capturados do tenant autenticado nas contas desse provedor, com dia UTC da captura dentro do período inclusivo. O código do provedor deve ser o nome da conta (`fake` ou `localpsp` no Host de desenvolvimento); outro código não tem candidatos. Período acima de 93 dias ou mais de 10.000 candidatos retorna 422 com code `PeriodTooLong` ou `CandidateLimit` e line 1, sem gravar nada. Linha casada por referência, moeda e valor não gera caso. Veja o [ADR 031](../architecture/adr/031-reconciliation-candidate-source.md) e, para as demais limitações, o [ADR 021](../architecture/adr/021-reconciliation-persistence-api.md).
