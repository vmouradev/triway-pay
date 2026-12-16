# ADR-026 — Rotação e auditoria de credenciais de API

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). Histórico: Proposta

## Contexto

A spec 003 precisa permitir que o lojista distribua uma nova credencial sem interromper seus clientes. A autorização continua sujeita aos ADRs 012 e 014. Este caso de uso interno não cria rota, escopo de gestão ou alteração de OpenAPI.

## Decisão

O chamador autorizado fornece o tenant da identidade autenticada e, quando disponível, o UUID opaco do autor em `actor`. O valor ausente fica nulo. O autor identifica a operação e não concede permissão. A exceção de escolha do tenant nas rotas ops do ADR-012 não se aplica aqui.

`ApiClientIssuer.RotateAsync` admite de zero a sete dias de graça, inclusive, com padrão de 24 horas. A aplicação revalida os escopos conhecidos e a regra de plataforma sob bloqueio da linha por tenant e cliente. Mantém exatamente o tenant e os escopos. Uma credencial ops exige a plataforma configurada e não admite escopos de lojista.

Na mesma transação PostgreSQL, o adaptador agenda a revogação da antiga, insere a sucessora e registra uma rotação. A credencial anterior vale até o instante de corte, exclusivo. O bloqueio `FOR UPDATE` serializa tentativas concorrentes. Credencial ausente ou de outro tenant resulta em `NotFound`, escopos incompatíveis em `InvalidScopes` e qualquer revogação anterior, inclusive agendada por outra tentativa, em `Conflict`. Só `Rotated` entrega a sucessora após o commit, com uma leitura via `TakeToken`. Não há limite global para uma cadeia de sucessoras.

Emissão, rotação e revogação gravam uma folha no log separado `api-clients-v1` pelo mesmo mecanismo de append do Audit. A tabela privada `api_client_audit` guarda evento, tenant, cliente, instante UTC, autor opcional e, na rotação, sucessora e graça em ticks. O identificador do evento vincula os detalhes ao compromisso HMAC. A folha usa pseudônimo do tenant. Nenhum evento contém segredo ou hash da credencial. Falha de auditoria desfaz a alteração. A chave de desenvolvimento é efêmera e não permite reproduzir os compromissos após reinício. O log separado não recebe checkpoints automaticamente.

Após autenticação válida, um único UPDATE por tenant e cliente altera `last_used_at` se nulo ou mais antigo que cinco minutos. A medida é aproximada. Uma falha de escrita gera apenas sinal operacional sanitizado e preserva a autenticação. O uso não gera folha por requisição. O UPDATE usa `FOR UPDATE SKIP LOCKED`: se uma rotação ou revogação segura a linha, o registro de uso é descartado e a autenticação não espera.

Limitações aceitas: o log `api-clients-v1` é único e serializa emissão, rotação e revogação de todos os tenants por advisory lock; revogar a credencial antiga não revoga a sucessora (cadeia); revogações repetidas dentro da graça geram eventos iguais, sem o instante anterior; a rotação não é idempotente (retry após resposta perdida resulta em `Conflict`); `actor` é informado pelo chamador e a futura rota deve derivá-lo da identidade autenticada; a imutabilidade da trilha depende dos privilégios do banco, pois o dono da tabela ainda pode removê-la.

## Alternativas

Revogar e emitir sem sobreposição exige troca simultânea em todos os consumidores. Rotação automática exige política de expiração e um canal seguro de entrega ainda indefinidos.

## Riscos e recuperação

Durante a graça, a antiga continua utilizável. Em caso de vazamento, usar graça zero ou antecipar a revogação já agendada com `RevokeAsync`. A perda da resposta após o commit exige identificar e revogar a sucessora sem tentar recuperar seu segredo. Restringir acesso à tabela privada e definir retenção e custódia da chave antes de produção.

Aplicar a migration antes de ativar o código. O Down remove a coluna e a tabela apenas sem histórico de credenciais. Com eventos gravados, preservar a trilha e corrigir por nova migration.

## Questões para revisão humana (respondidas no ADR-027)

- Quem pode rotacionar credenciais e qual escopo protegerá a futura rota de gestão?
- Qual política de expiração automática e aviso prévio será aplicada?
