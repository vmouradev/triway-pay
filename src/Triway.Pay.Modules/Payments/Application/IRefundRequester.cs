using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Application;

public interface IRefundRequester
{
    /// <summary>Atomically reserves the amount, idempotency key and RefundRequested event.</summary>
    Task<RefundRequestResult> RequestAsync(TenantId tenantId, Guid paymentId, Money amount, string idempotencyKey,
        CancellationToken cancellationToken);
}

public enum RefundRequestOutcome
{
    Accepted,
    Conflict,
    PaymentNotFound,
    PaymentNotEligible,
    CaptureReferenceUnavailable,
    InsufficientBalance
}

public sealed record RefundRequestResult(RefundRequestOutcome Outcome, Guid? RefundId = null)
{
    // A replay returns the original acceptance state. Use IRefundReader for the current state.
    public RefundState? AcceptedState => Outcome == RefundRequestOutcome.Accepted ? RefundState.Requested : null;
}
