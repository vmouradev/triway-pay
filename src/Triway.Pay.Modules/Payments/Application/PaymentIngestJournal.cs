using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public sealed record PaymentIngestRecord(Guid PaymentId, TenantId TenantId, string Operation, string IdempotencyKey,
    CreatePaymentRequest Request, DateTimeOffset AcceptedAtUtc);

public interface IPaymentIngestEntry
{
    PaymentIngestRecord Record { get; }

    int DeliveryAttempt { get; }

    Task AckAsync(CancellationToken cancellationToken);

    Task RetryLaterAsync(TimeSpan delay, CancellationToken cancellationToken);

    Task RejectAsync(string reasonCode, CancellationToken cancellationToken);
}

public interface IPaymentIngestJournal
{
    Task AppendAsync(PaymentIngestRecord record, CancellationToken cancellationToken);

    Task<IReadOnlyList<IPaymentIngestEntry>> FetchAsync(int maxCount, TimeSpan maxWait,
        CancellationToken cancellationToken);
}
