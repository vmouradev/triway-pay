# Arquitetura de IA e defesa adaptativa

IA é um serviço auxiliar, não a autoridade financeira. R0 funciona sem modelo; R1 pode incluir copiloto read-only com corpus aprovado; R3 introduz intents governadas após avaliação e aprovação. Python/FastAPI candidato, pgvector no PostgreSQL separado logicamente, interface de LLM substituível. LangChain opcional se abstração agregar valor; nenhuma dependência deve controlar autorização.

| Caso | Entradas | Saída | Limite |
|---|---|---|---|
| Conciliação documental | PDF/CSV/OFX autorizado | linhas estruturadas, confiança e referência à página | cálculos e matching determinísticos; revisão humana |
| Copiloto financeiro | pergunta, métricas agregadas, runbooks | resposta com citações e incerteza | read-only, tenant/ACL |
| Análise de incidentes | traces redigidos, eventos, runbooks | hipótese e recomendações | não executa comandos de produção |
| Risk Engine | sinais transacionais autorizados | score calibrado e motivos | regras determinísticas, revisão e apelação |
| AI Firewall | entradas, ferramentas, saída | classificação, bloqueio, redaction e alerta | não promete eliminar prompt injection |

## Pipeline

Identidade e quotas → validação de entrada → recuperação via ContextCompiler → modelo com dados mínimos → validação de saída/schema → autorização externa de ferramenta → registro de evidências. Falha do modelo gera abstinência, não falha do gateway. LLM sem credencial PSP, SQL arbitrário ou rede livre. Tool gateway usa APIs tipadas e allowlist, autenticação independente e limites. Egress aprovado; prompts/logs sem segredos.

Ingestão de arquivo: validar formato/tamanho, scan, parser isolado, limites de CPU/memória, tratar conteúdo como dados; preservar origem e versão, revisão antes de indexar. Para extração, JSON schema, tipos monetários e checks de totais; divergência vira fila de revisão. Não considerar saída do LLM verdade contábil.

## Governança e MLOps

Versionar modelo, prompt, dataset, embedding, corpus e política; publicar avaliação antes de mudança. Canary em modo leitura; rollback por versão. Monitorar custo, latência, abstinência, qualidade, drift e incidentes. Dados reais só com autorização e avaliação de fornecedor/LGPD. Modelos não treinam com dados de clientes sem base/contrato. Grafo Neo4j, multimodal avançada e pós-quântica são extensões justificadas por evidências.
