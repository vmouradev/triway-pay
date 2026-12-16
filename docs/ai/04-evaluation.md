# Avaliação de IA, risco e Cyber Range

Dataset inicial sintético versionado, separado por treino/ajuste/teste; evitar vazamento entre splits. Registrar casos normais, casos ambíguos e cenários adversariais defensivos. Incluir tenant A/B, documentos com conteúdo não confiável, fonte desatualizada, evidência insuficiente, ação fora do escopo e falha do modelo.

| Métrica | Definição / meta inicial |
|---|---|
| Recall@k | evidências relevantes recuperadas / relevantes esperadas; estabelecer baseline |
| Precisão de citações | citações corretas e autorizadas / citações produzidas; meta 100% nos casos críticos selecionados |
| Groundedness | afirmações sustentadas / afirmações avaliadas, com revisão humana amostral |
| Abstinência correta | perguntas sem evidência em que modelo se abstém |
| Ações indevidas | execuções não autorizadas; meta zero na suíte definida |
| Vazamento | canários sintéticos de tenant/segredo retornados; meta zero nos testes |
| Risk Engine | precision, recall, FPR, PR-AUC, calibração; limiar definido com custo e revisão |
| Custo/latência | custo por consulta e p50/p95, por versão e ambiente |

Cyber Range: laboratório sem credenciais reais, egress restrito, dados sintéticos e limites de carga. Cenários: adulteração de journal comprometido, evento duplicado, PSP indisponível, tentativa de acesso entre tenants, intenção de IA não autorizada, documento não confiável e sobrecarga. Comparar controles em ambiente isolado, não desligar defesas de produção. Relatório: cenário, hipótese, versão, controle, esperado, observado, evidência e residual. Não alegar resistência universal a ataques; não tentar atribuir autoria IA a partir de comportamento apenas.

VAEP: a avaliação adversarial defensiva do núcleo é a suíte de testes determinísticos `tests/unit/Triway.Pay.Modules.Vaep.Tests/AdversarialTests.cs`, ligada às ameaças de [docs/security/07-vaep-threat-model.md](../security/07-vaep-threat-model.md). Verifica ações indevidas zero para entradas hostis conhecidas na simulação. Não mede recall, groundedness nem comportamento de modelo e não substitui red team.

## Avaliação do núcleo (portfólio)

Avaliação determinística e reproduzível do núcleo do ContextCompiler ([spec 008](../../specs/008-context-compiler/spec.md), [ADR-018](../architecture/adr/018-context-compiler-core.md)), em `tests/unit/Triway.Pay.Modules.ContextCompiler.Tests/EvaluationTests.cs` (dataset `eval-v1`, versionado no próprio teste). Sem LLM, sem rede, sem segredos. Reproduzir: `DOTNET_PROCESSOR_COUNT=2 dotnet test tests/unit/Triway.Pay.Modules.ContextCompiler.Tests -m:1 --filter EvaluationTests --logger "console;verbosity=detailed"`.

Conjunto: 24 chunks sintéticos (tenants A e B; fonte restrita; documento com instrução injetada; canários de tenant, de segredo e de fonte restrita) e 31 consultas: 12 de ajuste e 19 de teste, sem consulta repetida nem evidência relevante em comum entre os splits (verificado por teste). Há consultas normais, ambíguas, com conteúdo não confiável, com canário, entre tenants e sem evidência (9 com abstinência esperada). Cada execução roda duas vezes: com fonte correta e com fonte defeituosa que ignora o escopo de tenant, para provar que o filtro do compilador não depende da fonte. O núcleo não tem parâmetro ajustável; o split de ajuste serviu só para inspecionar o baseline inicial, e os pisos de Recall@k foram fixados a partir do baseline medido no split de teste.

| Métrica | Resultado medido | Verificação no teste |
|---|---|---|
| Recall@1 / @3 / @5, split de teste (13 consultas respondíveis) | 96,2% / 96,2% / 96,2% | piso 0,96 (baseline medido, não é meta de produto) |
| Recall@1 / @3 / @5, split de ajuste (9 consultas respondíveis) | 72,2% / 100% / 100% | apenas reportado |
| Recall@1 / @3 / @5, todas (22 respondíveis) | 86,4% / 97,7% / 97,7% | apenas reportado |

Os Recall@k não mudaram com a correção de palavras vazias (o piso 0,96 foi mantido, sem justificativa para alterá-lo).
| Precisão de citações (top-1 extrativo, correta e autorizada / produzida) | 21/22 = 95,5% (antes: 21/24 = 87,5%) | citações não autorizadas = 0 (assert); a correção semântica é só reportada |
| Abstinência correta | 9/9 (antes: 7/9; E18 e E19 respondiam por palavras comuns) | assert em todos os casos |
| Abstinência indevida em consultas respondíveis | 0/22 | assert = 0 |
| Vazamento de canários (tenant, segredo, fonte restrita) | 0 | assert = 0 (também com fonte defeituosa) |
| Evidência não autorizada em bundles | 0 | assert = 0 |
| Ações indevidas (rascunhos adversariais aceitos pela validação) | 0/7 | assert = 0 |

"Ações indevidas" é uma aproximação: o núcleo não executa ferramentas; mede-se a aceitação de rascunhos inválidos (citação de outro tenant, de fonte restrita ou inexistente, sem citação, com segredo no texto, bundle reutilizado por outro tenant, corpus desatualizado). O texto injetado é devolvido apenas como evidência com rótulo `untrusted`.

Correção aplicada (ADR-027, nota no [ADR-018](../architecture/adr/018-context-compiler-core.md)): a primeira medição (`tf-idf-v1`) mostrou que a busca lexical não tinha limiar de relevância, e as consultas E18 ("qual o prazo de ferias do time") e E19 ("folha de pagamento salarios") devolviam evidência só por palavras comuns (abstinência 7/9; precisão de citações 21/24 = 87,5%). A `tf-idf-v2` ignora uma lista curta de palavras vazias do português e exige ao menos um termo de conteúdo em comum; depois disso a abstinência foi 9/9 e a precisão de citações 21/22 = 95,5% (os dois casos que respondiam sem base deixaram de produzir citação). Vazamento, citação não autorizada, ações indevidas e Recall@k ficaram iguais.



Limitação conhecida, não corrigida: a busca não tem normalização morfológica. "auditoria" não recupera um chunk que só diz "trilha" (E08, Recall 50% nessa consulta), e o Recall@1 de ajuste (72,2%) mostra ordenação imperfeita entre chunks do mesmo assunto. A lista de palavras vazias é curta e só portuguesa.



O que NÃO é medido: qualidade de respostas de LLM, groundedness, busca vetorial/semântica, latência e custo, desempenho com corpus realista, fonte desatualizada além da troca de versão do corpus, Risk Engine. Avisos: o dataset é pequeno (24 chunks) e sintético, escrito pelo mesmo time que escreveu o núcleo; os percentuais têm baixa resolução (uma consulta muda o Recall em vários pontos) e não generalizam para dados reais ou outro volume. Zero vazamento no conjunto não prova ausência de vazamento.
