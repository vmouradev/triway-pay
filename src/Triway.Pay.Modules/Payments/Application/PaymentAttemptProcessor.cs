using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Application;

public enum PaymentAttemptResult
{
    Processed,
    AlreadyProcessed,
    NoEligibleAccount,
    LostRace,
    OutcomeNotRecorded,
    StillUnknown
}

/// <summary>Processes Pix payments for a tenant authenticated and authorized by the caller.</summary>
public sealed class PaymentAttemptProcessor
{
    private const int MaxOutcomeWrites = 3;
    private readonly IPaymentAttemptStore store;
    private readonly IPaymentAccountResolver accounts;
    private readonly TimeProvider clock;
    private readonly TimeSpan stuckAge;
    private readonly int recoveryBatchSize;
    private readonly IOperationalLog operationalLog;

    public PaymentAttemptProcessor(IPaymentAttemptStore store, IPaymentAccountResolver accounts,
        TimeProvider clock, TimeSpan stuckAge, int recoveryBatchSize = 50)
        : this(store, accounts, clock, stuckAge, recoveryBatchSize, null)
    {
    }

    public PaymentAttemptProcessor(IPaymentAttemptStore store, IPaymentAccountResolver accounts,
        TimeProvider clock, TimeSpan stuckAge, int recoveryBatchSize, IOperationalLog? operationalLog)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(stuckAge, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(recoveryBatchSize);
        this.store = store;
        this.accounts = accounts;
        this.clock = clock;
        this.stuckAge = stuckAge;
        this.recoveryBatchSize = recoveryBatchSize;
        this.operationalLog = operationalLog ?? NullOperationalLog.Instance;
    }

    public async Task<PaymentAttemptResult> ProcessAsync(TenantId tenantId, Guid paymentId,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await store.LoadAsync(tenantId, paymentId, cancellationToken);
        if (snapshot is not { Payment.State: PaymentState.Created })
            return PaymentAttemptResult.AlreadyProcessed;

        var account = accounts.Resolve(tenantId, ProviderCapability.Pix);
        if (account is null)
            return PaymentAttemptResult.NoEligibleAccount;

        var payment = snapshot.Payment;
        if (!payment.TryTransition(PaymentState.Processing, "payment.processor", "AttemptStarted", Guid.NewGuid()))
            return PaymentAttemptResult.OutcomeNotRecorded;

        var attempt = new PaymentAttempt(Guid.NewGuid(), account.AccountId, new OperationKey($"payment-{payment.Id:N}"));
        if (!await store.TryStartAsync(tenantId, paymentId, attempt, payment.History[^1], cancellationToken))
            return PaymentAttemptResult.LostRace;

        return await CallAndRecordAsync(payment, attempt,
            () => account.Provider.Create(attempt.OperationKey, payment.Amount, cancellationToken),
            "psp.create", cancellationToken);
    }

    public Task<PaymentAttemptResult> ResolveUnknownAsync(TenantId tenantId, Guid paymentId,
        CancellationToken cancellationToken = default) =>
        ConsultAsync(tenantId, paymentId, onlyUnknown: true, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, PaymentAttemptResult>> RecoverStuckAttemptsAsync(TenantId tenantId,
        CancellationToken cancellationToken = default)
    {
        var cutoff = clock.GetUtcNow().ToUniversalTime() - stuckAge;
        var payments = await store.ListStuckPaymentIdsAsync(tenantId, cutoff, recoveryBatchSize, cancellationToken);
        var results = new Dictionary<Guid, PaymentAttemptResult>(payments.Count);
        foreach (var paymentId in payments)
        {
            try
            {
                results.Add(paymentId, await ConsultAsync(tenantId, paymentId, onlyUnknown: false, cancellationToken));
            }
            catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
            {
                operationalLog.TryError("payment.recovery_failed", failure, new Dictionary<string, string>
                {
                    ["tenantId"] = tenantId.Value.ToString("D"),
                    ["paymentId"] = paymentId.ToString("D")
                });
            }

            await store.DeferAsync(tenantId, paymentId, cancellationToken);
        }

        return results;
    }

    internal Task<PaymentAttemptResult> RequeryAsync(TenantId tenantId, Guid paymentId,
        Guid accountId, string operationKey, CancellationToken ct) =>
        ConsultAsync(tenantId, paymentId, false, ct, accountId, operationKey);

    private async Task<PaymentAttemptResult> ConsultAsync(TenantId tenantId, Guid paymentId, bool onlyUnknown,
        CancellationToken cancellationToken, Guid? accountId = null, string? operationKey = null)
    {
        var snapshot = await store.LoadAsync(tenantId, paymentId, cancellationToken);
        if (snapshot is not { Attempt: { } attempt } || !CanConsult(snapshot.Payment.State, onlyUnknown) ||
            accountId.HasValue && (attempt.ProviderAccountId != accountId || attempt.OperationKey.Value != operationKey))
            return PaymentAttemptResult.AlreadyProcessed;

        var provider = accounts.ResolveExisting(tenantId, attempt.ProviderAccountId, ProviderCapability.Pix);
        if (provider is null)
            return PaymentAttemptResult.NoEligibleAccount;

        var payment = snapshot.Payment;
        if (payment.State == PaymentState.Processing)
            return await CallAndRecordAsync(payment, attempt, async () =>
            {
                var known = await provider.Query(attempt.OperationKey, cancellationToken);
                return known.Status != ProviderStatus.Unknown
                    ? known
                    : await provider.Create(attempt.OperationKey, payment.Amount, cancellationToken);
            }, "psp.recover", cancellationToken);

        return await CallAndRecordAsync(payment, attempt, () => provider.Query(attempt.OperationKey, cancellationToken),
            "psp.query", cancellationToken);
    }

    private static bool CanConsult(PaymentState state, bool onlyUnknown) => onlyUnknown
        ? state == PaymentState.Unknown
        : state is PaymentState.Processing or PaymentState.Unknown or PaymentState.Pending or PaymentState.Authorized;

    private async Task<PaymentAttemptResult> CallAndRecordAsync(PaymentOrder payment, PaymentAttempt attempt,
        Func<Task<ProviderResult>> call, string source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProviderResult result;
        string reason;
        try
        {
            result = await call();
            reason = result.Status.ToString();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Once the PSP call starts, cancellation cannot confirm absence of an effect.
            // Persist Unknown independently of the caller's token, then propagate cancellation.
            await RecordAsync(payment, attempt, new ProviderResult(ProviderStatus.Unknown, null), source,
                "ProviderCallCanceled");
            throw;
        }
        catch (Exception exception)
        {
            result = new ProviderResult(ProviderStatus.Unknown, null);
            reason = "ProviderCallFailed";
            operationalLog.TryError("payment.provider_call_failed", exception, new Dictionary<string, string>
            {
                ["tenantId"] = payment.TenantId.Value.ToString("D"),
                ["paymentId"] = payment.Id.ToString("D")
            });
        }

        return await RecordAsync(payment, attempt, result, source, reason);
    }

    private async Task<PaymentAttemptResult> RecordAsync(PaymentOrder payment, PaymentAttempt attempt,
        ProviderResult result, string source, string reason)
    {
        var target = result.Status switch
        {
            ProviderStatus.Authorized => PaymentState.Authorized,
            ProviderStatus.Captured => PaymentState.Captured,
            ProviderStatus.Declined => PaymentState.Declined,
            ProviderStatus.Pending => PaymentState.Pending,
            ProviderStatus.Unknown => PaymentState.Unknown,
            ProviderStatus.Expired => PaymentState.Expired,
            ProviderStatus.Cancelled => PaymentState.Cancelled,
            _ => throw new ArgumentOutOfRangeException(nameof(result))
        };
        for (var write = 1; write <= MaxOutcomeWrites; write++)
        {
            if (payment.State == target)
                return target == PaymentState.Unknown ? PaymentAttemptResult.StillUnknown : PaymentAttemptResult.AlreadyProcessed;

            // Unknown can only resolve to Pending, Captured or Declined. An authorization response leaves it open.
            if (!payment.TryTransition(target, source, reason, Guid.NewGuid()))
                return PaymentAttemptResult.OutcomeNotRecorded;

            var updatedAttempt = attempt with { Reference = result.Reference ?? attempt.Reference };
            if (await store.TryRecordOutcomeAsync(payment.TenantId, payment.Id, updatedAttempt, payment.History[^1],
                    CancellationToken.None))
                return target == PaymentState.Unknown ? PaymentAttemptResult.StillUnknown : PaymentAttemptResult.Processed;

            if (write == MaxOutcomeWrites)
                break;

            var latest = await store.LoadAsync(payment.TenantId, payment.Id, CancellationToken.None);
            if (latest?.Payment.State == target && latest.Attempt is null)
                return PaymentAttemptResult.AlreadyProcessed;
            if (latest?.Attempt is not { } currentAttempt || currentAttempt.Id != attempt.Id)
                return PaymentAttemptResult.OutcomeNotRecorded;

            payment = latest.Payment;
            attempt = currentAttempt;
        }

        return PaymentAttemptResult.OutcomeNotRecorded;
    }
}
