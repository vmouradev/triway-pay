using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class WebhookDeliveryProcessor(IWebhookDeliveryStore store, DestinationPolicy policy,
    IWebhookKeyringProvider keyrings, IWebhookTransport transport,
    WebhookRetryPolicy retry, TimeProvider clock, IOperationalLog log, TimeSpan? dnsTimeout = null)
{
    private readonly TimeSpan _dnsTimeout = dnsTimeout?.TotalMilliseconds is < 1 or > 60_000
        ? throw new ArgumentOutOfRangeException(nameof(dnsTimeout))
        : dnsTimeout ?? TimeSpan.FromSeconds(5);

    public Task<int> RunBatchAsync(Guid tenantId, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        cancellationToken.ThrowIfCancellationRequested();
        return store.ProcessDueAsync(tenantId, clock.GetUtcNow(), limit, (item, token) =>
        {
            if (item.TenantId != tenantId)
                throw new InvalidOperationException("Delivery outside authorized tenant.");
            return ProcessAsync(item, token);
        }, cancellationToken);
    }

    private async Task ProcessAsync(WebhookDelivery item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string signature;
        try
        {
            var keys = item.EndpointId is Guid endpointId
                ? await keyrings.GetAsync(item.TenantId, endpointId, token)
                : null;
            token.ThrowIfCancellationRequested();
            if (keys is null)
            {
                DeferSigning(item);
                return;
            }
            signature = new WebhookSigner(keys, clock).Sign(item.EventId, item.Body.Span);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            DeferSigning(item);
            return;
        }

        DestinationDecision decision;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(_dnsTimeout);
            decision = await policy.Evaluate(item.DestinationUrl, limit.Token).AsTask().WaitAsync(limit.Token);
            // A resolver may return an empty answer when its token expires.
            limit.Token.ThrowIfCancellationRequested();
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log("webhook.destination_failed", item, ex);
            item.Record(WebhookSendResult.RetryableFailure, clock.GetUtcNow(), retry);
            return;
        }

        token.ThrowIfCancellationRequested();
        if (decision.Destination is not { } destination)
        {
            // Resolver sem resposta pode ser transitório; só negação de política é definitiva.
            var denied = decision.DenialReason == DestinationDenialReason.NoDnsAddresses
                ? WebhookSendResult.RetryableFailure : WebhookSendResult.Blocked;
            item.Record(denied, clock.GetUtcNow(), retry);
            return;
        }

        token.ThrowIfCancellationRequested();
        WebhookSendResult result;
        try
        {
            result = await transport.SendAsync(destination, item.EventId, item.Body, signature, token);
        }
        catch (Exception ex)
        {
            // A cancelled POST may already have reached the receiver. Commit before propagating cancellation.
            Log("webhook.send_failed", item, ex);
            result = WebhookSendResult.RetryableFailure;
        }
        item.Record(result, clock.GetUtcNow(), retry);
    }

    private void DeferSigning(WebhookDelivery item)
    {
        item.Defer(clock.GetUtcNow(), TimeSpan.FromMinutes(1));
        Log("webhook.signing_unavailable", item, null);
    }

    private void Log(string name, WebhookDelivery item, Exception? error) =>
        log.TryError(name, error, new Dictionary<string, string>
        {
            ["tenantId"] = item.TenantId.ToString("D"),
            ["deliveryId"] = item.Id.ToString("D"),
            ["eventId"] = item.EventId
        });
}
