using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Host;

internal sealed class PaymentIngestDrainService(IPaymentIngestJournal journal,
    Func<IReadOnlyList<PaymentCreation>, CancellationToken, Task<IReadOnlyList<PaymentBatchEntry>>> createBatch,
    ITransientFailureDetector transientFailures, TimeProvider clock, IOperationalLog log, int batchSize = 100,
    IIngestRejectionStore? rejections = null)
    : BackgroundService
{
    private const string FailureEvent = "payment.ingest.drain_failed";
    private const int MaxDeliveriesBeforeRejecting = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var consecutiveFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var entries = await journal.FetchAsync(batchSize, TimeSpan.FromSeconds(1), stoppingToken);
                if (entries.Count == 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), clock, stoppingToken);
                    continue;
                }
                var start = Stopwatch.GetTimestamp();
                var activity = DrainMetrics.Start(entries, clock);
                try
                {
                    if (await DrainAsync(entries, stoppingToken))
                    {
                        consecutiveFailures = 0;
                        continue;
                    }
                }
                finally
                {
                    DrainMetrics.Finish(activity, start);
                }
            }
            catch (Exception failure)
            {
                if (stoppingToken.IsCancellationRequested)
                    return;
                LogFailure(failure);
            }

            await Task.Delay(Backoff(++consecutiveFailures), clock, stoppingToken);
        }
    }

    private async Task<bool> DrainAsync(IReadOnlyList<IPaymentIngestEntry> entries, CancellationToken ct)
    {
        var items = entries.Select(entry => entry.Record)
            .Select(r => new PaymentCreation(r.TenantId, r.Operation, r.IdempotencyKey, r.Request)).ToArray();
        IReadOnlyList<PaymentBatchEntry>? results = null;
        try
        {
            results = await createBatch(items, ct);
        }
        catch (Exception failure) when (!ct.IsCancellationRequested && transientFailures.IsTransient(failure))
        {
            LogFailure(failure);
        }

        var isSuccessful = true;
        for (var index = 0; index < entries.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!await CompleteAsync(entries[index], results?[index], ct))
                    isSuccessful = false;
            }
            catch (Exception failure) when (!ct.IsCancellationRequested)
            {
                isSuccessful = false;
                LogFailure(failure);
            }
        }
        return isSuccessful;
    }

    private async Task<bool> CompleteAsync(IPaymentIngestEntry entry, PaymentBatchEntry? result, CancellationToken ct)
    {
        if (result?.Failure is { } failure)
        {
            LogFailure(failure);
            if (!transientFailures.IsTransient(failure) && entry.DeliveryAttempt >= MaxDeliveriesBeforeRejecting)
            {
                await RecordRejectionAsync(entry, "processing_failed", ct);
                await entry.RejectAsync("processing_failed", ct);
                DrainMetrics.Complete("rejected");
                return true;
            }
        }
        if (result is null or { Failure: not null })
        {
            await entry.RetryLaterAsync(Backoff(entry.DeliveryAttempt), ct);
            DrainMetrics.Complete("retry");
            return false;
        }

        var outcome = result.Value.Result?.Outcome;
        if (outcome == CreatePaymentOutcome.Succeeded)
        {
            await entry.AckAsync(ct);
            DrainMetrics.Complete("ack");
            return true;
        }

        var reason = outcome switch
        {
            CreatePaymentOutcome.Conflict => "conflict",
            CreatePaymentOutcome.RejectedByPolicy => "rejected_by_policy",
            _ => throw new InvalidOperationException("Missing payment batch outcome.")
        };
        if (outcome == CreatePaymentOutcome.RejectedByPolicy)
            await RecordRejectionAsync(entry, reason, ct);
        await entry.RejectAsync(reason, ct);
        DrainMetrics.Complete("rejected");
        log.TryError("payment.ingest.rejected", null, new Dictionary<string, string> { ["result"] = reason });
        return true;
    }

    private Task RecordRejectionAsync(IPaymentIngestEntry entry, string reason, CancellationToken ct) =>
        rejections is null ? Task.CompletedTask
            : rejections.RecordAsync(entry.Record.TenantId, entry.Record.PaymentId, reason, ct);

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(30, 1 << (Math.Clamp(attempt, 1, 6) - 1)));

    private void LogFailure(Exception failure) =>
        log.TryError(FailureEvent, failure, new Dictionary<string, string>());
}
