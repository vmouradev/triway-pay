using System.Net;

namespace Triway.Pay.Modules.Webhooks.Application;

public interface IDnsResolver
{
    // Return all IPv4 and IPv6 answers, or an empty list on resolution failure.
    ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken);
}
