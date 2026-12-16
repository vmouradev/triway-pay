# ADR-020 — Núcleo VAEP em simulação

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027). O texto de status original abaixo é histórico.

**Proposta** para [009](../../../specs/009-ai-security-vaep/spec.md), B23 e FR-18. Pendente de revisão humana.

## Decisão e fronteiras

Uma biblioteca .NET 10 só com BCL implementa a simulação do [desenho VAEP](../../ai/03-vaep.md). Nenhum projeto de produção a referencia. A regra de arquitetura inspeciona os projetos de src e as dependências compiladas do núcleo. Seguindo os ADRs 004 e 006, não há chamada a LLM, rede, banco, API, Host, Audit ou fluxo financeiro. A exceção operacional do ADR-012 não se aplica.

O chamador confiável fornece a identidade já autenticada, uma aprovação humana já autenticada quando necessária, a política do tenant, o relógio e a versão opaca do estado atual. IDs são GUIDs não vazios. O núcleo verifica igualdade de tenant e solicitante, segregação de pessoas e vínculo ao digest. Não comprova a origem dessas credenciais. O único destino do recibo é a simulação v1.

A [política sintética](../../security/06-vaep-policy.md) nega por padrão. A versão precisa mudar com cada alteração. Erro ou ausência na resolução ou avaliação nega a operação. Uma proposta de escrita requer aprovação do digest exato mesmo na simulação. Somente uma decisão favorável produz recibo com Simulation igual a true.

## Integridade

O formato interno v1 segue a ideia de ordem fixa do Audit, sem dependência entre módulos. BinaryWriter grava strings UTF-8 com comprimento em bytes prefixado em 7 bits, GUIDs N minúsculos, inteiros little-endian, booleanos em um byte e instantes em ticks UTC. O vetor de teste fixa essa convenção.

- SHA-256 da BCL sobre vaep.intent.v1, tenant, solicitante, ferramenta Int32, quantidade Int32, valor mínimo Int64, moeda Int32, intenção, nonce, solicitação, expiração e fingerprint. Cada parâmetro leva um indicador de presença seguido do valor ou zero. Digest hexadecimal maiúsculo.
- A assinatura cobre vaep.simulation.v1, tenant, solicitante, digest, versão, decisão e motivo Int32, presença de aprovação e, se presente, tenant, aprovador e digest, depois nonce, emissão, expiração, simulação, kid e algoritmo. Apenas a assinatura fica fora. IReceiptSigner e IReceiptVerifier isolam ECDSA P-256 com SHA-256 (ES256, P1363). Só os testes geram chaves efêmeras por tenant. O verificador usa a chave pública local e exige o kid confiável dessa chave no tenant. Não há busca remota.

Após os limites estruturais, o executor verifica assinatura, kid, validade, vínculo ao intent, uso prévio do nonce, identidade, versão e regras vigentes e estado atual. O teste inicial de replay usa o tenant autenticado. A operação final de INonceStore testa novamente e registra o efeito sintético sob a mesma trava, com chave (tenant, nonce). A assinatura não serve de identificador. Cada emissão e execução passa por IVaepAuditSink com resultado tipado, sem parâmetros ou assinatura.

## Alternativas e riscos

Confiar em texto de um agente ou numa aprovação sem digest permitiria trocar parâmetros. Aceitar só a assinatura ignoraria revogação por versão e mudança de estado. Integrar persistência, ferramentas reais ou chaves de produção anteciparia decisões de segurança ainda abertas.

A memória é volátil, local e limitada. Reinício ou múltiplas instâncias invalidam a garantia de consumo único. A auditoria circular pode perder histórico e é separada do efeito. Política e estado são snapshots fornecidos pelo chamador, sem transação externa. Não há prova de presença humana, revogação individual, proteção contra conluio ou continuidade de chaves. TC-08 e TC-12 têm cobertura sintética. TC-15 tem evidência estrutural de isolamento.

## Decisão humana obrigatória

Antes de qualquer escrita real, definir matriz de ferramentas, alçadas, quem pode aprovar e autenticação, revogação, gestão de chaves e KMS/HSM atrás das portas. Exigir novo gate com threat model específico, avaliação adversarial defensiva, revisão independente de autorização e criptografia, persistência atômica de nonce e efeito, auditoria durável e recuperação. Este ADR não autoriza integração nem produção.

## Revisão independente: limites aceitos e pré-requisitos (decisão humana antes de qualquer escrita real)

- **Aprovação sem autenticação (alta):** `Approval` é um DTO; o núcleo confere tenant, aprovador distinto do solicitante e digest, mas quem chama `Issue` poderia forjar um aprovador do mesmo tenant. Antes de qualquer uso real é preciso decidir como a aprovação será provada (token ou assinatura do aprovador). Sem quórum, sem papel do aprovador e sem expiração própria (limitada ao TTL da intenção, 5 min).
- **Chave ligada ao `kid`:** `IReceiptVerifier.Verify` recebe o `kid` (corrigido nesta revisão); a rotação e a revogação reais dependem do KMS.
- **Nonce store em memória:** quando lotada, nunca libera espaço (negação até reiniciar) e o reinício reabre replay de recibos ainda válidos (TTL de até 5 min). O armazenamento real deve guardar `ExpiresAt`, purgar só expirados e ser atômico e persistente.
- **Auditoria em memória:** anel global de 4096 entradas; um tenant ruidoso expulsa evidência de outros. A auditoria real precisa de cota por tenant e persistência. Falha do sink não altera a decisão já tomada nesta fatia.
- **TOCTOU** entre revalidação e registro do efeito é inerente à simulação em memória; ECDSA P1363 é maleável, mas a proteção contra replay usa o nonce, não a assinatura. A verificação de assinatura roda antes das checagens baratas (superfície de DoS a rever).
