# Conselho de decisões pendentes (2026-12-14)

Quatro conselheiros automatizados, somente leitura, analisaram as decisões abertas do `08-estado-do-projeto.md` (fotografia de 2026-12-14, removida na limpeza de portfólio e preservada no histórico do Git). **São pareceres, não decisões**: dinheiro, autorização, chaves e licenciamento exigem revisão humana (AGENTS.md), e nada aqui foi aprovado. Preços e licenças vieram de busca na web em 2026-12-14, em boa parte por resumos de terceiros, e **precisam ser conferidos nas páginas oficiais** antes de decidir. Nada aqui é parecer jurídico.

## 1. Ratificação dos ADRs 007 a 013

Conselheiro de arquitetura, conferindo ADR × código.

| ADR | Parecer | Condição |
|---|---|---|
| 011 tenant suspenso (403) | Ratificar | Plano de comunicação do contrato antes de produção |
| 007 assinatura de webhook | Ratificar com ajuste | Texto de retry corrigido (feito neste PR); decidir formato próprio × padrão externo (ex.: Standard Webhooks) |
| 008 quarentena do outbox | Ratificar com ajuste | Valores atuais registrados (feito neste PR) |
| 009 retry e lease | Ratificar com ajuste | Janela real é cerca de 45 h, não "24 a 72 h" (corrigido neste PR e no doc 08) |
| 013 desativação automática | Ratificar | Aceitar a janela de 5 dias contada da primeira falha |
| 012 operação da plataforma | Ratificar com condições | Decidir a auditoria da **leitura** cross-tenant; sem MFA, sem rate limit e sem papéis de banco, restringir a desenvolvimento |
| 010 segredos | Ratificar parcial | Vale só para o Vault Transit local; o KMS de produção é outra decisão |

Ordem sugerida: constituição (também está "proposta"; ratificar ADRs sem ela é incoerente) → 011 → 007, 008, 009 → 013 → 012 → 010. Nada disso depende de terceiros, exceto 010 (KMS e licença).

Divergências encontradas e confirmadas no código: política de retry do webhook (9 tentativas, 30 s a 24 h; `WebhookRetryPolicy.cs`) e do outbox (20 tentativas, teto 3600 s; `OutboxRetryPolicy.cs`). O que o conselheiro **não** conferiu: testes, migrações, anti-SSRF, envelope de cifragem e a rota ops sem autenticação.

## 2. Autenticação de usuários no app (OIDC)

Hoje só existem credenciais de serviço. **Recomendação: login local de desenvolvimento atrás de uma porta já desenhada para OIDC, com Keycloak no Compose como primeiro adaptador real**; BFF com cookie (token no servidor), não token no navegador.

| Opção | Custo | Observação |
|---|---|---|
| Login local (só Development) | 0 | Sem MFA; guarda de ambiente obrigatória e testada |
| Keycloak self-hosted | 0 + infraestrutura | Apache 2.0; OIDC puro, baixo lock-in |
| Entra External ID | cota gratuita por MAU (conferir) | MFA como adicional pago, preço não lido |
| Auth0 | cota gratuita por MAU (conferir) | O que o plano grátis inclui de MFA não foi verificado |
| Zitadel | cota incerta | AGPL 3.0 desde a v3 |

Arquitetura mínima: porta `IUserAuthenticator` no módulo Identity; tabela de vínculo `(issuer, subject) → tenant, papéis` mantida pelo Triway; **tenant sempre do banco**, nunca de claim livre; papéis mapeados para escopos pelo Identity, `ops:*` só no tenant da plataforma; a política de autorização hoje exige `ApiClient` e precisa ser generalizada sem enfraquecer as checagens atuais.

Riscos: cookie `HttpOnly`/`Secure`/`SameSite`, revogação checada a cada requisição, antiforgery em todo POST, troca de tenant auditada, PKCE e validação de `iss`/`aud`/`nonce`, login de desenvolvimento nunca em produção. **Não resolve** MFA de administrador (exigência de produção) nem a exceção do ADR-012. Qualquer provedor OIDC exige o pacote `Microsoft.AspNetCore.Authentication.OpenIdConnect`, NuGet novo que precisa de justificativa, licença e versão fixa. Não verificado: modo de hospedagem do Blazor (Server × WASM, a spec 006 não define).

## 3. Chaves (KMS/Vault), licença e hospedagem

**Recomendação agora (portfólio): não hospedar nada**; manter Vault ou OpenBao em Docker local, com a porta `IKeyEncryptionKey` como seguro contra troca. **Depois (produção real): KMS gerenciado de nuvem (o conselheiro sugeriu AWS KMS)**, sem unseal nem VM, com o contexto `tenant:<id>/endpoint:<id>` virando contexto de criptografia, via adaptador novo.

| Opção | Custo (a conferir) | Risco |
|---|---|---|
| HCP Vault | sem camada gratuita encontrada | custo |
| OpenBao/Vault em VM gratuita | 0 + operação | unseal, TLS, backup, política mínima; perder a chave torna os segredos irrecuperáveis; VM ociosa pode ser recuperada pelo provedor |
| AWS KMS | quase gratuito, não gratuito | adaptador novo |
| Google Cloud KMS, Azure Key Vault, OCI Vault | sem gratuidade útil encontrada / não verificado | adaptador novo |

Licença: o Vault 2.2.2 usa BUSL-1.1; o conselheiro leu a concessão de uso e entende que uso interno em produção é permitido, exceto oferecer o Vault a terceiros para competir com os produtos pagos da fornecedora. Um gateway que só o usa internamente parece fora da restrição. **Precisa de advogado** se o Triway for vendido como SaaS que exponha cofre ou KMS, ou distribuir o Vault embutido. OpenBao (MPL-2.0) elimina a dúvida, mas a compatibilidade do Transit (contexto derivado, formato `vault:v1:`) **só pode ser afirmada depois de rodar o teste de integração contra ele**; esse teste ainda não foi feito.

## 4. Escolha do PSP (Brasil)

**Esta é a análise mais fraca**: o conselheiro só leu resumos de busca e marcou quase tudo como "não confirmado". Trate como pista, não como conclusão.

Tendência: **Mercado Pago (Checkout Pro + Pix)**, por ser o único com webhook assinado por HMAC confirmado (`x-signature`) e checkout hospedado em reais; Asaas como reserva (sandbox claro, mas sem assinatura HMAC, só token fixo); Stripe tem a melhor documentação, mas a elegibilidade de Pix é incerta. Pagar.me, Efi e Adyen não foram pesquisados a fundo.

Não confirmado, a ler na documentação oficial antes de decidir: sandbox do Checkout Pro sem conta real, consulta/cancelamento/estorno, nome do cabeçalho de idempotência, exigência de CNPJ/KYC para testar e termos sobre uso em portfólio.

Lacunas da porta `IPaymentProvider` (do conselheiro, a confirmar no código): verificação de webhook de entrada (cabeçalhos + corpo bruto), URL de checkout hospedado ou QR Pix no resultado da criação, cancelamento de pendente, e mapeamento da chave de operação para a referência externa do PSP. Riscos que exigem humano: termos e KYC do PSP, escopo PCI mesmo com checkout hospedado, obrigações de Pix perante o Banco Central, LGPD sobre CPF/CNPJ em logs e fixtures. Credencial real só entra com aprovação humana.

## O que você precisa decidir

1. Ratificar a constituição e os ADRs, na ordem acima, ou apontar o que discorda.
2. OIDC: aprovar a porta + login de desenvolvimento + Keycloak local, e o pacote OpenIdConnect (licença MIT, versão a fixar).
3. KMS: confirmar "sem hospedagem agora" e, para produção, qual nuvem; revisão jurídica da BUSL só se o produto for comercializado como SaaS.
4. PSP: ler a documentação oficial de 2 ou 3 candidatos e escolher; só então ajustar a porta.
5. Auditoria da leitura cross-tenant do operador (ADR-012).
