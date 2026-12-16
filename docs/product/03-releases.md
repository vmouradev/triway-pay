# Releases, esforço e limites

| Release | Conteúdo mínimo | Gate | Esforço acumulado ilustrativo |
|---|---|---|---|
| R0 — sandbox | PSP fake, pagamentos/estornos, ledger, idempotência, mensageria, portal mínimo, CryptoLedger inicial, testes, documentação | Dados sintéticos; CI verde; demo reproduzível | 250–400 h para MVP forte |
| R1 — piloto leitura | Importação autorizada de extratos, conciliação, verificador independente, copiloto read-only opcional | Contrato de piloto, segurança e privacidade revisadas; sem escrita em PSP | 500–800 h para piloto, dependendo do escopo |
| R2 — transacional | Primeiro PSP real, checkout hospedado, billing e suporte | Aprovação jurídica/PCI aplicável, pentest, restauração, limites e homologação | Reestimar após R1; não deduzir prazo automático |
| R3 — expansão | Multi-PSP, risk, VAEP, recurring/split conforme suporte, ERP, IA e white label | Testes de contrato e risco de cada módulo; capacidade operacional | 1.200–2.500 h como ordem de grandeza, não orçamento fechado |
| Pesquisa | Ancoragem externa, ML-DSA, grafos, modelos avançados | Experimentos separados do dinheiro real | Sob demanda |

Com 20 horas/semana, 250–400 h correspondem a cerca de 3–5 meses; 500–800 h a 6–10 meses. São hipóteses de dedicação efetiva, não datas de entrega. Auditoria, parceiros e homologações podem ampliar o calendário. Primeiro corte R0: um fluxo completo de Pix simulado, não todos os meios de pagamento.

## Cortes explícitos

Não implementar no R0: cartão real, custódia, blockchain pública, antifraude autônomo, Kubernetes, múltiplos bancos sem necessidade, SOC completo, IA com escrita, Terraform multi-região. Nenhum recurso entra no release se comprometer a correção do núcleo. Candidaturas podem começar antes de R0 completo com evidências honestas.
