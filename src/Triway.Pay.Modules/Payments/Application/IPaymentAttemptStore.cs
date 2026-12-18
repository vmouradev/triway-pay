using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public sealed record PaymentAttempt(Guid Id, Guid ProviderAccountId, OperationKey OperationKey,
    ProviderReference? Reference = null);

public sealed record PaymentAttemptSnapshot(PaymentOrder Payment, PaymentAttempt? Attempt);

/// <summary>Persists payment attempts for a tenant already authorized by the caller.</summary>
public interface IPaymentAttemptStore
{
    Task<PaymentAttemptSnapshot?> LoadAsync(TenantId tenantId, Guid paymentId, CancellationToken cancellationToken);

    /// <summary>Commits the attempt and Processing transition together using the previous payment version.</summary>
    Task<bool> TryStartAsync(TenantId tenantId, Guid paymentId, PaymentAttempt attempt, PaymentTransition transition,
        CancellationToken cancellationToken);

    /// <summary>Commits the payment, attempt, transition and outcome events together using the previous version.</summary>
    Task<bool> TryRecordOutcomeAsync(TenantId tenantId, Guid paymentId, PaymentAttempt attempt,
        PaymentTransition transition, CancellationToken cancellationToken);

    /// <summary>Lists open attempts last touched by the cutoff, least recently touched first with a stable tie-breaker.</summary>
    Task<IReadOnlyList<Guid>> ListStuckPaymentIdsAsync(TenantId tenantId, DateTimeOffset cutoffUtc, int limit,
        CancellationToken cancellationToken);

    /// <summary>Moves an open attempt to the back of the recovery queue without changing its state.</summary>
    Task DeferAsync(TenantId tenantId, Guid paymentId, CancellationToken cancellationToken);
}
