# ADR-028 — Limite geral da API e do Host

**Status** — Aceita como referência do portfólio em 2026-12-16 (ADR-027).

Decisão do responsável pelo projeto em 2026-12-16. A concorrência da exportação do [ADR-021](021-reconciliation-persistence-api.md) protege uma operação específica. Também precisamos limitar tentativas de autenticação e separar os avisos do PSP do tráfego de clientes.

## Decisão

Usar o middleware de rate limiting do ASP.NET Core e dois limitadores particionados encadeados do framework compartilhado. Cada requisição consome uma única cota de taxa. A reposição do token bucket devolve a capacidade por inteiro a cada minuto, sem fila. Isso permite rajadas, inclusive próximas à reposição. Uma cota distribuída exigiria estado compartilhado e tratamento de indisponibilidade, fora do escopo desta demonstração.

| Configuração | Padrão por minuto | Partição |
| --- | ---: | --- |
| `RateLimiting:Authenticated:PermitPerMinute` | 600 | Tenant e cliente da credencial autenticada. Para cookie autenticado, tenant e usuário em espaço separado. |
| `RateLimiting:Anonymous:PermitPerMinute` | 60 | IP remoto, inclusive credencial inválida |
| `RateLimiting:Webhook:PermitPerMinute` | 300 | IP remoto exclusivo de `/v1/psp/webhooks/...`, mesmo com Bearer |

Aceitar somente inteiros de 1 a 100000 sem sinal ou espaços, com cultura invariável. Valor inválido interrompe a inicialização e a mensagem identifica só a chave e o intervalo.

As sondas do Host em `/health/live` e `/health/ready` terminam no roteamento. O webhook passa pelo limitador antes da verificação de assinatura do [ADR-025](025-local-psp-webhook.md). A consulta prévia de saldo por IP lê as estatísticas do limitador de IP (permissões disponíveis) antes da autenticação, sem cobrar. Uma consulta com zero permissões foi descartada: o token bucket a aceitava com saldo esgotado e o teste de contrato falhava de forma intermitente. Com saldo esgotado, até uma credencial válida desse IP aguarda reposição. Tentativas simultâneas podem iniciar a validação antes de o saldo acabar.

Após autenticação, a identidade validada determina a partição. O tratamento de desafios e recusas consome a cota antes de devolver 401 ou 403. As demais requisições passam pelo limitador global e as exportações autorizadas também disputam as vagas por tenant do ADR-021. A identidade nunca vem de parâmetros enviados pelo cliente.

O contrato v1 acrescenta HTTP 429 com ProblemDetails genérico, `Retry-After` em segundos inteiros positivos e `Cache-Control: no-store`. A recusa por concorrência mantém `ExportConcurrencyLimit`. O limitador não registra corpo, credencial ou chave de partição.

## Limitações e evidência

As cotas são locais e reiniciam com o processo. O framework repõe os tokens e remove partições ociosas. Muitos IPs ativos ainda podem elevar o uso de memória. O endereço vem de `Connection.RemoteIpAddress`, com uma partição comum se ausente. Sem ForwardedHeaders configurado para proxies confiáveis, ignoramos `X-Forwarded-For`. NAT e proxy podem reunir vários usuários na mesma cota.

Os testes de contrato em `GeneralRateLimitTests`, `ReconciliationExportHttpTests` e `OpenApiContractTests` cobrem a escolha da partição, as recusas e a compatibilidade da exportação. Falta medir carga e dimensionar a proteção de borda antes de qualquer uso real.

## Limitações aceitas após a revisão de segurança

- **IPv6:** a chave anônima agrega endereços IPv6 por /64. IPv4 e IPv4 mapeado em IPv6 usam o endereço IPv4.
- **Atrás de proxy ou balanceador:** sem `ForwardedHeaders` com proxies conhecidos configurados, o IP remoto é o do balanceador. Um atacante pode esgotar a cota anônima e a do webhook desse IP e recusar clientes válidos e avisos do PSP. Configurar proxies confiáveis explícitos é pré-requisito de qualquer implantação real: use `Hosting:TrustedProxies` e `Hosting:ForwardLimit` ([ADR-032](032-host-operability.md)). O padrão (lista vazia) ignora `X-Forwarded-For`; o IP de partição passa a ser o do cliente só para conexões vindas dos proxies listados.
- **Concorrência:** a verificação prévia não cobra permissões. Tentativas paralelas podem avaliar a credencial além da cota (60 por minuto mais as requisições em voo). Não é um teto rígido.
- **Sondas de saúde:** `/health/live` e `/health/ready` ficam fora do limite. `/health/ready` consulta o banco; restringir à rede interna na borda.
- **Webhook:** perdeu o `ShortCircuit` para ser cobrado; passa pelo pipeline padrão. O limite roda antes da verificação de assinatura, então tráfego inválido consome a cota do webhook do mesmo IP.
- **`Retry-After`:** conservador, até 60 s, pois o token bucket não desconta o tempo decorrido.
- Cotas locais por instância, sem estado compartilhado.
