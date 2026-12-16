# Revisão e auto-mesclagem de PRs

Status: proposta, aguardando ratificação humana. Complementa o AGENTS.md; em conflito, o AGENTS.md prevalece.

## Dois papéis, separados

1. **Revisor** (independente de quem implementou, hoje o `agy` via Herdr): lê o diff com o prompt `docs/engineering/prompts/pr-reviewer.md`, roda os testes e comenta o PR com achados e um veredito (`PRONTO`, `PRONTO COM RESSALVAS` ou `BLOQUEADO`). **Não aprova nem mescla.** Quem implementou não revisa o próprio trabalho.
2. **Portão de auto-mesclagem** (`scripts/pr-gate.py`): decide se um PR pode ser mesclado sem revisão humana. Padrão é só avaliar; só mescla com `--merge`.

## Quando a auto-mesclagem é permitida

Todas as condições, sem exceção:

- todos os arquivos do PR casam com a allowlist de baixo risco do script (`README.md`, `docs/product`, `docs/engineering/*.md`, `docs/operations`, `docs/ux`) e nenhum casa com a lista de exceções (decisões, AGENTS.md, SECURITY.md, `.specify`, `.github`);
- no máximo 25 arquivos; PR não é rascunho; está `MERGEABLE`/`CLEAN`; sem o rótulo `precisa-humano`;
- o revisor emitiu `VEREDITO: PRONTO` e o operador passou `--reviewed`.

## O que NUNCA é auto-mesclado (revisão humana obrigatória, AGENTS.md)

Código (`src/`, `workers/`), testes, migrações, contratos e specs, ADRs, segurança, chaves, CI, dependências e lockfiles, e qualquer mudança em dinheiro, autorização ou produção. A allowlist é a única porta de entrada; o que não está nela não passa.

## Limites conhecidos (honestidade)

- Sem CI do GitHub (bloqueio de cobrança), o portão não vê testes automáticos; para documentação isso não importa, para código não há auto-mesclagem.
- Sem proteção de branch (indisponível em repositório privado no plano gratuito), este portão é uma **convenção do operador**, não uma trava do GitHub: quem tem acesso pode mesclar por fora dele.
- `--reviewed` é uma declaração do operador de que o parecer foi `PRONTO`; o script não consegue verificar o autor do comentário (agente e humano usam a mesma conta).
- O revisor é um modelo: reduz risco, não o elimina.
