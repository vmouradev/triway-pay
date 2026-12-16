using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Modules.Webhooks.Domain;

public enum WebhookDeliveryState { Pending, Delivered, Failed, Exhausted }

public sealed class WebhookDelivery
{
    public Guid Id { get; private init; } = Guid.NewGuid();
    public Guid TenantId { get; }
    public Guid? EndpointId { get; }
    public string EventId { get; }
    public string DestinationUrl { get; }
    public ReadOnlyMemory<byte> Body { get; }
    public WebhookDeliveryState State { get; private set; } = WebhookDeliveryState.Pending;
    public int Attempts { get; private set; }
    public DateTimeOffset? NextAttemptAtUtc { get; private set; }
    public WebhookSendResult? LastResult { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public WebhookDelivery(Guid tenantId, string eventId, string destinationUrl, ReadOnlySpan<byte> body,
        DateTimeOffset createdAtUtc, Guid? endpointId = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        if (!WebhookSignatureFormat.IsIdentifier(eventId))
            throw new ArgumentException("Invalid event ID.", nameof(eventId));
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationUrl);
        // Limite do índice UNIQUE (btree) e de URLs razoáveis; o banco repete a regra.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(destinationUrl.Length, 2048, nameof(destinationUrl));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(body.Length, 256 * 1024, nameof(body));
        TenantId = tenantId;
        EndpointId = endpointId;
        EventId = eventId;
        DestinationUrl = destinationUrl;
        Body = body.ToArray();
        CreatedAtUtc = UpdatedAtUtc = createdAtUtc.ToUniversalTime();
        NextAttemptAtUtc = CreatedAtUtc;
    }

    public static WebhookDelivery RestorePending(Guid id, Guid tenantId, string eventId, string destinationUrl,
        byte[] body, int attempts, DateTimeOffset createdAtUtc, DateTimeOffset updatedAtUtc, DateTimeOffset nextAttemptAtUtc,
        Guid? endpointId = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegative(attempts);
        ArgumentOutOfRangeException.ThrowIfLessThan(updatedAtUtc, createdAtUtc);
        ArgumentOutOfRangeException.ThrowIfLessThan(nextAttemptAtUtc, updatedAtUtc);
        return new(tenantId, eventId, destinationUrl, body, createdAtUtc, endpointId)
        {
            Id = id,
            Attempts = attempts,
            LastResult = attempts == 0 ? null : WebhookSendResult.RetryableFailure,
            UpdatedAtUtc = updatedAtUtc.ToUniversalTime(),
            NextAttemptAtUtc = nextAttemptAtUtc.ToUniversalTime()
        };
    }

    public void Record(WebhookSendResult result, DateTimeOffset now, WebhookRetryPolicy retry)
    {
        EnsureDue(now);
        var attempt = checked(Attempts + 1);
        var delay = retry.NextDelay(result, attempt);
        var next = now.ToUniversalTime() + delay;
        State = result switch
        {
            WebhookSendResult.Delivered => WebhookDeliveryState.Delivered,
            WebhookSendResult.PermanentFailure or WebhookSendResult.Blocked => WebhookDeliveryState.Failed,
            WebhookSendResult.RetryableFailure => next.HasValue
                ? WebhookDeliveryState.Pending : WebhookDeliveryState.Exhausted,
            _ => throw new ArgumentOutOfRangeException(nameof(result))
        };
        Attempts = attempt;
        LastResult = result;
        UpdatedAtUtc = now.ToUniversalTime();
        NextAttemptAtUtc = next;
    }

    public void Defer(DateTimeOffset now, TimeSpan delay)
    {
        EnsureDue(now);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(delay, TimeSpan.Zero);
        NextAttemptAtUtc = now.ToUniversalTime() + delay;
        UpdatedAtUtc = now.ToUniversalTime();
    }

    private void EnsureDue(DateTimeOffset now)
    {
        if (State != WebhookDeliveryState.Pending || now < NextAttemptAtUtc)
            throw new InvalidOperationException("Delivery is not due.");
    }
}
