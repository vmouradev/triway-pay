# Checklist de lançamento e gates

Nenhum item marcado automaticamente. Cada caixa requer responsável, data, link para evidência e aprovação. Falha crítica impede avanço; não confundir sandbox com produção.

## R0 — demo pública sintética
- [ ] Build e testes reproduzíveis; sem dados/segredos reais.
- [ ] PSP fake, idempotência, ledger e falhas testados.
- [ ] Demo isolada, quotas, limites de carga, reset seguro.
- [ ] Licença e divulgação de vulnerabilidades definidas; documentação de limitações.

## R1 — piloto somente leitura
- [ ] Contrato de piloto e autorização de dados; jurídico/LGPD revisados.
- [ ] Identidade, MFA admin, tenant, egress, retenção, backups e restore.
- [ ] Conector de leitura com credencial sem escrita; sem cobrança/estorno real.
- [ ] Revisão de segurança proporcional ao risco, remediação e suporte definido.
- [ ] Métricas de conciliação, registro de divergências e feedback acordados.
- [ ] IA opcional: fornecedor avaliado, dataset aprovado, ferramentas read-only.

## R2 — piloto transacional real
- [ ] Enquadramento jurídico/regulatório e contratos PSP aprovados.
- [ ] Escopo PCI DSS avaliado e evidências aplicáveis obtidas.
- [ ] Homologação PSP, idempotência, Unknown, refund, webhook e conciliação.
- [ ] Pentest independente e revisão de criptografia; críticos e altos exploráveis tratados.
- [ ] RPO/RTO e recuperação PSP após restore demonstrados.
- [ ] Monitoramento, alertas, suporte, responsáveis, limites financeiros e kill switch operacional testado.
- [ ] Billing, contratos, SLA realista, processo de incidente e saída de cliente.
- [ ] Aprovação humana formal de go/no-go; rollout limitado e rollback/forward-fix.

## R3 — expansão
- [ ] Segundo PSP e roteamento testados para estados incertos.
- [ ] Novos meios/split/recorrência homologados com regras próprias.
- [ ] VAEP e risco avaliados e aprovados; escrita de agente só por autorização específica.
- [ ] Capacidade de suporte e segurança proporcional a novos clientes.

## O que falta trocar para produção

Fora de Development o Host recusa iniciar enquanto qualquer componente abaixo estiver ativo ([ADR-032](../architecture/adr/032-host-operability.md)). A mensagem de erro lista o nome e a chave, nunca valores. Nenhum dos substitutos existe neste repositório: a tabela diz o que cada um precisa, não afirma que esteja pronto.

| Componente de desenvolvimento | Chave | O que a produção precisa |
| --- | --- | --- |
| Contas de PSP de desenvolvimento | `Psp:Mode`, `Psp:Provider` | Adaptador `IPaymentProvider` e `IPaymentAccountResolver` do PSP contratado, com homologação, idempotência e consulta por chave (ADR-023) |
| PSP Fake | `Psp:Mode=Fake` | O mesmo adaptador real |
| PSP local (simulador e webhook) | `Psp:Provider=LocalPsp`, `Webhook:Secret` | Adaptador e verificação de webhook do PSP real |
| Chave de auditoria de desenvolvimento | `Psp:Mode=Fake` | `IAuditCommitmentKey` em KMS ou HSM, com rotação e custódia |
| KEK de desenvolvimento | ausência de `Webhooks:Vault:*` | Vault Transit ou KMS gerenciado, token fora de arquivos |
| Login local | `App:LocalDev` | IdP (OIDC) com MFA para o app do lojista |
| Tenant e usuário de desenvolvimento | `App:LocalDev` | Provisionamento real de tenants e usuários |
| Proteção de dados efêmera | sempre | Anel de chaves persistente, protegido e compartilhado entre instâncias |

Além da troca, a implantação precisa de `Hosting:TrustedProxies` correto atrás de proxy, TLS e HSTS no proxy (ou `Hosting:RequireHttps`), sondas `/health/live` e `/health/ready` restritas à rede interna, métricas, alertas, teste de carga e os gates R1 a R3 acima. Nada disso foi medido ou verificado aqui.

A stack em contêineres ([ADR-034](../architecture/adr/034-stack-docker-laboratorio.md), [guia](07-stack-docker-local.md)) existe só para laboratório local: o Host roda em Development de propósito e não atende nenhum item acima. Falta, para produção, um Dockerfile e uma composição próprios, sem os componentes de desenvolvimento, e a varredura de vulnerabilidades da imagem, que não foi feita.

## Registro de decisão

Release / commit / ambiente / riscos abertos / responsáveis / evidências / decisão GO ou NO-GO / data / revisão. O fundador não deve assinar sozinho atestados que exigem profissional independente ou qualificado.
