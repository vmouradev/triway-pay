using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Triway.Pay.Host;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.EndToEnd.Tests;

[Collection("Host environment")]
public sealed class PaymentIngestDrainTests
{
    private static WebApplicationBuilder Builder(string role, string? enabled)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration["ConnectionStrings:Payments"] = "Host=127.0.0.1;Port=1;Database=offline";
        builder.Configuration["Psp:Mode"] = "Fake";
        builder.Configuration["Role"] = role;
        builder.Configuration["Lab:AuditKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Lab:WebhookKek"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Lab:WebhookKekId"] = Guid.NewGuid().ToString("N");
        builder.Configuration["PaymentIngest:Journal:Enabled"] = enabled;
        return builder;
    }

    [Theory]
    [InlineData(null, "Nats")]
    [InlineData("Nats", "Nats")]
    [InlineData("Kafka", "Kafka")]
    public async Task JournalProviderSelectsAdapter(string? provider, string expected)
    {
        var builder = Builder("api", "true");
        builder.Configuration["PaymentIngest:Journal:Provider"] = provider;
        builder.Configuration["PaymentIngest:Journal:Nats:Url"] = "nats://localhost:4222";
        builder.Configuration["PaymentIngest:Journal:Kafka:BootstrapServers"] = "localhost:9092";
        await using var app = HostComposition.Build(builder);
        Assert.Equal(expected + "PaymentIngestJournal", app.Services.GetRequiredService<IPaymentIngestJournal>().GetType().Name);
    }

    [Theory]
    [InlineData("api", null, false)]
    [InlineData("api", "2", false)]
    [InlineData("worker", null, true)]
    [InlineData("all", "2", true)]
    public async Task EnabledJournalWrapsTheCreatorAndOnlyWorkersDrain(string role, string? writers, bool isWorker)
    {
        var builder = Builder(role, "true");
        builder.Configuration["PaymentIngest:Writers"] = writers;
        var journal = new Journal([]);
        await using var app = HostComposition.Build(builder, (services, _) => services.AddSingleton<IPaymentIngestJournal>(journal));
        Assert.Same(journal, app.Services.GetRequiredService<IPaymentIngestJournal>());
        Assert.IsType<SpillingPaymentCreator>(app.Services.GetRequiredService<IPaymentCreator>());
        Assert.Equal(isWorker, app.Services.GetServices<IHostedService>().OfType<PaymentIngestDrainService>().Any());
    }

    [Theory]
    [InlineData("Spill", 1)]
    [InlineData("Primary", 1)]
    [InlineData("Primary", 4)]
    public async Task WorkersRunTheConfiguredNumberOfDrainers(string mode, int drainers)
    {
        var builder = Builder("worker", "true");
        builder.Configuration["PaymentIngest:Journal:Mode"] = mode;
        builder.Configuration["PaymentIngest:Journal:Drainers"] = drainers.ToString();
        await using var app = HostComposition.Build(builder,
            (services, _) => services.AddSingleton<IPaymentIngestJournal>(new Journal([])));
        Assert.Equal(drainers, app.Services.GetServices<IHostedService>().OfType<PaymentIngestDrainService>().Count());
    }

    [Theory]
    [InlineData("api", "Primary", HealthStatus.Healthy)]
    [InlineData("api", "Spill", HealthStatus.Unhealthy)]
    [InlineData("all", "Primary", HealthStatus.Unhealthy)]
    [InlineData("worker", "Primary", HealthStatus.Unhealthy)]
    public async Task ReadinessIgnoresTheDatabaseOnlyForAnIngestOnlyApi(string role, string mode, HealthStatus expected)
    {
        var builder = Builder(role, "true");
        builder.Configuration["PaymentIngest:Journal:Mode"] = mode;
        await using var app = HostComposition.Build(builder,
            (services, _) => services.AddSingleton<IPaymentIngestJournal>(new Journal([])));

        var report = await app.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync();

        Assert.Equal(expected, report.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task JournalIsOptIn(string? enabled)
    {
        await using var app = HostComposition.Build(Builder("all", enabled));
        Assert.Null(app.Services.GetService<IPaymentIngestJournal>());
        Assert.IsType<PaymentIdempotencyService>(app.Services.GetRequiredService<IPaymentCreator>());
        Assert.Empty(app.Services.GetServices<IHostedService>().OfType<PaymentIngestDrainService>());
    }

    [Theory]
    [InlineData("Enabled", "invalid")]
    [InlineData("Provider", "Other")]
    [InlineData("Mode", "Fast")]
    [InlineData("Drainers", "0")]
    [InlineData("Drainers", "33")]
    [InlineData("DrainBatchSize", "0")]
    [InlineData("DrainBatchSize", "1001")]
    [InlineData("BreakerSeconds", "0")]
    [InlineData("BreakerSeconds", "61")]
    [InlineData("BreakerSeconds", "invalid")]
    public void InvalidConfigurationFailsWithoutEchoingInput(string key, string value)
    {
        var builder = Builder("all", "true");
        builder.Configuration["PaymentIngest:Journal:" + key] = value;
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(builder));
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain(value, error.Message.Split(' '));
    }

    [Fact]
    public async Task CompletedBatchAcknowledgesSuccessAndReplayAndRejectsOnlyDefinitiveFailures()
    {
        using var metrics = new MeasurementLog();
        var first = new Entry();
        Entry[] entries = [first, new() { Record = first.Record }, new(), new(), new(3)];
        var journal = new Journal(entries);
        var log = new Log();
        var success = new PaymentBatchEntry(new(CreatePaymentOutcome.Succeeded, first.Record.PaymentId), null);
        IReadOnlyList<PaymentCreation>? stored = null;
        using var drain = new PaymentIngestDrainService(journal, (items, _) =>
        {
            stored = items;
            return Task.FromResult<IReadOnlyList<PaymentBatchEntry>>([success, success,
                new(new(CreatePaymentOutcome.Conflict, null), null),
                new(new(CreatePaymentOutcome.RejectedByPolicy, null), null), new(null, new TimeoutException())]);
        }, new PostgresTransientFailureDetector(), TimeProvider.System, log);
        await drain.StartAsync(default);
        await entries[4].Retried.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await drain.StopAsync(default);
        Assert.Equal(5, metrics.Total("triway.journal.drained"));
        Assert.Equal(2, metrics.Total("triway.journal.completed", "result=ack"));
        Assert.Equal(1, metrics.Total("triway.journal.completed", "result=retry"));
        Assert.Equal(2, metrics.Total("triway.journal.completed", "result=rejected"));
        Assert.True(Assert.Single(metrics.Values("triway.journal.drain.duration")) >= 0);
        Assert.Equal(5, metrics.Values("triway.journal.lag").Length);
        Assert.Equal(entries.Select(e => new PaymentCreation(e.Record.TenantId, e.Record.Operation,
            e.Record.IdempotencyKey, e.Record.Request)), stored);
        Assert.Equal(["ack", "ack", "conflict", "rejected_by_policy", "retry"], entries.Select(e => e.Status));
        Assert.Equal(TimeSpan.FromSeconds(4), await entries[4].Retried.Task);
        Assert.Equal(2, log.Events.Count(name => name == "payment.ingest.rejected"));
        Assert.DoesNotContain("private-reference", log.Values);
    }

    [Fact]
    public async Task PersistentNonTransientFailureEndsInTheDeadLetterOnlyAfterRepeatedDeliveries()
    {
        using var metrics = new MeasurementLog();
        Entry[] entries = [new(1), new(5)];
        var journal = new Journal(entries);
        var failure = new PaymentBatchEntry(null, new InvalidOperationException("private-reference"));
        using var drain = new PaymentIngestDrainService(journal,
            (_, _) => Task.FromResult<IReadOnlyList<PaymentBatchEntry>>([failure, failure]),
            new PostgresTransientFailureDetector(), TimeProvider.System, new Log());
        await drain.StartAsync(default);
        for (var wait = 0; wait < 50 && entries[1].Status is null; wait++)
            await Task.Delay(100);
        await drain.StopAsync(default);
        Assert.Equal("retry", entries[0].Status);
        Assert.Equal("processing_failed", entries[1].Status);
        Assert.Equal(1, metrics.Total("triway.journal.completed", "result=rejected"));
    }

    [Fact]
    public async Task OnlyPermanentFailuresAreRecordedForTheCheckoutAndAConflictIsNot()
    {
        Entry[] entries = [new(5), new(1), new(1)];
        var journal = new Journal(entries);
        var recorded = new List<(Guid Payment, string Reason)>();
        var store = new RecordingRejections(recorded);
        var failure = new PaymentBatchEntry(null, new InvalidOperationException("private-reference"));
        using var drain = new PaymentIngestDrainService(journal,
            (_, _) => Task.FromResult<IReadOnlyList<PaymentBatchEntry>>([failure,
                new(new(CreatePaymentOutcome.RejectedByPolicy, null), null),
                new(new(CreatePaymentOutcome.Conflict, null), null)]),
            new PostgresTransientFailureDetector(), TimeProvider.System, new Log(), 100, store);
        await drain.StartAsync(default);
        for (var wait = 0; wait < 50 && entries[2].Status is null; wait++)
            await Task.Delay(100);
        await drain.StopAsync(default);

        Assert.Equal([(entries[0].Record.PaymentId, "processing_failed"), (entries[1].Record.PaymentId, "rejected_by_policy")],
            recorded);
        Assert.Equal(["processing_failed", "rejected_by_policy", "conflict"], entries.Select(e => e.Status));
    }

    private sealed class RecordingRejections(List<(Guid, string)> recorded) : IIngestRejectionStore
    {
        public Task RecordAsync(Triway.Pay.Modules.Identity.Domain.TenantId tenantId, Guid paymentId, string reason,
            CancellationToken ct)
        {
            recorded.Add((paymentId, reason));
            return Task.CompletedTask;
        }

        public Task<bool> ContainsAsync(Triway.Pay.Modules.Identity.Domain.TenantId tenantId, Guid paymentId,
            CancellationToken ct) => Task.FromResult(false);
    }

    [Fact]
    public async Task UnavailableStoreDelaysEveryEntryAndPausesBeforeFetchingAgain()
    {
        Entry[] entries = [new(1), new(2), new(100)];
        var journal = new Journal(entries);
        var log = new Log();
        var clock = new DelayClock();
        using var drain = new PaymentIngestDrainService(journal, (_, _) => throw new TimeoutException("private-reference"),
            new PostgresTransientFailureDetector(), clock, log);
        await drain.StartAsync(default);
        await entries[2].Retried.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(1), await clock.Scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, journal.Fetches);
        await drain.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.FromSeconds(1), await entries[0].Retried.Task);
        Assert.Equal(TimeSpan.FromSeconds(2), await entries[1].Retried.Task);
        Assert.Equal(TimeSpan.FromSeconds(30), await entries[2].Retried.Task);
        Assert.Contains("payment.ingest.drain_failed", log.Events);
        Assert.DoesNotContain("private-reference", log.Values);
    }

    [Fact]
    public async Task StopCancelsOutstandingFetchWithoutLoggingFailure()
    {
        var journal = new Journal([]);
        var log = new Log();
        using var drain = new PaymentIngestDrainService(journal, (_, _) => throw new InvalidOperationException(),
            new PostgresTransientFailureDetector(), TimeProvider.System, log);
        await drain.StartAsync(default);
        await journal.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await drain.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(log.Events);
    }

    private sealed class DelayClock : TimeProvider
    {
        public TaskCompletionSource<TimeSpan> Scheduled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Scheduled.SetResult(dueTime);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
        }
    }

    private sealed class Log : IOperationalLog
    {
        public List<string> Events { get; } = [];
        public List<string> Values { get; } = [];
        public void Error(string eventName, IReadOnlyDictionary<string, string> fields)
        {
            Events.Add(eventName);
            Values.AddRange(fields.Values);
        }
    }

    private sealed class Journal(IReadOnlyList<IPaymentIngestEntry> entries) : IPaymentIngestJournal
    {
        public int Fetches { get; private set; }
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task AppendAsync(PaymentIngestRecord record, CancellationToken cancellationToken) => throw new NotSupportedException();

        public async Task<IReadOnlyList<IPaymentIngestEntry>> FetchAsync(int maxCount, TimeSpan maxWait, CancellationToken ct)
        {
            if (++Fetches == 1 && entries.Count > 0)
                return entries;
            Waiting.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        }
    }

    private sealed class Entry(int attempt = 1) : IPaymentIngestEntry
    {
        public PaymentIngestRecord Record { get; init; } = new(Guid.NewGuid(), new(Guid.NewGuid()), "payments.create",
            Guid.NewGuid().ToString(), new(100, "BRL", "pix", "private-reference"), DateTimeOffset.UnixEpoch);
        public int DeliveryAttempt => attempt;
        public string? Status { get; private set; }
        public TaskCompletionSource<TimeSpan> Retried { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task AckAsync(CancellationToken ct) => Complete("ack");
        public Task RejectAsync(string reasonCode, CancellationToken ct) => Complete(reasonCode);

        public Task RetryLaterAsync(TimeSpan delay, CancellationToken ct)
        {
            var result = Complete("retry");
            Retried.SetResult(delay);
            return result;
        }

        private Task Complete(string status)
        {
            Assert.Null(Status);
            Status = status;
            return Task.CompletedTask;
        }
    }
}
