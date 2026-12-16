# Infraestrutura e implantação

Ambientes: local (Compose, fake PSP, dados sintéticos), CI efêmero, staging (contas separadas, PSP sandbox), piloto leitura, produção transacional com gates. Nenhuma credencial real compartilhada. Config por ambiente e secret manager; `.env.example` só placeholders. Banco/broker privados. HTTPS na borda, WAF/rate limit conforme risco, OIDC, egress controlado. Cloudflare Tunnel apenas para demo autorizada com políticas de acesso, não solução completa de produção.

## Topologia candidata

API e portal atrás de load balancer; PostgreSQL gerenciado com backups/PITR; workers separados; RabbitMQ gerenciado ou operação revisada; Redis opcional; object storage criptografado; KMS e testemunha em conta distinta; OpenTelemetry collector, Prometheus/Grafana ou serviço equivalente; IA em rede/identidade separada. AWS é candidata, não compromisso; avaliar região, custo, DPA e disponibilidade. Terraform após arquitetura validada. Kubernetes não é requisito inicial.

## Pipeline

PR → build/test/scan → imagem imutável por digest → SBOM → staging → migrations revisadas → smoke/e2e → aprovação → rollout gradual → monitoramento → rollback/forward-fix. Rollback de código não desfaz transações; compatibilidade de schema e reconciliação são obrigatórias. Segredos não são artefatos de CI. Operações de produção auditadas com acesso temporário.

## Custo

Registrar custo mensal por API, DB, broker, armazenamento, observabilidade, KMS, tráfego, modelo e suporte. Alertas de orçamento e quotas por tenant. Sem números de preço cloud fixados; estimar com volume real. Plano de desligamento e exportação de dados. Testar restore antes de aceitar clientes.
