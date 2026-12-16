namespace Triway.Pay.Modules.Payments.Domain;

public sealed record PaymentTransition(
    PaymentState From,
    PaymentState To,
    string Source,
    string Reason,
    DateTimeOffset OccurredAtUtc,
    Guid EventId,
    long Version);
