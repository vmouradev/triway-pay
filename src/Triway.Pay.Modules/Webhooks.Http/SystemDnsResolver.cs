using System.Net;
using System.Net.Sockets;
using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Modules.Webhooks.Http;

public sealed class SystemDnsResolver : IDnsResolver
{
    public async ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        // Contrato: cancelamento vira lista vazia. Quem chama deve reverificar o próprio token
        // antes de tratar "sem endereços" como resultado (o WebhookDeliveryProcessor faz isso).
        try
        {
            return await Dns.GetHostAddressesAsync(host, cancellationToken);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or OperationCanceledException or TimeoutException)
        {
            return [];
        }
    }
}
