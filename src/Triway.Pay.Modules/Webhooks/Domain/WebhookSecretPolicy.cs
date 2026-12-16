namespace Triway.Pay.Modules.Webhooks.Domain;

public enum RetirementRequest { Scheduled, Immediate }

public static class WebhookSecretPolicy
{
    public const int MaxValidKeys = 5;
    public static readonly TimeSpan MinOverlap = TimeSpan.FromHours(24);
    public static readonly TimeSpan MaxOverlap = TimeSpan.FromDays(7);
}
