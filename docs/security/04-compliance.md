# Compliance e limites de produção (Brasil)

Este documento é checklist de engenharia, não parecer jurídico, certificação ou autorização regulatória. Revisar normas vigentes e contratos com especialistas antes de operar.

| Tema | Trabalho necessário | Gate |
|---|---|---|
| Banco Central | Mapear fluxo de recursos, responsabilidades, PSP, contratos e enquadramento; analisar Resoluções BCB 80/81 e alterações, incluindo 494/495 de 2025 | Parecer e contrato antes de transação real |
| PCI DSS | Escopo formal com adquirente/PSP e especialista; checkout hospedado e tokenização, sem PAN/CVV; avaliar impacto da plataforma sobre página e ambiente de pagamento | Evidência de escopo e validação aplicável |
| LGPD | Inventário de dados, papéis controlador/operador, base legal, direitos, retenção, suboperadores, transferências internacionais, incidentes, contratos | Antes de dados reais |
| Segurança | Pentest, revisão de criptografia, remediação, política de acesso e incidentes | Antes de R2 |
| Contabilidade | Validar plano de contas, reconciliação, taxas e estornos com profissional | Antes de relatório financeiro usado comercialmente |
| Marca/IP | Busca INPI, domínio, contratos laborais e licença de dependências/contribuições | Antes de lançamento comercial |
| Cliente | Contrato, SLA, limites, responsabilidade por PSP, suporte, política de encerramento/exportação | Antes de piloto |

Não custodiar fundos é uma decisão de desenho, não dispensa automática de autorização. Não prometer compliance PCI/LGPD ou segurança absoluta. Referências em `../references.md`. Planejar comunicação de incidente conforme obrigação aplicável e orientação jurídica; registrar classificação, impacto, decisão, responsáveis e cronologia.
