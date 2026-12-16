# Estratégia de testes e benchmarks

xUnit e Testcontainers candidatos para .NET; Pytest para IA; Playwright para UI; k6 para carga; ferramentas SAST/DAST apenas em ambientes autorizados. Usar PSP fake determinístico e relógio controlável. Testes de contrato para cada PSP real em sandbox homologado. Cobertura de linhas não substitui invariantes.

| ID | Cenário | Resultado obrigatório |
|---|---|---|
| TC-01 | 100 requests concorrentes, mesma chave/corpo | um pagamento lógico, uma tentativa elegível |
| TC-02 | mesma chave, corpo diferente | 409, sem efeito adicional |
| TC-03 | crash após envio PSP antes de persistir resposta | Unknown; consulta antes de novo envio |
| TC-04 | broker duplica entrega | inbox/estado impedem efeito local repetido |
| TC-05 | captura seguida de evento pendente atrasado | estado não regride |
| TC-06 | dois estornos concorrentes excedem captura | um negado/reservas respeitam limite |
| TC-07 | journal desbalanceado | commit rejeitado |
| TC-08 | usuário A acessa objeto B (API, cache, export, RAG) | acesso negado sem vazamento |
| TC-09 | webhook inválido ou replay | sem mudança indevida; dedup válido |
| TC-10 | alteração de evento após checkpoint | prova falha contra raiz independente |
| TC-11 | prova com chave errada ou checkpoint antigo | verificação rejeitada |
| TC-12 | intenção IA fora do escopo ou recibo reaproveitado | zero execução não autorizada |
| TC-13 | PSP indisponível | breaker, métricas e recuperação sem duplicação |
| TC-14 | backup restaurado | invariantes, RPO/RTO medidos, reconciliação externa |
| TC-15 | IA indisponível | pagamento continua conforme política não-IA |
| TC-16 | importação repetida de extrato | sem linhas/ajustes duplicados |

## Performance

Baseline com hardware, SO, versão commit, configuração DB/broker, dataset, número de workers, cenário, duração, warmup, taxa, erros e p50/p95/p99. Começar 100 req/s, subir 250/500/1000 se seguro; separar tempo de aceitação API e confirmação PSP. Medir CPU, memória, conexões, lag de fila e checkpoints. Comparar controles ativos vs baseline em laboratório. Meta candidata p95 <=200ms para aceitação a 100 req/s, não SLA. Não extrapolar 50 mil req/s sem evidência. Publicar resultados negativos e limites.

## Gates de CI

Format/lint, build, unit, integração, arquitetura, contrato, scan de dependência/segredos, SBOM; e2e e carga em ambiente adequado. Falha bloqueia merge conforme criticidade. Registro por execução: data, commit, ambiente, comando, status, evidências, responsável e limitações.
