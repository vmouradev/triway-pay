using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Connect.Fake;

public sealed class FakePaymentProvider : IPaymentProvider
{
    private readonly Lock gate = new();
    private readonly Dictionary<OperationKey, Operation> byKey = [];
    private readonly Dictionary<ProviderReference, Operation> byReference = [];
    private long appliedEffectCount;

    /// <summary>Quantidade de capturas e estornos efetivamente aplicados nesta instância.</summary>
    public long AppliedEffectCount
    {
        get
        {
            lock (gate)
                return appliedEffectCount;
        }
    }

    public Task<ProviderResult> Create(OperationKey operationKey, Money amount, CancellationToken ct = default) =>
        Task.FromResult(Submit(operationKey, amount, null, ct));

    public Task<ProviderResult> Refund(OperationKey operationKey, ProviderReference captureReference, Money amount,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(captureReference.Value, nameof(captureReference));
        return Task.FromResult(Submit(operationKey, amount, captureReference, ct));
    }

    public Task<ProviderResult> Query(ProviderReference reference, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference.Value, nameof(reference));
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ReadOutcome(byReference.GetValueOrDefault(reference)));
        }
    }

    public Task<ProviderResult> Query(OperationKey operationKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationKey.Value, nameof(operationKey));
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ReadOutcome(byKey.GetValueOrDefault(operationKey)));
        }
    }

    public bool ConfirmPending(OperationKey operationKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationKey.Value, nameof(operationKey));
        lock (gate)
        {
            if (!byKey.TryGetValue(operationKey, out var operation) || operation.CurrentStatus != ProviderStatus.Pending)
                return false;

            operation.CurrentStatus = ProviderStatus.Captured;
            appliedEffectCount++;
            return true;
        }
    }

    private ProviderResult Submit(OperationKey key, Money amount, ProviderReference? captureReference,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key.Value, nameof(key));
        if (amount.Currency is null)
            throw new ArgumentException("Valor sem moeda.", nameof(amount));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount.AmountMinor, nameof(amount));

        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (byKey.TryGetValue(key, out var previous))
            {
                if (previous.Amount != amount || previous.CaptureReference != captureReference)
                    throw new ArgumentException("A chave já identifica uma operação diferente.", nameof(key));
                return previous.InitialResponse;
            }

            var (initial, actual) = Simulate(amount.AmountMinor);
            if (captureReference is { } target &&
                !TryReserveRefund(target, amount, initial))
            {
                initial = actual = ProviderStatus.Declined;
            }

            var reference = new ProviderReference(FormattableString.Invariant($"fake-{byReference.Count + 1L}"));
            var response = new ProviderResult(initial, reference);
            var operation = new Operation(amount, captureReference, response, actual);
            byKey.Add(key, operation);
            byReference.Add(reference, operation);
            if (actual == ProviderStatus.Captured)
                appliedEffectCount++;

            return response;
        }
    }

    private bool TryReserveRefund(ProviderReference target, Money amount, ProviderStatus initial)
    {
        if (!byReference.TryGetValue(target, out var capture) ||
            capture.CaptureReference is not null ||
            capture.CurrentStatus != ProviderStatus.Captured ||
            capture.Amount.Currency != amount.Currency ||
            amount.AmountMinor > capture.Amount.AmountMinor - capture.ReservedRefundMinor)
        {
            return false;
        }

        if (initial != ProviderStatus.Declined)
            capture.ReservedRefundMinor += amount.AmountMinor;
        return true;
    }

    private ProviderResult ReadOutcome(Operation? operation)
    {
        if (operation is null)
            return new ProviderResult(ProviderStatus.Unknown, null);

        // No cenário 04 de estorno, a primeira consulta confirma a ausência de efeito e libera a reserva.
        if (operation.CaptureReference is { } target &&
            operation.InitialResponse.Status == ProviderStatus.Unknown &&
            operation.CurrentStatus == ProviderStatus.Declined &&
            !operation.ReservationReleased)
        {
            byReference[target].ReservedRefundMinor -= operation.Amount.AmountMinor;
            operation.ReservationReleased = true;
        }

        return new ProviderResult(operation.CurrentStatus, operation.InitialResponse.Reference);
    }

    // Últimos dois dígitos em centavos para criação e estorno.
    // 01 recusado, 02 pendente até ConfirmPending, 03 resposta incerta com efeito,
    // 04 resposta incerta sem efeito. Os demais confirmam o efeito imediatamente.
    private static (ProviderStatus Initial, ProviderStatus Actual) Simulate(long amountMinor) =>
        (amountMinor % 100) switch
        {
            1 => (ProviderStatus.Declined, ProviderStatus.Declined),
            2 => (ProviderStatus.Pending, ProviderStatus.Pending),
            3 => (ProviderStatus.Unknown, ProviderStatus.Captured),
            4 => (ProviderStatus.Unknown, ProviderStatus.Declined),
            _ => (ProviderStatus.Captured, ProviderStatus.Captured)
        };

    private sealed class Operation(Money amount, ProviderReference? captureReference,
        ProviderResult initialResponse, ProviderStatus currentStatus)
    {
        public Money Amount { get; } = amount;
        public ProviderReference? CaptureReference { get; } = captureReference;
        public ProviderResult InitialResponse { get; } = initialResponse;
        public ProviderStatus CurrentStatus { get; set; } = currentStatus;
        public long ReservedRefundMinor { get; set; }
        public bool ReservationReleased { get; set; }
    }
}
