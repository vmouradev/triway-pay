using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Application;

public interface IProviderUpdateHandler
{
    /// <summary>The caller authenticates the provider and resolves the account's tenant.</summary>
    Task HandleAsync(string provider, Guid eventId, TenantId tenant, Guid accountId, string operationKey,
        CancellationToken ct);
}

public sealed class ProviderUpdateHandler(IProviderEventStore events, PaymentAttemptProcessor processor,
    IOperationalLog log) : IProviderUpdateHandler
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    // Keep the sender's client timeout (tools/Triway.Pay.LocalPsp/WebhookSender.cs) above this value.
    public async Task HandleAsync(string provider, Guid eventId, TenantId tenant, Guid accountId,
        string operationKey, CancellationToken ct)
    {
        if (await events.AcceptAsync(provider, eventId, tenant, accountId, operationKey, ct) is not { } payment)
            return;

        // The query must not die with the sender's request: an aborted call would record Unknown on a Pending payment.
        using var query = new CancellationTokenSource(QueryTimeout);
        try
        {
            var result = await processor.RequeryAsync(tenant, payment, accountId, operationKey, query.Token);
            if (result is not (PaymentAttemptResult.Processed or PaymentAttemptResult.AlreadyProcessed))
                throw new InvalidOperationException($"Payment requery failed: {result}.");
        }
        catch (Exception exception)
        {
            log.TryError("payment.webhook.query_failed", exception, new Dictionary<string, string>());
            await TryReleaseAsync(provider, eventId);
            throw;
        }
    }

    // A failed release must not hide the original error: the receipt stays and recovery of open attempts takes over.
    private async Task TryReleaseAsync(string provider, Guid eventId)
    {
        try
        {
            using var cleanup = new CancellationTokenSource(QueryTimeout);
            await events.ReleaseAsync(provider, eventId, cleanup.Token);
        }
        catch (Exception exception)
        {
            log.TryError("payment.webhook.release_failed", exception, new Dictionary<string, string>());
        }
    }
}
