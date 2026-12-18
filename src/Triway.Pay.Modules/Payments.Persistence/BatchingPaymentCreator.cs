using System.Threading.Channels;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class BatchingPaymentCreator : IPaymentCreator, IAsyncDisposable
{
    private static readonly PostgresTransientFailureDetector TransientFailures = new();

    private readonly PaymentIdempotencyService _store;
    private readonly Channel<Pending> _queue;
    private readonly Task[] _writers;
    private readonly int _maxBatchSize;

    public BatchingPaymentCreator(PaymentIdempotencyService store, int writers, int maxBatchSize)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentOutOfRangeException.ThrowIfLessThan(writers, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatchSize, 1);
        _store = store;
        _maxBatchSize = maxBatchSize;
        _queue = Channel.CreateBounded<Pending>(new BoundedChannelOptions(checked(writers * maxBatchSize * 8))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = writers == 1
        });
        _writers = [.. Enumerable.Range(0, writers).Select(_ => Task.Run(WriteAsync))];
    }

    public async Task<CreatePaymentResult> CreateAsync(TenantId tenantId, string operation, string idempotencyKey,
        CreatePaymentRequest request, CancellationToken cancellationToken = default)
    {
        PaymentIdempotencyService.Validate(tenantId, operation, idempotencyKey, request);
        var pending = new Pending(new(tenantId, operation, idempotencyKey, request),
            new(TaskCreationOptions.RunContinuationsAsynchronously));
        await _queue.Writer.WriteAsync(pending, cancellationToken);
        var result = await pending.Completion.Task.WaitAsync(cancellationToken);
        PaymentIngestMetrics.DatabaseResult(result);
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        await Task.WhenAll(_writers);
    }

    private async Task WriteAsync()
    {
        var batch = new List<Pending>(_maxBatchSize);
        while (await _queue.Reader.WaitToReadAsync())
        {
            while (batch.Count < _maxBatchSize && _queue.Reader.TryRead(out var pending))
                batch.Add(pending);
            if (batch.Count > 0)
                await FlushAsync(batch);
            batch.Clear();
        }
    }

    private async Task FlushAsync(List<Pending> batch)
    {
        try
        {
            var entries = await _store.CreateBatchAsync([.. batch.Select(pending => pending.Creation)]);
            for (var index = 0; index < batch.Count; index++)
            {
                if (entries[index].Failure is { } failure)
                    batch[index].Completion.TrySetException(failure);
                else
                    batch[index].Completion.TrySetResult(entries[index].Result!);
            }
        }
        catch (Exception failure) when (TransientFailures.IsTransient(failure))
        {
            foreach (var pending in batch)
                pending.Completion.TrySetException(failure);
        }
        catch (Exception)
        {
            foreach (var pending in batch)
                await CreateIndividuallyAsync(pending);
        }
    }

    private async Task CreateIndividuallyAsync(Pending pending)
    {
        var creation = pending.Creation;
        try
        {
            pending.Completion.TrySetResult(await _store.CreateSingleAsync(creation.TenantId, creation.Operation,
                creation.IdempotencyKey, creation.Request, CancellationToken.None));
        }
        catch (Exception failure)
        {
            pending.Completion.TrySetException(failure);
        }
    }

    private sealed record Pending(PaymentCreation Creation, TaskCompletionSource<CreatePaymentResult> Completion);
}
