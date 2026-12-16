REVISÃO SOMENTE LEITURA de um PR do Triway Pay (não edite arquivos, sem subagentes, sem commit, sem push, sem `gh pr merge/review/approve`).

PR: #{{NUMERO}}. Veja o diff com `gh pr diff {{NUMERO}}` e leia AGENTS.md, .specify/memory/constitution.md e os ADRs citados no diff.

Verifique, nesta ordem, e reporte cada item como OK / ACHADO / NÃO VERIFICADO:
1. Regras não negociáveis do AGENTS.md: dinheiro em inteiro (sem float/double), lançamentos balanceados, escrita financeira com autorização + idempotência persistente + auditoria, outbox na mesma transação, tenant só da identidade autenticada, sem PAN/CVV, sem segredo/credencial/dado real, criptografia só de biblioteca consolidada, sem dependência nova sem justificativa/licença/versão.
2. Dependências de arquitetura (ADR-006): domínio/aplicação só com portas; sem EF/ASP.NET/Npgsql/RabbitMQ fora dos adaptadores.
3. Testes: escritos para a regra (não só para passar), nenhum teste enfraquecido/removido, sem supressão de falha. Rode `dotnet test Triway.Pay.sln` e cite a saída real.
4. Migrações: não destrutivas ou com plano de rollback/forward-fix; sem chaves `{}` no SQL (o script idempotente do EF aplica string.Format).
5. Concorrência, falha parcial, cancelamento, vazamento entre tenants, SQL injection.
6. A descrição do PR bate com o diff (não afirma o que não foi feito).

Entregue até 8 achados por gravidade, cada um com arquivo:linha e cenário reproduzível; diga o que verificou e NÃO encontrou.

Termine com UMA linha no formato exato:
VEREDITO: PRONTO | PRONTO COM RESSALVAS | BLOQUEADO
PRONTO só se não houver achado e todos os itens aplicáveis estiverem OK. Dinheiro, autorização, chaves, migrações, contratos, CI e dependências NUNCA são "PRONTO para auto-mesclagem": o humano decide.
