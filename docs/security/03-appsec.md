# Segurança de aplicação e DevSecOps

- Identidade: OIDC/OAuth2; MFA para administradores; credenciais de serviço de vida curta quando possível; RBAC + regras de objeto/tenant; separação de operador, auditor e aprovador. Autorizar no servidor em toda operação. Sessões web protegidas, cookies seguros quando usados, CSRF conforme arquitetura e CSP restritiva.
- APIs: TLS, schema validation, limites de payload e taxa, paginação, quotas, proteção contra abuso, consultas parametrizadas, CORS restrito, erros genéricos. Revisar OWASP ASVS e API Security Top 10.
- Dados: criptografia em trânsito/repouso, secret manager, logs redigidos, masking, exportação auditada, backups separados. Nenhum PAN/CVV no sistema. Verificar requisitos PCI aplicáveis mesmo com checkout externo.
- Infraestrutura: rede privada para banco e broker, workload identity, least privilege, ambiente separado, egress limitado, sem painel administrativo público desnecessário. Configurações de produção não reutilizam demo.
- CI/CD: branches protegidas, PR, testes e SAST/SCA/secret scanning, análise de imagem, SBOM, assinatura/verificação de artefato quando viável, pin de ações por commit confiável, credenciais de CI curtas. Nenhum deploy automático para produção sem gate.
- Defesa contra IA: sinais de abuso independentes da autoria do ataque; rate limiting, detecção de anomalias consultiva, incidentes com revisão humana; teste de falso positivo. Não usar um segundo LLM como única barreira.

## Política de vulnerabilidades

Severidade avaliada por impacto/explorabilidade no ambiente. Críticas: bloquear deploy, conter e corrigir prioritariamente. Altas exploráveis: bloquear até mitigação e avaliação; exceção formal não vale para risco financeiro intolerável. Registrar responsáveis, prazo, evidência de correção. Pentest externo autorizado antes de R2, reteste após correção. Cyber Range só em ambiente isolado e sintético, sem carga/ataques externos.

## Conciliação sintética

Usar apenas CSV v1 fictício e motivos sem dados pessoais. Não registrar conteúdo, motivos, credenciais nem fingerprints em logs. Separar credenciais de importação e decisão. A verificação compara IDs de clientes autenticados e não identifica pessoas com várias credenciais. O escopo reconciliation:decide exige revisão humana antes de provisionamento fora dos testes. Após falha de comunicação, reenviar os mesmos bytes no mesmo tenant. Preservar o histórico e encaminhar conflitos para revisão conforme o [ADR 021](../architecture/adr/021-reconciliation-persistence-api.md).
