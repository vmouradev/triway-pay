# Changelog - Triway Pay

## Não lançado

### Fila de entrada e resiliência

- Fila durável de entrada (`IPaymentIngestJournal`) com adaptadores Redpanda/Kafka e NATS, papéis `api`, `worker` e `all` e drenadores paralelos.
- Criação de pagamento nunca recusada por sobrecarga; recusa por limite da política responde 422 antes de enfileirar.
- Pagamento enfileirado e rejeitado: registro da rejeição, `410 Gone` na consulta e tela de falha final no checkout.
- Mensagem malformada vai para a DLQ sem travar a fila; falha permanente é rejeitada depois de 5 entregas.
- Recuperação de tentativas presas por rotação (`updated_at`), com isolamento de falha por item; `Processing` e `Unknown` podem expirar ou cancelar.
- Migrações sem bloquear escrita (índice concorrente e `lock_timeout`).
- Caches opcionais de leitura de pagamento e de credencial, com limite de capacidade; observabilidade OpenTelemetry.

### Checkout e PSP

- Checkout Pix hospedado, sem JavaScript, com Pix copia e cola simulado em Development e página própria para link indisponível.
- Adaptador HTTP de modelo para um PSP real, kit de testes de contrato e proteção contra SSRF e DNS rebinding.
- Proteção de produção: o Host recusa iniciar fora de Development com componentes só de desenvolvimento; matriz em `docs/operations/12-simulado-para-real.md`.

### App do lojista

- Tema escuro em preto e roxo.
- Componentes no padrão shadcn/ui (Badge, Alert e botões).
- Nova identidade visual: barra lateral, painéis e tema roxo, com o logo oficial.
- Refinamento do design: estados vazios, tabelas, filtros, detalhes e login.
- Redesign aprovado do app do lojista.

### Documentação

- README novo com capturas de tela, diagramas e tecnologias.
- Templates de pull request e de issue, guia de contribuição, CODEOWNERS, glossário e FAQ.

### Infraestrutura

- Stack de laboratório em contêineres (Docker).
- Licença MIT.
