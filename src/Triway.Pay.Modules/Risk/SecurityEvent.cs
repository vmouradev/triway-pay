namespace Triway.Pay.Modules.Risk;

public enum EventKind { PaymentAttempt, RefundRequest, AuthFailure, CredentialRevoked }
public enum Channel { Api, User }

/// <summary>The trusted caller supplies both opaque IDs from the authenticated identity.</summary>
public sealed record RiskIdentity
{
    public Guid TenantId { get; }
    public Guid SubjectId { get; }

    public RiskIdentity(Guid tenantId, Guid subjectId)
    {
        if (tenantId == Guid.Empty || subjectId == Guid.Empty)
            throw new ArgumentException("Authenticated tenant and subject are required.");
        TenantId = tenantId;
        SubjectId = subjectId;
    }
}

public sealed record SecurityEvent
{
    public RiskIdentity Identity { get; }
    public EventKind Kind { get; }
    public DateTimeOffset OccurredAt { get; }
    public long? AmountMinor { get; }
    public string? Currency { get; }
    public Channel Channel { get; }

    public SecurityEvent(RiskIdentity identity, EventKind kind, DateTimeOffset occurredAt,
        long? amountMinor = null, string? currency = null, Channel channel = Channel.Api)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(channel))
            throw new ArgumentException("Unknown event category.");
        if (amountMinor.HasValue != (currency != null) || amountMinor <= 0 ||
            currency != null && (!ValidCurrency(currency) || kind is not (EventKind.PaymentAttempt or EventKind.RefundRequest)))
            throw new ArgumentException("Expected a positive minor amount and its currency on a financial event.");
        Identity = identity;
        Kind = kind;
        OccurredAt = occurredAt.ToUniversalTime();
        AmountMinor = amountMinor;
        Currency = currency;
        Channel = channel;
    }

    internal static bool ValidCurrency(string value) =>
        value is { Length: 3 } && value.All(c => c is >= 'A' and <= 'Z');
}
