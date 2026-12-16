# ContextCompiler — especificação de componente

Biblioteca/serviço candidato para preparar contexto autorizado, compacto, rastreável e reproduzível. Não é mecanismo mágico de sanitização; separar dados e instruções e aplicar controles fora do modelo.

## Contratos lógicos

`CompileRequest`: requestId, authenticatedPrincipal, tenantId derivado da identidade, purpose, query, allowedSources, tokenBudget, policyVersion. `ContextBundle`: bundleId, tenant, policyVersion, corpusVersion, retrievalVersion, evidence[], excludedReasons, createdAt, digest. `Evidence`: sourceId, version, chunkId, locator, provenance, trustLabel, redactedText, digest, retrievalScore. Não retornar dados de outro tenant nem IDs ocultos em mensagens de erro.

## Etapas

1. Resolver identidade, escopo e finalidade; negar se indisponíveis.
2. Selecionar fontes permitidas e filtrar ACL antes da busca; aplicar isolamento no índice e revalidar cada resultado.
3. Recuperar via busca lexical/vetorial, ranking e dedup; registrar versão do corpus. Consultar fatos financeiros por APIs de leitura parametrizadas, não SQL livre.
4. Redigir campos sensíveis; marcar proveniência e instruções recuperadas como dados não confiáveis; limitar tamanho e orçamento de tokens.
5. Montar bundle canônico e digest de metadados/evidências; persistir referências e versão, evitar conteúdo sensível bruto.
6. Validar saída: citações devem apontar para fontes presentes e autorizadas; afirmações críticas sem evidência exigem abstinência. Checar DLP e schema.

## Critérios de aceite

Fixtures de dois tenants: busca não recupera evidências proibidas, inclusive cache e atualização de ACL. Documento sintético com instruções não concede ferramenta. Token budget aplicado. Citação aponta para versão/localizador existente. Bundle reproduzível com mesma versão e entradas determinísticas (ranking pode exigir tolerância). Falta de evidência gera resposta de insuficiência. Medir recall@k, precisão de citações, custo, latência e taxa de abstinência. Publicar testes e limitações; potencial extração open source após decisão de licença.
