using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class PaymentIngestTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private readonly TenantId _tenant = new(Guid.NewGuid());

    [Fact]
    public async Task IdleWriterReleasesTheLastFailedRequest()
    {
        var database = new UnavailableDatabase();
        database.Resume.TrySetResult();
        await using var creator = Creator(database, 1);
        var reference = await SubmitAsync(creator);

        for (var attempt = 0; attempt < 10 && reference.IsAlive; attempt++)
        {
            await Task.Delay(20);
            GC.Collect();
        }

        Assert.False(reference.IsAlive);
    }

    private async Task<WeakReference> SubmitAsync(BatchingPaymentCreator creator)
    {
        var request = new CreatePaymentRequest(100, "BRL", "pix", new string('r', 8192));
        var reference = new WeakReference(request);
        var call = creator.CreateAsync(_tenant, "payments.create", "first", request);
        await Assert.ThrowsAsync<OfflineException>(() => call.WaitAsync(Deadline));
        return reference;
    }

    [Fact]
    public async Task FullQueueWaitsAndCancellationOnlyPreventsWorkBeforeAdmission()
    {
        var database = new UnavailableDatabase();
        await using var creator = Creator(database, 1);
        using var admitted = new CancellationTokenSource();
        using var waiting = new CancellationTokenSource();
        var first = Send(creator, 0, admitted.Token);
        await database.Started.Task.WaitAsync(Deadline);
        var queued = Enumerable.Range(1, 8).Select(i => Send(creator, i)).ToArray();
        var excess = Send(creator, 9, waiting.Token);
        var next = Send(creator, 10);
        try
        {
            Assert.False(excess.IsCompleted);
            Assert.False(next.IsCompleted);
            waiting.Cancel();
            admitted.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => excess.WaitAsync(Deadline));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Deadline));
            Assert.Equal(1, database.Attempts);
        }
        finally
        {
            database.Resume.TrySetResult();
        }

        foreach (var call in queued.Append(next))
            await Assert.ThrowsAsync<OfflineException>(() => call.WaitAsync(Deadline));
        Assert.Equal(20, database.Attempts);
    }

    [Fact]
    public async Task FailedBatchAttemptsEachItemIndividually()
    {
        var database = new UnavailableDatabase();
        await using var creator = Creator(database, 4);
        var first = Send(creator, 0);
        await database.Started.Task.WaitAsync(Deadline);
        using var cancelled = new CancellationTokenSource();
        var second = Send(creator, 1);
        var middle = Send(creator, 2, cancelled.Token);
        var fourth = Send(creator, 3);
        var fifth = Send(creator, 4);
        cancelled.Cancel();
        database.Resume.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => middle.WaitAsync(Deadline));
        foreach (var call in new[] { first, second, fourth, fifth })
            await Assert.ThrowsAsync<OfflineException>(() => call.WaitAsync(Deadline));
        Assert.Equal(2 + 1 + 4, database.Attempts);
    }

    [Fact]
    public async Task TransientBatchFailureFailsEveryItemWithoutRetryingEachOne()
    {
        var database = new UnavailableDatabase(new TimeoutException());
        await using var creator = Creator(database, 4);
        var first = Send(creator, 0);
        await database.Started.Task.WaitAsync(Deadline);
        var rest = Enumerable.Range(1, 4).Select(i => Send(creator, i)).ToArray();
        database.Resume.TrySetResult();

        foreach (var call in rest.Prepend(first))
            Assert.IsType<TimeoutException>((await Assert.ThrowsAsync<InvalidOperationException>(() => call.WaitAsync(Deadline))).InnerException);
        Assert.Equal(2, database.Attempts);
    }

    private Task<CreatePaymentResult> Send(BatchingPaymentCreator creator, int key, CancellationToken ct = default) =>
        creator.CreateAsync(_tenant, "payments.create", $"k{key}", new(100, "BRL", "pix", null), ct);

    private static BatchingPaymentCreator Creator(UnavailableDatabase database, int size)
    {
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql("Host=127.0.0.1", pg => pg.SetPostgresVersion(17, 0))
            .AddInterceptors(database).Options;
        return new(new(options, new(Money.Create(10_000, "BRL")), TimeProvider.System, TimeSpan.FromDays(1)), 1, size);
    }

    private sealed class OfflineException : Exception;

    private sealed class UnavailableDatabase(Exception? failure = null) : DbConnectionInterceptor
    {
        private int _attempts;
        public int Attempts => Volatile.Read(ref _attempts);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
            ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _attempts);
            Started.TrySetResult();
            await Resume.Task.WaitAsync(Deadline, cancellationToken);
            throw failure ?? new OfflineException();
        }
    }
}
