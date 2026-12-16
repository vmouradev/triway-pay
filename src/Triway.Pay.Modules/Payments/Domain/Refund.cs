using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Domain;

public enum RefundState
{
    Requested,
    Processing,
    Pending,
    Confirmed,
    Failed,
    Unknown
}

public sealed record RefundTransition(
    RefundState? From,
    RefundState To,
    string Source,
    string Reason,
    DateTimeOffset OccurredAtUtc,
    Guid EventId,
    long Version);

public sealed class Refund
{
    private readonly TimeProvider clock;
    private readonly List<RefundTransition> history = [];

    public Refund(Guid id, TenantId tenantId, Guid paymentId, Money amount, TimeProvider clock)
        : this(id, tenantId, paymentId, amount, RefundState.Requested, 0, clock)
    {
        history.Add(new(null, State, "refund.request", "Requested", clock.GetUtcNow().ToUniversalTime(),
            Guid.NewGuid(), Version));
    }

    private Refund(Guid id, TenantId tenantId, Guid paymentId, Money amount, RefundState state, long version,
        TimeProvider clock)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        ArgumentOutOfRangeException.ThrowIfEqual(paymentId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(clock);
        if (amount.Currency is null)
            throw new ArgumentException("Valor sem moeda.", nameof(amount));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount.AmountMinor, nameof(amount));
        if (!Enum.IsDefined(state))
            throw new ArgumentOutOfRangeException(nameof(state));
        ArgumentOutOfRangeException.ThrowIfNegative(version);

        Id = id;
        PaymentId = paymentId;
        TenantId = tenantId;
        Amount = amount;
        State = state;
        Version = version;
        this.clock = clock;
        History = history.AsReadOnly();
    }

    public static Refund Rehydrate(Guid id, TenantId tenantId, Guid paymentId, Money amount,
        RefundState state, long version, TimeProvider clock) => new(id, tenantId, paymentId, amount, state, version, clock);

    public Guid Id { get; }
    public Guid PaymentId { get; }
    public TenantId TenantId { get; }
    public Money Amount { get; }
    public RefundState State { get; private set; }
    public long Version { get; private set; }
    public IReadOnlyList<RefundTransition> History { get; }

    public bool TryTransition(RefundState target, string source, string reason, Guid eventId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        ArgumentOutOfRangeException.ThrowIfEqual(eventId, Guid.Empty);
        if (!CanTransitionTo(target))
            return false;

        var nextVersion = checked(Version + 1);
        history.Add(new(State, target, source, reason, clock.GetUtcNow().ToUniversalTime(), eventId, nextVersion));
        State = target;
        Version = nextVersion;
        return true;
    }

    public static bool IsPaymentEligible(PaymentState state) =>
        state is PaymentState.Captured or PaymentState.PartiallyRefunded;

    public static bool IsReserved(RefundState state) => state != RefundState.Failed;

    public static bool CanReserve(PaymentState state, Money captured, Money reserved, Money amount) =>
        IsPaymentEligible(state) && amount.AmountMinor > 0 && amount.Currency == captured.Currency
        && reserved.Currency == captured.Currency && amount.AmountMinor <= captured.AmountMinor - reserved.AmountMinor;

    private bool CanTransitionTo(RefundState target) => State switch
    {
        RefundState.Requested => target is RefundState.Processing,
        RefundState.Processing => target is RefundState.Pending or RefundState.Unknown
            or RefundState.Confirmed or RefundState.Failed,
        RefundState.Pending => target is RefundState.Unknown or RefundState.Confirmed or RefundState.Failed,
        RefundState.Unknown => target is RefundState.Pending or RefundState.Confirmed or RefundState.Failed,
        _ => false
    };
}
