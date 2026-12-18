using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Domain;

public sealed class PaymentOrder
{
    private readonly TimeProvider _clock;
    private readonly List<PaymentTransition> _history = [];

    public PaymentOrder(TenantId tenantId, Money amount, PaymentPolicy policy, TimeProvider clock)
        : this(Guid.NewGuid(), tenantId, amount, policy, clock)
    {
    }

    public PaymentOrder(Guid id, TenantId tenantId, Money amount, PaymentPolicy policy, TimeProvider clock)
        : this(id, tenantId, amount, clock)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.IsAboveLimit(amount))
            throw new ArgumentOutOfRangeException(nameof(amount), "O valor deve ser positivo e respeitar o limite da política.");
    }

    private PaymentOrder(Guid id, TenantId tenantId, Money amount, TimeProvider clock)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("O identificador do pagamento não pode ser vazio.", nameof(id));
        ArgumentNullException.ThrowIfNull(clock);
        if (tenantId.Value == Guid.Empty)
            throw new ArgumentException("TenantId não pode ser vazio.", nameof(tenantId));
        if (amount.Currency is null)
            throw new ArgumentException("Valor sem moeda.", nameof(amount));
        if (amount.AmountMinor <= 0)
            throw new ArgumentOutOfRangeException(nameof(amount), "O valor deve ser positivo e respeitar o limite da política.");

        Id = id;
        TenantId = tenantId;
        Amount = amount;
        _clock = clock;
        History = _history.AsReadOnly();
    }

    public static PaymentOrder Rehydrate(Guid id, TenantId tenantId, Money amount,
        PaymentState state, long version, TimeProvider clock)
    {
        if (!Enum.IsDefined(state))
            throw new ArgumentOutOfRangeException(nameof(state));
        ArgumentOutOfRangeException.ThrowIfNegative(version);
        return new PaymentOrder(id, tenantId, amount, clock) { State = state, Version = version };
    }

    public Guid Id { get; }
    public TenantId TenantId { get; }
    public Money Amount { get; }
    public PaymentState State { get; private set; } = PaymentState.Created;
    public long Version { get; private set; }
    public IReadOnlyList<PaymentTransition> History { get; }

    public bool TryTransition(PaymentState target, string source, string reason, Guid eventId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (eventId == Guid.Empty)
            throw new ArgumentException("EventId não pode ser vazio.", nameof(eventId));
        if (!CanTransitionTo(target))
            return false;

        var nextVersion = checked(Version + 1);
        var transition = new PaymentTransition(
            State, target, source, reason, _clock.GetUtcNow().ToUniversalTime(), eventId, nextVersion);

        _history.Add(transition);
        State = target;
        Version = nextVersion;
        return true;
    }

    private bool CanTransitionTo(PaymentState target) => State switch
    {
        PaymentState.Created => target is PaymentState.Processing,
        PaymentState.Processing => target is PaymentState.Pending or PaymentState.Authorized
            or PaymentState.Captured or PaymentState.Declined or PaymentState.Unknown
            or PaymentState.Expired or PaymentState.Cancelled,
        PaymentState.Pending => target is PaymentState.Captured or PaymentState.Declined
            or PaymentState.Unknown or PaymentState.Expired,
        PaymentState.Authorized => target is PaymentState.Captured or PaymentState.Cancelled,
        PaymentState.Unknown => target is PaymentState.Captured or PaymentState.Declined or PaymentState.Pending
            or PaymentState.Expired or PaymentState.Cancelled,
        PaymentState.Captured => target is PaymentState.PartiallyRefunded or PaymentState.Refunded,
        PaymentState.PartiallyRefunded => target is PaymentState.Refunded,
        _ => false
    };
}
