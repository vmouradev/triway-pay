using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Application;

public interface IPaymentLister
{
    Task<PaymentListResult> ListAsync(TenantId tenant, string? state, string? cursor, int? limit, CancellationToken ct);
}

public interface IPaymentListStore
{
    Task<IReadOnlyList<PaymentSummary>> ListAsync(TenantId tenant, PaymentState? state,
        PaymentPosition? after, int take, CancellationToken ct);
}

public sealed record PaymentPosition(DateTimeOffset CreatedAt, Guid Id);
public sealed record PaymentSummary(Guid Id, PaymentState State, long AmountMinor, string Currency, DateTimeOffset CreatedAt);
public sealed record PaymentPage(IReadOnlyList<PaymentSummary> Items, string? NextCursor);
public enum PaymentListOutcome { Listed, InvalidRequest }

public sealed record PaymentListResult
{
    private PaymentListResult(PaymentListOutcome outcome, PaymentPage? page = null) =>
        (Outcome, Page) = (outcome, page);

    public PaymentListOutcome Outcome { get; }
    public PaymentPage? Page { get; }
    public static PaymentListResult Listed(PaymentPage page) => new(PaymentListOutcome.Listed, page);
    public static PaymentListResult InvalidRequest { get; } = new(PaymentListOutcome.InvalidRequest);
}
