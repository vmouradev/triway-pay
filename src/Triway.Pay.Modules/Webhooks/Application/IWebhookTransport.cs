namespace Triway.Pay.Modules.Webhooks.Application;

public enum WebhookSendResult
{
    Blocked,
    Delivered,
    RetryableFailure,
    PermanentFailure
}

public interface IWebhookTransport
{
    Task<WebhookSendResult> SendAsync(ValidatedDestination destination, string eventId,
        ReadOnlyMemory<byte> body, string signatureHeader, CancellationToken cancellationToken = default);
}
