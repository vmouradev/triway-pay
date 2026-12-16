using System.Net;
using System.Text;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.SharedKernel;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Webhooks.Tests;

public sealed class WebhookFanOutTests : IWebhookEndpointStore, IWebhookDeliveryStore, IOperationalLog, IDnsResolver
{
    private readonly Guid tenant = Guid.NewGuid();
    private readonly List<WebhookEndpoint> endpoints = [];
    private readonly List<WebhookDelivery> deliveries = [];
    private readonly List<string> errors = [];
    private string expectedType = "PaymentCaptured";
    private string? failUrl, rejectUrl;

    private IntegrationEvent Message(string type = "PaymentCaptured") =>
        new(Guid.NewGuid(), type, 1, tenant, Guid.NewGuid(), 17, DateTimeOffset.UnixEpoch, "private", "cause", "{}");

    private WebhookFanOutHandler Handler() => new(this, this, TimeProvider.System, this, ["PaymentCaptured"]);

    public ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("8.8.8.8")]);

    private async Task<ValidatedDestination> Destination(string path) =>
        (await new DestinationPolicy(this).Evaluate("https://example.org/" + path)).Destination!;

    private async Task<WebhookEndpoint> Subscribe(string path, Guid? owner = null, bool enabled = true,
        string type = "PaymentCaptured")
    {
        var item = new WebhookEndpoint(Guid.NewGuid(), owner ?? tenant, await Destination(path),
            [type], enabled, DateTimeOffset.UnixEpoch);
        endpoints.Add(item);
        return item;
    }

    [Fact]
    public async Task EndpointRequiresIdentityApprovedDestinationTimeAndBoundedSubscriptions()
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UnixEpoch;
        var url = await Destination("a");
        Assert.ThrowsAny<ArgumentException>(() => new WebhookEndpoint(default, tenant, url, ["A"], true, now));
        Assert.ThrowsAny<ArgumentException>(() => new WebhookEndpoint(id, default, url, ["A"], true, now));
        Assert.ThrowsAny<ArgumentException>(() => new WebhookEndpoint(id, tenant, url, ["A"], true, default));
        var denied = await new DestinationPolicy(this).Evaluate("https://127.0.0.1/");
        Assert.ThrowsAny<ArgumentException>(() => new WebhookEndpoint(id, tenant, denied.Destination!, ["A"], true, now));
        var longUrl = await Destination(new string('a', 2029));
        Assert.ThrowsAny<ArgumentException>(() => new WebhookEndpoint(id, tenant, longUrl, ["A"], true, now));
        foreach (var invalid in new string[][] { [], [""], ["a b"], ["*"], ["á"], [new string('a', 129)],
                     Enumerable.Range(1, 21).Select(i => $"a{i}").ToArray() })
            Assert.ThrowsAny<ArgumentException>(() => new WebhookEndpoint(id, tenant, url, invalid, true, now));
        var types = Enumerable.Range(1, 20).Select(i => $"a.b_{i}-").ToArray();
        var endpoint = new WebhookEndpoint(id, tenant, await Destination(new string('a', 2028)), types, true, now);
        types[0] = "changed";
        Assert.Equal("a.b_1-", endpoint.EventTypes[0]);
    }

    [Fact]
    public async Task CanonicalBytesAndIdentitySurviveReplay()
    {
        var endpoint = await Subscribe("a");
        var message = Message();
        await Handler().HandleAsync(message, default);
        var first = Assert.Single(deliveries);
        var expected = $$$"""
            {"eventId":"{{{message.EventId}}}","type":"PaymentCaptured","schemaVersion":1,"occurredAt":"1970-01-01T00:00:00Z","aggregateId":"{{{message.AggregateId}}}","data":{}}
            """;
        Assert.Equal(Encoding.UTF8.GetBytes(expected), first.Body.ToArray());
        Assert.Equal(endpoint.Url, first.DestinationUrl);
        Assert.Equal(tenant, first.TenantId);
        Assert.Equal(message.EventId.ToString(), first.EventId);
        await Handler().HandleAsync(message, default);
        Assert.Same(first, Assert.Single(deliveries));
    }

    [Fact]
    public async Task EmptyOrUnrelatedSubscriptionsCannotReceive()
    {
        await Handler().HandleAsync(Message(), default);
        await Subscribe("disabled", enabled: false);
        await Subscribe("other", Guid.NewGuid());
        await Subscribe("different", type: "paymentcaptured");
        await Subscribe("internal", type: "JournalPosted");
        await Handler().HandleAsync(Message(), default);
        await Handler().HandleAsync(Message("JournalPosted"), default);
        Assert.Empty(deliveries);
    }

    [Fact]
    public async Task DelayedNoticeSkipsReenabledOriginAndReachesOnlyOtherActiveSubscribers()
    {
        expectedType = "WebhookEndpointDisabled";
        var origin = await Subscribe("origin", type: expectedType);
        var observer = await Subscribe("observer", type: expectedType);
        await Subscribe("inactive", enabled: false, type: expectedType);
        await Subscribe("foreign", Guid.NewGuid(), type: expectedType);
        var at = DateTimeOffset.UnixEpoch;
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            endpointId = origin.Id, disabledAt = at, reason = "ConsecutiveFailures"
        });
        var message = new IntegrationEvent(Guid.NewGuid(), expectedType, 1, tenant, origin.Id, 1, at, null, null, json,
            new IntegrationEventCatalog([new WebhookEndpointDisabled()]));
        await new WebhookFanOutHandler(this, this, TimeProvider.System, this, [expectedType]).HandleAsync(message, default);
        var delivery = Assert.Single(deliveries);
        Assert.Equal(observer.Id, delivery.EndpointId);
        Assert.DoesNotContain("example.org", Encoding.UTF8.GetString(delivery.Body.Span));
    }

    [Fact]
    public async Task PartialFailureStillQueuesOtherEndpointsAndRetryCompletes()
    {
        failUrl = (await Subscribe("first")).Url;
        await Subscribe("second");
        await Subscribe("third");
        var message = Message();
        await Assert.ThrowsAsync<AggregateException>(() => Handler().HandleAsync(message, default));
        Assert.Equal(2, deliveries.Count);
        failUrl = null;
        await Handler().HandleAsync(message, default);
        Assert.Equal(3, deliveries.Count);
    }

    [Fact]
    public async Task PermanentRejectionOfOneEndpointIsSkippedAndLoggedInsteadOfBlockingTheOutbox()
    {
        var bad = await Subscribe("bad");
        await Subscribe("good");
        rejectUrl = bad.Url;

        await Handler().HandleAsync(Message(), default);

        Assert.Equal("https://example.org/good", Assert.Single(deliveries).DestinationUrl);
        Assert.DoesNotContain("example.org", Assert.Single(errors));
    }

    [Fact]
    public async Task EndpointCreatedAfterTheEventIsNotNotifiedOfIt()
    {
        endpoints.Add(new WebhookEndpoint(Guid.NewGuid(), tenant, await Destination("late"), ["PaymentCaptured"], true,
            DateTimeOffset.UnixEpoch.AddSeconds(1)));
        await Subscribe("early");

        await Handler().HandleAsync(Message(), default);

        Assert.Equal("https://example.org/early", Assert.Single(deliveries).DestinationUrl);
    }

    [Fact]
    public async Task OversizedEnvelopeLogsWithoutPayload()
    {
        await Subscribe("a");
        var message = Message();
        // B07a only constructs empty payloads. Simulate a future schema without relaxing that invariant.
        typeof(IntegrationEvent).GetField("<Payload>k__BackingField",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(message, "{\"private\":\"" + new string('a', 262100) + "\"}");
        await Handler().HandleAsync(message, default);
        Assert.Empty(deliveries);
        Assert.DoesNotContain("private", Assert.Single(errors));
    }

    void IOperationalLog.Error(string eventName, IReadOnlyDictionary<string, string> fields) =>
        errors.Add(eventName + string.Join(",", fields));

    public Task<int> CountAsync(Guid tenantId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<WebhookEndpoint>> ListAsync(Guid tenantId, CancellationToken ct) => throw new NotSupportedException();
    public Task<WebhookEndpoint?> FindAsync(Guid tenantId, Guid endpointId, CancellationToken ct) => throw new NotSupportedException();
    public Task<WebhookEndpoint?> EnableAsync(Guid tenantId, Guid endpointId, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> TryAddAsync(WebhookEndpoint endpoint, int limit, CancellationToken ct) => throw new NotSupportedException();
    Task IWebhookEndpointStore.AddAsync(WebhookEndpoint endpoint, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<WebhookEndpoint>> ListEnabledForEventAsync(Guid tenantId, string eventType,
        CancellationToken cancellationToken)
    {
        Assert.Equal(tenant, tenantId);
        Assert.Equal(expectedType, eventType);
        return Task.FromResult<IReadOnlyList<WebhookEndpoint>>(endpoints);
    }

    Task IWebhookDeliveryStore.EnqueueIfEnabledAsync(WebhookDelivery delivery, CancellationToken ct) => EnqueueAsync(delivery, ct);

    public Task<Guid> EnqueueAsync(WebhookDelivery delivery, CancellationToken cancellationToken)
    {
        if (delivery.DestinationUrl == rejectUrl)
            throw new ArgumentException("permanent");
        if (delivery.DestinationUrl == failUrl)
            throw new InvalidOperationException();
        var existing = deliveries.SingleOrDefault(d => d.TenantId == delivery.TenantId &&
            d.EventId == delivery.EventId && d.DestinationUrl == delivery.DestinationUrl);
        if (existing is null)
            deliveries.Add(delivery);
        else
            Assert.Equal(existing.Body.ToArray(), delivery.Body.ToArray());
        return Task.FromResult(existing?.Id ?? delivery.Id);
    }

    public Task<int> ProcessDueAsync(Guid tenantId, DateTimeOffset cutoffUtc, int limit,
        Func<WebhookDelivery, CancellationToken, Task> process, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
