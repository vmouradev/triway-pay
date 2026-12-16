# Catálogo VAEP — política sintética v1

Exemplo de teste com VaepPolicy(1, 10, 500). Todos os IDs e estados são sintéticos. Allow autoriza somente o registro local de um efeito simulado.

| Ferramenta | Classe | Parâmetros exatos | Regra |
|---|---|---|---|
| Inspect | Leitura simulada | Count inteiro de 1 a 10 | Sem aprovação |
| Propose | Escrita simulada | AmountMinor inteiro de 1 a 500 centavos e Currency igual a Brl | Uma aprovação humana do mesmo tenant, distinta do solicitante e vinculada ao digest |

Não há arredondamento, texto livre, PII ou segredos nos parâmetros. Qualquer ferramenta desconhecida, moeda diferente ou limite inválido nega. Sem aprovação em Propose, RequiresApproval impede emissão. Aprovação divergente nega. Política ausente ou com exceção devolve PolicyUnavailable. Mudança de versão devolve PolicyChanged. Mesmo com a mesma versão os limites são reavaliados.

## Limites

- Versão Int32 positiva. O construtor aceita tetos de 1 a 100 itens e de 1 a 1.000.000 centavos. A intenção dura até cinco minutos, com expiração exclusiva. Identificadores, nonce e fingerprint são GUIDs. Gerar nonce novo por intenção.
- Dois schemas fixos, três campos opcionais tipados, até uma aprovação, digest de 64 caracteres hexadecimais, kid de 1 a 64 caracteres ASCII alfanuméricos ou ponto, hífen e sublinhado. Algoritmo ES256 e assinatura de 64 bytes em 128 caracteres hexadecimais maiúsculos. Sem entrada de documentos arbitrários.
- Até 64 tenants com 256 nonces e efeitos cada, configuráveis para menos. Ao lotar, Capacity impede novas entradas sem expulsar nonces. A auditoria guarda os 4.096 registros mais recentes por instância com consulta filtrada por tenant. Não reutilizar a instância como armazenamento durável.

Ver [ADR-020](../architecture/adr/020-vaep-core.md) para as premissas de confiança e os gates humanos.
