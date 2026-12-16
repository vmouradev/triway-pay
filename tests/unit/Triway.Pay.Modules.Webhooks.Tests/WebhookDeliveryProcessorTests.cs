using System.Net;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Webhooks.Tests;

public sealed class WebhookDeliveryProcessorTests : TimeProvider, IWebhookDeliveryStore, IDnsResolver,
    IWebhookTransport, IWebhookKeyring, IWebhookKeyringProvider, IOperationalLog
{
    private readonly Guid endpoint = Guid.NewGuid();
    private int keyLookups;
    private bool providerError;
    private readonly Guid tenant = Guid.NewGuid();
    private readonly List<WebhookDelivery> items = [];
    private readonly List<string> logs = [];
    private readonly CancellationTokenSource stop = new();
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;
    private IPAddress ip = IPAddress.Parse("8.8.8.8");
    private WebhookSendResult result = WebhookSendResult.Delivered;
    private WebhookKey? key = new("active", "synthetic-secret-synthetic-secret"u8.ToArray());
    private bool cancelOnSend, throwOnSend, keyError, emptyDns;
    private int sends, lookups;
    private readonly List<(string EventId, byte[] Body, string Signature)> requests = [];

    public override DateTimeOffset GetUtcNow() => now;
    private WebhookDelivery Add(string url = "https://example.org/private-url", Guid? owner = null)
    {
        var item = new WebhookDelivery(owner ?? tenant, "evt", url, "private-body"u8.ToArray(), now, endpoint);
        items.Add(item);
        return item;
    }

    private Task<int> Run() => Processor().RunBatchAsync(tenant, 5, stop.Token);

    private WebhookDeliveryProcessor Processor(TimeSpan? timeout = null, IWebhookKeyringProvider? provider = null) =>
        new(this, new DestinationPolicy(this), provider ?? this, this, new WebhookRetryPolicy(() => 1, 2), this, this, timeout);

    public Task<IWebhookKeyring?> GetAsync(Guid tenantId, Guid endpointId, CancellationToken cancellationToken)
    {
        keyLookups++;
        Assert.Equal(tenant, tenantId);
        Assert.Equal(endpoint, endpointId);
        if (providerError) throw new WebhookSecretException();
        return Task.FromResult<IWebhookKeyring?>(key is null ? null : this);
    }

    private sealed class Secrets(Guid owner, Guid target) : IWebhookSecretStore
    {
        public WebhookKey[] Keys { get; set; } = [];
        public Task<WebhookKey[]> ListValidKeysAsync(Guid tenantId, Guid endpointId, CancellationToken ct) =>
            Task.FromResult(tenantId == owner && endpointId == target ? Keys : Array.Empty<WebhookKey>());
        public Task<IssuedWebhookSecret> CreateAsync(Guid tenantId, Guid endpointId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<IssuedWebhookSecret> RotateAsync(Guid tenantId, Guid endpointId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<bool> HasValidKeyAsync(Guid tenantId, Guid endpointId, string? keyId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<RetireSecretOutcome> RetireAsync(Guid tenantId, Guid endpointId, string keyId, RetirementRequest mode, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task EndpointSnapshotSignsWithCurrentAndVerifiesPreviousDuringOverlap()
    {
        var secrets = new Secrets(tenant, endpoint);
        var provider = new SecretStoreKeyringProvider(secrets);
        Assert.Null(await provider.GetAsync(tenant, endpoint));
        secrets.Keys = [key!];
        var processor = Processor(provider: provider);
        Add();
        result = WebhookSendResult.RetryableFailure;
        await processor.RunBatchAsync(tenant, 1);
        AssertSignedRequest(Assert.Single(requests));
        now = now.AddSeconds(30);
        var current = new WebhookKey("current", new byte[32]);
        secrets.Keys = [current, key!];
        result = WebhookSendResult.Delivered;
        await processor.RunBatchAsync(tenant, 1);
        Assert.Equal(2, sends);
        Assert.Contains(",kid=current,", requests[1].Signature);
        var snapshot = await provider.GetAsync(tenant, endpoint);
        secrets.Keys[0] = key!;
        Assert.Same(current, snapshot!.GetCurrentSigningKey());
        Assert.Null(snapshot.FindVerificationKey("CURRENT"));
        var verifier = new WebhookVerifier(snapshot, this);
        Assert.All(requests, r => Assert.Equal(WebhookVerificationResult.Valid,
            verifier.Verify(r.EventId, r.Body, r.Signature)));
    }

    [Fact]
    public async Task SecretFailureDefersAndLogsOnlyIdentifiers()
    {
        providerError = true;
        var item = Add();
        await Run();
        Assert.Equal(1, keyLookups);
        Assert.Equal(0, sends);
        Assert.Equal(0, lookups);
        Assert.Equal(0, item.Attempts);
        Assert.Equal(now.AddMinutes(1), item.NextAttemptAtUtc);
        var entry = Assert.Single(logs);
        Assert.Contains(item.Id.ToString(), entry);
        Assert.Contains(tenant.ToString(), entry);
        Assert.Contains(item.EventId, entry);
        Assert.DoesNotContain("exceptionType", entry);
        Assert.DoesNotContain(endpoint.ToString(), entry);
        AssertSafeLog();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.99)]
    [InlineData(60001)]
    public void RejectsInvalidDnsTimeout(double milliseconds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Processor(TimeSpan.FromMilliseconds(milliseconds)));

    [Fact]
    public void AcceptsInclusiveTimeoutLimits()
    {
        Processor(TimeSpan.FromMilliseconds(1));
        Processor(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task LegacyDeliveryDefersWithoutLookupOrSend()
    {
        var item = new WebhookDelivery(tenant, "evt", "https://example.org/", [1], now);
        items.Add(item);
        await Run();
        Assert.Equal(0, keyLookups);
        Assert.Equal(0, lookups);
        Assert.Equal(0, sends);
        Assert.Equal(0, item.Attempts);
        Assert.Equal(now.AddMinutes(1), item.NextAttemptAtUtc);
    }

    [Fact]
    public async Task MissingKeyDefersBeforeDns()
    {
        key = null;
        var item = Add();
        await Run();
        Assert.Equal(0, lookups);
        Assert.Equal(0, item.Attempts);
        Assert.Equal(now.AddMinutes(1), item.NextAttemptAtUtc);
    }

    [Fact]
    public async Task SlowDnsRetriesOnlyTheAffectedItem()
    {
        var slow = Add("https://slow.example/");
        var next = Add();
        Assert.Equal(2, await Processor(TimeSpan.FromMilliseconds(50))
            .RunBatchAsync(tenant, 5, stop.Token).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(WebhookSendResult.RetryableFailure, slow.LastResult);
        Assert.Equal(now.AddSeconds(30), slow.NextAttemptAtUtc);
        Assert.False(stop.IsCancellationRequested);
        Assert.Equal(WebhookDeliveryState.Delivered, next.State);
        Assert.Equal(1, sends);
    }

    [Fact]
    public async Task CallerCancellationDuringDnsDoesNotSpendAnAttempt()
    {
        var item = Add("https://slow.example/");
        var batch = Run();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => batch);
        Assert.Equal(0, item.Attempts);
        Assert.Equal(0, sends);
    }

    [Fact]
    public async Task SignsExactBytesWithCurrentKeyAndOnlySendsForTenant()
    {
        var other = Add(owner: Guid.NewGuid());
        var item = Add();
        result = WebhookSendResult.RetryableFailure;
        Assert.Equal(1, await Run());
        AssertSignedRequest(Assert.Single(requests));
        Assert.Equal(0, await Run());
        now = now.AddSeconds(30);
        key = new("rotated", new byte[32]);
        result = WebhookSendResult.Delivered;
        await Run();
        Assert.Equal(WebhookDeliveryState.Delivered, item.State);
        Assert.Equal(2, sends);
        AssertSignedRequest(requests[1]);
        Assert.Equal(0, other.Attempts);
    }

    private void AssertSignedRequest((string EventId, byte[] Body, string Signature) request)
    {
        Assert.Equal("evt", request.EventId);
        Assert.Equal("private-body"u8.ToArray(), request.Body);
        Assert.Equal(new WebhookSigner(this, this).Sign(request.EventId, request.Body), request.Signature);
    }

    [Theory]
    [InlineData(true, WebhookDeliveryState.Failed, 1)]
    [InlineData(false, WebhookDeliveryState.Exhausted, 2)]
    public async Task RetryRechecksDnsAndHonorsLimit(bool rebind, WebhookDeliveryState expected, int sent)
    {
        var item = Add();
        result = WebhookSendResult.RetryableFailure;
        await Run();
        now = now.AddSeconds(30);
        if (rebind) ip = IPAddress.Loopback;
        await Run();
        Assert.Equal(2, lookups);
        Assert.Equal(sent, sends);
        Assert.Equal(expected, item.State);
        Assert.Equal(0, await Run());
    }

    [Fact]
    public async Task TransientDnsFailureIsRetriedInsteadOfFailingPermanently()
    {
        var item = Add();
        emptyDns = true;
        Assert.Equal(1, await Run());
        Assert.Equal(WebhookDeliveryState.Pending, item.State);
        Assert.Equal(0, sends);
        now = now.AddSeconds(30);
        emptyDns = false;
        await Run();
        Assert.Equal(WebhookDeliveryState.Delivered, item.State);
    }

    [Fact]
    public async Task PolicyDenialAndPermanentFailureStopImmediately()
    {
        var denied = Add("http://example.org");
        var permanent = Add();
        result = WebhookSendResult.PermanentFailure;
        Assert.Equal(2, await Run());
        Assert.Equal(WebhookSendResult.Blocked, denied.LastResult);
        Assert.Equal(WebhookDeliveryState.Failed, permanent.State);
        Assert.Equal(1, sends);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingKeyDefersWithoutSpendingAnAttempt(bool throws)
    {
        var item = Add();
        keyError = throws;
        if (!throws) key = null;
        await Run();
        Assert.Equal(0, sends);
        Assert.Equal(0, item.Attempts);
        Assert.True(item.NextAttemptAtUtc > now);
        AssertSafeLog();
        keyError = false;
        key = new("available", new byte[32]);
        now = item.NextAttemptAtUtc.Value;
        await Run();
        Assert.Equal(WebhookDeliveryState.Delivered, item.State);
    }

    [Fact]
    public async Task TransportExceptionIsRetriedWithoutLoggingSensitiveValues()
    {
        var item = Add();
        throwOnSend = true;
        await Run();
        Assert.Equal(WebhookSendResult.RetryableFailure, item.LastResult);
        AssertSafeLog();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationDuringSendStillRecordsOutcome(bool throws)
    {
        var item = Add();
        Add();
        cancelOnSend = true;
        throwOnSend = throws;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run());
        Assert.Equal(1, sends);
        Assert.Equal(throws ? WebhookSendResult.RetryableFailure : WebhookSendResult.Delivered, item.LastResult);
    }

    [Fact]
    public async Task AlreadyCancelledDoesNotSend()
    {
        Add();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run());
        Assert.Equal(0, sends);
    }

    private void AssertSafeLog()
    {
        Assert.NotEmpty(logs);
        Assert.All(logs, entry =>
        {
            foreach (var value in new[] { "private-body", "private-url", "synthetic-secret", "v1=", "https://" })
                Assert.DoesNotContain(value, entry);
        });
    }

    void IOperationalLog.Error(string eventName, IReadOnlyDictionary<string, string> fields) =>
        logs.Add(eventName + string.Join(",", fields));

    public WebhookKey GetCurrentSigningKey() => keyError
        ? throw new InvalidOperationException("synthetic-secret") : key!;
    public WebhookKey? FindVerificationKey(string keyId) => keyId == key?.KeyId ? key : null;

    public async ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        lookups++;
        if (host == "slow.example")
        {
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            catch (OperationCanceledException) { return []; }
        }
        return emptyDns ? [] : [ip];
    }

    public Task<WebhookSendResult> SendAsync(ValidatedDestination destination, string eventId,
        ReadOnlyMemory<byte> body, string signatureHeader, CancellationToken cancellationToken)
    {
        sends++;
        requests.Add((eventId, body.ToArray(), signatureHeader));
        if (cancelOnSend) stop.Cancel();
        if (throwOnSend)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new IOException("private-body synthetic-secret https://example.org/private-url " + signatureHeader);
        }
        return Task.FromResult(result);
    }

    Task IWebhookDeliveryStore.EnqueueIfEnabledAsync(WebhookDelivery item, CancellationToken token) => throw new NotSupportedException();
    public Task<Guid> EnqueueAsync(WebhookDelivery item, CancellationToken token) => throw new NotSupportedException();

    public async Task<int> ProcessDueAsync(Guid tenantId, DateTimeOffset cutoff, int limit,
        Func<WebhookDelivery, CancellationToken, Task> process, CancellationToken token)
    {
        var due = items.Where(i => i.TenantId == tenantId && i.NextAttemptAtUtc <= cutoff).Take(limit).ToArray();
        foreach (var item in due)
        {
            token.ThrowIfCancellationRequested();
            await process(item, token);
            token.ThrowIfCancellationRequested();
        }
        return due.Length;
    }
}
