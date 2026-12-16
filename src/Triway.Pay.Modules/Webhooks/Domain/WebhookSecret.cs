namespace Triway.Pay.Modules.Webhooks.Domain;

public enum WebhookSecretState { Current, Overlapping, Retired }

public sealed record WebhookSecret(string KeyId, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt,
    DateTimeOffset? SupersededAt)
{
    public WebhookSecretState State => RetiredAt.HasValue ? WebhookSecretState.Retired :
        SupersededAt.HasValue ? WebhookSecretState.Overlapping : WebhookSecretState.Current;

    public bool CanVerify(DateTimeOffset now) => State switch
    {
        WebhookSecretState.Current => true,
        WebhookSecretState.Overlapping => now - SupersededAt < WebhookSecretPolicy.MaxOverlap,
        WebhookSecretState.Retired => false,
        _ => throw new ArgumentOutOfRangeException(nameof(State))
    };

    public bool CanRetire(DateTimeOffset now, RetirementRequest mode) =>
        State == WebhookSecretState.Overlapping && CanVerify(now) && (mode switch
        {
            RetirementRequest.Scheduled => now - SupersededAt >= WebhookSecretPolicy.MinOverlap,
            RetirementRequest.Immediate => true,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        });
}
