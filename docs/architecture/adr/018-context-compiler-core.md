# ADR-018 — Núcleo do ContextCompiler

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

Status proposto em 2026-12-15. B19, [spec 008](../../../specs/008-context-compiler/spec.md), [ADR-004](004-ai-boundary.md) e [ADR-006](006-ports-and-adapters.md).

## Decisão

O compilador é uma biblioteca opcional .NET 10 que depende apenas da BCL. Nenhum projeto de produção a referencia. A única implementação de `IEvidenceSource` nesta fatia é a fixture sintética dos testes. O adaptador futuro deverá fornecer identidade já autenticada, política vigente e leitura autorizada de uma versão imutável do corpus. O chamador confiável fornece o instante da requisição. A consulta não escolhe o tenant.

O compilador cruza as fontes solicitadas com a ACL do sujeito, tenant, finalidade e versão de política antes de ler. A porta deve negar versões obsoletas, aplicar a ACL também na leitura e tratar fonte inexistente e proibida da mesma forma. O núcleo descarta trechos de outra fonte ou tenant antes de calcular estatísticas. Sem fonte permitida, devolve `Denied` genérico.

O cache local por instância guarda até 64 rankings redigidos e limpa as entradas ao atingir o limite. A chave inclui tenant, sujeito, finalidade, política, corpus, versão da busca, conjunto autorizado e termos normalizados. Cada consulta refaz o filtro inicial e revalida cada resultado, inclusive em acertos do cache. Revogações geram apenas `access_changed`. O adaptador deve trocar a versão ao mudar o conteúdo e sinalizar indisponibilidade por `EvidenceUnavailableException`, timeout ou erro de E/S. Nesses casos o núcleo retorna `InsufficientEvidence`.

## Busca e reprodução

Começamos com busca lexical em memória para reproduzir o ranking com um corpus pequeno. A versão `tf-idf-v2` (a `v1` não ignorava palavras vazias) extrai sequências de letras e números em maiúsculas invariantes e ignora repetições na consulta. Para cada termo soma a frequência no trecho multiplicada por `1 + ln((N + 1)/(df + 1))`, sobre trechos distintos autorizados. Ordena por pontuação decrescente, depois por fonte e trecho em ordem ordinal. Mantém a primeira ocorrência de cada par. A porta deve fornecer uma versão ativa por par. A busca vetorial fica para avaliação futura com o mesmo isolamento.

Cada trecho é dado não confiável, sem interpretação de instruções nem acesso a ferramentas. Metadados sensíveis invalidam o trecho. O texto passa pela redação antes do cache e do bundle. Aplicamos top-k e estimamos um token por byte UTF-8 de texto redigido, somado entre trechos. Pulamos trechos inteiros que não cabem. O orçamento exclui metadados e não estima o custo de uma chamada de modelo. Sem trecho elegível há abstinência.

O identificador vincula a requisição, inclusive instante UTC em ticks, fontes distintas ordenadas e versões, sem publicar a consulta. Em `Canonical.cs`, arrays JSON UTF-8 com ordem explícita e separadores de versão definem a entrada de SHA-256. O digest do trecho cobre referência, localização, proveniência e texto redigido. O do bundle cobre identificador, tenant, versões, linhas completas em ordem de ranking, motivos ordenados e instante UTC. Repetir entradas, ACL e corpus no mesmo ambiente reproduz os bytes. O digest permite comparação e não autentica a origem.

## Validação e limites

A validação confere o vínculo à requisição, versão atual do corpus e ACL das evidências antes de aceitar o rascunho. Toda citação precisa corresponder a fonte, trecho e versão presentes. Afirmação crítica sem citação, referência inválida ou DLP positivo no texto unido por quebras de linha causa abstinência. O sucesso devolve o bundle validado. A classificação crítica vem do chamador. A validação não verifica se o texto decorre semanticamente da citação.

Os padrões para números, e-mails e credenciais podem gerar falsos positivos e deixar passar formatos desconhecidos ou ofuscados. A ACL por fonte pressupõe visibilidade uniforme dos trechos e não garante atomicidade entre a última verificação e o consumo. O cache limita entradas, mas não bytes. O ranking depende do corpus e da implementação matemática do runtime. Uso de dados reais exige revisão humana de autorização e privacidade.

TC-08 usa dois tenants sintéticos. TC-15 verifica isolamento de dependências e abstinência com a porta indisponível. Permanecem fora desta etapa a integração com modelo, endpoint, ferramentas, persistência e medições de qualidade e latência.

## Limites aceitos após a revisão independente

- **Redação é heurística e exige revisão humana:** a regex cobre tokens com prefixo conhecido, JWT, `AKIA`, `github_pat_`, chave privada PEM, `password=`/`secret=`, e-mails e sequências de 11 ou mais dígitos com separadores comuns. Há falsos negativos (dígitos full-width, outros separadores, número dividido entre chunks, segredos sem prefixo) e falsos positivos (números longos legítimos). Não substitui classificação de dados na fonte.
- **Consulta e pontuação:** a consulta com dado sensível é rejeitada e o ranking usa o texto já redigido, para que a busca não vire oráculo de existência de segredos. A tokenização não normaliza Unicode (NFD quebra o token) e o TF não é normalizado pelo tamanho do documento.
- **"Crítica" vem do rascunho:** `Claim.Critical` é declarada por quem produz o texto, então um LLM poderia marcá-la como falsa. Mitigação mínima no núcleo: um rascunho sem nenhuma citação nunca é aceito. Calcular "crítica" fora do modelo (por tipo de afirmação) fica para a integração, e exige revisão humana.
- **Limites de trabalho:** consulta até 512 caracteres, 32 termos, 32 fontes e 5.000 chunks por requisição; acima disso o resultado é tipado (`InvalidRequest` ou `InsufficientEvidence`). Texto e tamanho do corpus seguem sem limite de bytes por chunk.
- **Indisponibilidade:** timeout, E/S, cancelamento e `EvidenceUnavailableException` viram `InsufficientEvidence`. O adaptador da fonte, fora deste módulo, deve traduzir suas falhas (rede, banco) para `EvidenceUnavailableException`.
- **`Validate` não recalcula o digest:** confere identidade do bundle, tenant, ACL e citações, mas não reconstrói as evidências nem o digest, e o bundle não expira. Um bundle desserializado precisa ser revalidado pelo chamador.
- **Cache:** compartilhado, esvaziado ao chegar a 64 entradas (um tenant pode expulsar entradas de outro; só desempenho) e sem limite de bytes. A chave inclui tenant, sujeito, finalidade, política, corpus e versão da busca.
- **Fronteira dado x instrução:** no núcleo é apenas o `trustLabel` não-confiável e o fato de nenhuma ferramenta existir aqui; o teste de injeção prova o rótulo e a preservação do texto, não ausência de poder. A delimitação do texto no prompt é responsabilidade da integração.
- **Numeração:** este ADR é o 018; o 017 pertence ao núcleo de conciliação (PR separado).
- **Palavras vazias e piso de relevância (decisão de portfólio, ADR-027):** a avaliação do núcleo mostrou que palavras comuns ("de", "o") bastavam para devolver evidência sem base. A `tf-idf-v2` ignora, na consulta e nos trechos, uma lista curta de palavras vazias do português (artigos, preposições, conjunções, "que", "qual", "quais", "como", "se"). O piso é ter ao menos um termo de conteúdo em comum; sem isso há abstinência (`InsufficientEvidence`), e consulta só com palavras vazias é `InvalidRequest`. O identificador da requisição inclui a versão de busca, então bundles antigos não validam. Sem stemming: variações morfológicas continuam sem casar (limitação conhecida).
