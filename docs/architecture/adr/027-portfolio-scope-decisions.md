# ADR-027: Decisões de escopo do portfólio

**Status** — Decidida pelo responsável do produto (Victor Moura) em 2026-12-16, por instrução em chat, que também autorizou agentes a decidir política financeira neste projeto de portfólio. Redigida por agente. É decisão de um único mantenedor. Não houve revisão de terceiros, de contador, de jurídico ou de segurança externa.

## Contexto

O Triway Pay é um projeto de portfólio. Não há cliente, dinheiro real, contrato com PSP nem operação em produção. A documentação e o código devem refletir isso sem afirmar capacidades inexistentes.

## Decisões

1. **Natureza do projeto.** Demonstração técnica. Nenhuma transação real, certificação, conformidade regulatória ou prontidão de produção é afirmada. O README e a spec 011 devem manter esse aviso.
2. **PSP.** O simulador local (ADR-024 e ADR-025) é o adaptador de referência. Nenhum PSP real é integrado. A comparação em `docs/operations/04-psp-comparison.md` fica como estudo e não como escolha. Um PSP real só entra com contrato, credenciais de sandbox e novo ADR.
3. **Rotação de credenciais (ADR-026).** Quem pode rotacionar: usuário com papel Admin do próprio tenant e a plataforma para credenciais `ops`. A futura rota usará um escopo dedicado de gestão de credenciais, ainda não implementado. Sem expiração automática. Recomendação documentada de rotação manual a cada 90 dias, com graça padrão de 24 horas.
4. **Chave de auditoria.** A chave efêmera de desenvolvimento é a única existente. Custódia em KMS e checkpoints automáticos ficam fora do escopo e declarados como não implementados.
5. **Papéis e escopos.** Mantém-se o mapeamento atual: Viewer lê pagamentos e conciliação, sem razão; Operator lê o razão e escreve conciliação; Admin soma webhooks e outbox. `reconciliation:decide` não é concedido a nenhum papel de usuário e permanece para credenciais de API explícitas.
6. **Contabilidade.** O plano de contas e a política de lançamento de estorno são didáticos, sem validação contábil. Não servem para escrituração real.
7. **Fora de escopo.** Precificação e cobrança (spec 012), aprovador autenticado e KMS (spec 009), OIDC e MFA, rate limit geral, implantação e observabilidade de produção.
8. **Código legado.** Os projetos `PaymentGateway.*` (esqueleto herdado da versão inicial, fora do Triway Pay) foram removidos na limpeza de portfólio, junto com o pacote de escopo `.zip` e o documento de estado de 2026-12-14, ambos preservados no histórico do Git.
9. **Ratificação e autoridade.** ADRs 007 a 026 foram aceitos como referência do portfólio, com o status original preservado como histórico em cada arquivo, e a constituição foi ratificada. O princípio VIII da constituição ganhou exceção explícita: neste projeto, agentes podem decidir políticas financeiras e de segurança, registradas em ADR, sem validade para uso real.

## Consequências

A documentação pode ser lida como estudo de arquitetura verdadeiro sobre o que está implementado e testado. Qualquer uso real exige reabrir as decisões 2, 3, 4 e 6 com as revisões externas correspondentes.
