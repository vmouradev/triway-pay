using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Application;

public enum RefundProcessResult
{
    Processed,
    AlreadyProcessed,
    NotFound,
    NoEligibleAccount,
    LostRace,
    OutcomeNotRecorded,
    StillUnknown,
    ItemFailed
}

/// <summary>Operates on a tenant authenticated and authorized by the caller.</summary>
public sealed class RefundProcessor
{
    private const int MaxOutcomeWrites = 3;
    private readonly IRefundStore store;
    private readonly IPaymentAccountResolver accounts;
    private readonly TimeProvider clock;
    private readonly TimeSpan stuckAge;
    private readonly int recoveryBatchSize;
    private readonly IOperationalLog operationalLog;

    public RefundProcessor(IRefundStore store, IPaymentAccountResolver accounts, TimeProvider clock,
        TimeSpan stuckAge, int recoveryBatchSize = 50)
        : this(store, accounts, clock, stuckAge, recoveryBatchSize, null)
    {
    }

    public RefundProcessor(IRefundStore store, IPaymentAccountResolver accounts, TimeProvider clock,
        TimeSpan stuckAge, int recoveryBatchSize, IOperationalLog? operationalLog)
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

    public Task<RefundRequestResult> RequestAsync(TenantId tenantId, Guid paymentId, Money amount,
        string idempotencyKey, CancellationToken cancellationToken = default) =>
        store.RequestAsync(tenantId, paymentId, amount, idempotencyKey, cancellationToken);

    public async Task<RefundProcessResult> ProcessAsync(TenantId tenantId, Guid refundId,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await store.LoadAsync(tenantId, refundId, cancellationToken);
        if (snapshot is null)
            return RefundProcessResult.NotFound;

        var refund = snapshot.Refund;
        if (refund.State != RefundState.Requested)
            return RefundProcessResult.AlreadyProcessed;

        var provider = Resolve(snapshot);
        if (provider is null)
            return RefundProcessResult.NoEligibleAccount;

        if (!refund.TryTransition(RefundState.Processing, "refund.processor", "AttemptStarted", Guid.NewGuid()))
            return RefundProcessResult.OutcomeNotRecorded;

        if (!await store.TryStartAsync(tenantId, refundId, refund.History[^1], cancellationToken))
            return RefundProcessResult.LostRace;

        return await CallAndRecordAsync(refund, () => provider.Refund(snapshot.OperationKey, snapshot.CaptureReference,
            refund.Amount, cancellationToken), "psp.refund", cancellationToken);
    }

    public Task<RefundProcessResult> ResolveUnknownAsync(TenantId tenantId, Guid refundId,
        CancellationToken cancellationToken = default) =>
        ConsultAsync(tenantId, refundId, onlyUnknown: true, cancellationToken);

    public Task<IReadOnlyDictionary<Guid, RefundProcessResult>> RecoverAsync(TenantId tenantId,
        CancellationToken cancellationToken = default) => RecoverAsync(tenantId, recoveryBatchSize, cancellationToken);

    internal async Task<IReadOnlyDictionary<Guid, RefundProcessResult>> RecoverAsync(TenantId tenantId,
        int batchSize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cutoff = clock.GetUtcNow().ToUniversalTime() - stuckAge;
        var refunds = await store.ListStuckRefundIdsAsync(tenantId, cutoff, Math.Min(batchSize, recoveryBatchSize),
            cancellationToken);
        return await RunBatchAsync(tenantId, refunds, id => ConsultAsync(tenantId, id, onlyUnknown: false, cancellationToken),
            cancellationToken);
    }

    internal async Task<IReadOnlyDictionary<Guid, RefundProcessResult>> RunBatchAsync(TenantId tenantId,
        IReadOnlyList<Guid> refunds, Func<Guid, Task<RefundProcessResult>> process, CancellationToken cancellationToken)
    {
        var results = new Dictionary<Guid, RefundProcessResult>(refunds.Count);
        foreach (var refundId in refunds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RefundProcessResult result;
            try
            {
                result = await process(refundId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                result = RefundProcessResult.ItemFailed;
                LogFailure("refund.item_failed", tenantId, refundId, exception);
                RefundTelemetry.RecordItemFailure();
            }

            // Sem progresso (sem conta, falha, ainda Unknown/Pending): vai para o fim da fila para não bloquear o lote.
            if (result != RefundProcessResult.Processed)
                await TryDeferAsync(tenantId, refundId, cancellationToken);
            results.Add(refundId, result);
        }

        return results;
    }

    private async Task TryDeferAsync(TenantId tenantId, Guid refundId, CancellationToken cancellationToken)
    {
        try
        {
            await store.DeferAsync(tenantId, refundId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Melhor esforço: sem adiamento o item apenas é reconsultado no próximo ciclo.
            LogFailure("refund.defer_failed", tenantId, refundId, exception);
        }
    }

    private async Task<RefundProcessResult> ConsultAsync(TenantId tenantId, Guid refundId, bool onlyUnknown,
        CancellationToken cancellationToken)
    {
        var snapshot = await store.LoadAsync(tenantId, refundId, cancellationToken);
        if (snapshot is null)
            return RefundProcessResult.NotFound;

        var state = snapshot.Refund.State;
        if (state != RefundState.Unknown && (onlyUnknown || state is not (RefundState.Processing or RefundState.Pending)))
            return RefundProcessResult.AlreadyProcessed;

        var provider = Resolve(snapshot);
        if (provider is null)
            return RefundProcessResult.NoEligibleAccount;

        return await CallAndRecordAsync(snapshot.Refund, () => provider.Query(snapshot.OperationKey, cancellationToken),
            "psp.query", cancellationToken);
    }

    private IPaymentProvider? Resolve(RefundSnapshot snapshot) =>
        accounts.ResolveExisting(snapshot.Refund.TenantId, snapshot.ProviderAccountId, ProviderCapability.Refund);

    private async Task<RefundProcessResult> CallAndRecordAsync(Refund refund, Func<Task<ProviderResult>> call,
        string source, CancellationToken cancellationToken)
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
            await RecordAsync(refund, new(ProviderStatus.Unknown, null), source, "ProviderCallCanceled");
            throw;
        }
        catch (Exception exception)
        {
            result = new(ProviderStatus.Unknown, null);
            reason = "ProviderCallFailed";
            LogFailure("refund.provider_call_failed", refund.TenantId, refund.Id, exception);
        }

        return await RecordAsync(refund, result, source, reason);
    }

    private void LogFailure(string eventName, TenantId tenantId, Guid refundId, Exception exception) =>
        operationalLog.TryError(eventName, exception, new Dictionary<string, string>
        {
            ["tenantId"] = tenantId.Value.ToString("D"),
            ["refundId"] = refundId.ToString("D")
        });

    private async Task<RefundProcessResult> RecordAsync(Refund refund, ProviderResult result, string source, string reason)
    {
        var target = result.Status switch
        {
            ProviderStatus.Captured => RefundState.Confirmed,
            // Expired/Cancelled são estados terminais do PSP: o estorno não será executado, então libera a reserva.
            ProviderStatus.Declined or ProviderStatus.Expired or ProviderStatus.Cancelled => RefundState.Failed,
            ProviderStatus.Pending => RefundState.Pending,
            _ => RefundState.Unknown
        };
        var eventId = Guid.NewGuid();

        for (var writes = 0; ; writes++)
        {
            if (refund.State == target)
                return target == RefundState.Unknown ? RefundProcessResult.StillUnknown : RefundProcessResult.AlreadyProcessed;

            if (refund.State is RefundState.Confirmed or RefundState.Failed
                && target is RefundState.Unknown or RefundState.Pending)
                return RefundProcessResult.AlreadyProcessed;

            if (writes == MaxOutcomeWrites || !refund.TryTransition(target, source, reason, eventId))
                return RefundProcessResult.OutcomeNotRecorded;

            try
            {
                if (await store.TryRecordOutcomeAsync(refund.TenantId, refund.Id, refund.PaymentId, refund.History[^1],
                        result.Reference, CancellationToken.None))
                    return target == RefundState.Unknown ? RefundProcessResult.StillUnknown : RefundProcessResult.Processed;
            }
            catch (Exception exception) when (target == RefundState.Confirmed)
            {
                LogFailure("refund.confirmation_write_failed", refund.TenantId, refund.Id, exception);
                throw;
            }

            var latest = await store.LoadAsync(refund.TenantId, refund.Id, CancellationToken.None);
            if (latest is null)
                return RefundProcessResult.OutcomeNotRecorded;

            refund = latest.Refund;
        }
    }
}
