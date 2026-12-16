namespace Triway.Pay.Modules.Webhooks.Domain;

public static class RedeliveryPolicy
{
    public const int MaxRedeliveries = 10;

    public static bool IsTerminal(WebhookDeliveryState state) =>
        state is WebhookDeliveryState.Delivered or WebhookDeliveryState.Failed or WebhookDeliveryState.Exhausted;
}
