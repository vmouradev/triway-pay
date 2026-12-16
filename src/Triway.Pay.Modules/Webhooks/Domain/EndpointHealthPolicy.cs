namespace Triway.Pay.Modules.Webhooks.Domain;

public static class EndpointHealthPolicy
{
    public const int MinimumFailures = 10;
    public static readonly TimeSpan MinimumDuration = TimeSpan.FromDays(5);

    public static bool ShouldDisable(FailureStreak streak, DateTimeOffset now) =>
        streak.Count >= MinimumFailures && now - streak.StartedAt >= MinimumDuration;
}

public readonly record struct FailureStreak(int Count, DateTimeOffset? StartedAt)
{
    public FailureStreak Observe(WebhookDeliveryState state, DateTimeOffset now)
    {
        if (state == WebhookDeliveryState.Delivered)
            return default;
        return state is WebhookDeliveryState.Failed or WebhookDeliveryState.Exhausted
            ? new(checked(Count + 1), StartedAt ?? now) : this;
    }
}
