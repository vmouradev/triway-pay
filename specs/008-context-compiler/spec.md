# ContextCompiler & Copilot — 008

Status: proposta | Release: R1/R3 | Requisitos: FR-17 | Backlog: B19

## História e valor

Operador pergunta por divergência/incidente e recebe evidências autorizadas ou abstinência.

## Escopo funcional e técnico

- Modelo: ContextBundle, Evidence, corpusVersion, policyVersion.
- Contratos: POST /v1/copilot/queries; ferramentas read-only tipadas.
- Referência: [documento de desenho](../../docs/ai/02-context-compiler.md).
- Antes de implementar, confirmar dependências e contratos existentes no inventário; atualizar spec e ADR caso necessário.

## Critérios de aceitação

- Dado ambiente de teste isolado e identidade autorizada, quando o fluxo principal é executado, então os efeitos persistidos e evidências correspondem à regra.
- Dado cenário negativo ou falha parcial, quando o sistema recebe entrada inválida ou indisponibilidade, então não há efeito financeiro ou acesso indevido e o erro é rastreável.
- Aceite específico: ACL pré/pós recuperação; citações válidas; zero vazamento nos casos críticos; pagamento funciona sem IA.
- Testes mínimos vinculados: TC-08, TC-15 (ver [matriz](../../docs/engineering/04-testing.md)).

## Plano de implementação

- [x] Dataset sintético (núcleo).
- [x] Acl (núcleo).
- [x] Busca/ranking (núcleo).
- [x] Bundle (núcleo).
- [ ] Integração LLM. **Fora de escopo do portfólio** ([ADR-027](../../docs/architecture/adr/027-portfolio-scope-decisions.md)): exige modelo e credencial externos. O núcleo valida a saída e não tem acesso direto a banco, PSP ou chaves; `POST /v1/copilot/queries` não existe.
- [x] Validação de saída (núcleo).
- [x] Avaliação (núcleo).

A primeira fatia cobre somente o núcleo em memória, conforme o [ADR-018](../../docs/architecture/adr/018-context-compiler-core.md). A avaliação do núcleo é determinística, sobre dataset sintético pequeno (24 chunks, 31 consultas), sem LLM e sem busca vetorial: mede Recall@k, precisão de citações, abstinência, vazamento de canários e rascunhos adversariais aceitos, com resultados em [docs/ai/04-evaluation.md](../../docs/ai/04-evaluation.md). Não mede groundedness, qualidade de LLM, busca vetorial nem latência, e revelou que a busca lexical respondia por palavras comuns; corrigido com lista curta de palavras vazias e piso de um termo de conteúdo em comum (`tf-idf-v2`, nota no ADR-018), levando a abstinência de 7/9 para 9/9. Segue sem normalização morfológica. Seguem pendentes a integração LLM, `POST /v1/copilot/queries`, ferramentas reais somente de leitura, busca vetorial, medição de latência/custo e persistência.

## Restrições e riscos

Sem acesso SQL/PSP livre, sem dados reais até aprovação.

## Evidência de conclusão

Registrar commit, testes realmente executados, saída, ambiente, demonstração, riscos residuais e aprovação. Aplicar [Definition of Done](../../docs/engineering/02-sdd.md) e [AGENTS.md](../../AGENTS.md). Não marcar a spec concluída sem evidência.
