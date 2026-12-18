using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Triway.Pay.LocalPsp;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.LocalPsp;

namespace Triway.Pay.Modules.Connect.ContractTests;

public sealed class LocalPspPaymentProviderContractTests : IPaymentProviderContract, IAsyncLifetime
{
    private readonly string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly HttpClient client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
    private WebApplication app = null!;

    public async Task InitializeAsync()
    {
        app = Simulator.Build(["--environment", "Development", "--urls", "http://127.0.0.1:0",
            "--Psp:LocalPsp:Token", token]);
        await app.StartAsync();
        client.BaseAddress = new Uri(app.Urls.Single());
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
    }

    protected override Scenario CreateScenario() =>
        new(CreateProvider(), CountEffects, CreateWithTransportFailure);

    private IPaymentProvider CreateProvider() => new LocalPspPaymentProvider(client, token);
    private long CountEffects() => app.Services.GetRequiredService<ConcurrentDictionary<Guid, Account>>()
        .Values.Sum(account => account.AppliedEffects);

    private async Task<ProviderResult> CreateWithTransportFailure(OperationKey key)
    {
        using var http = new HttpClient(new Failure(0)) { BaseAddress = client.BaseAddress };
        return await new LocalPspPaymentProvider(http, token).Create(key, Brl(105));
    }

    [Theory]
    [InlineData(103, ProviderStatus.Captured)]
    [InlineData(104, ProviderStatus.Declined)]
    public async Task Gateway_timeout_is_resolved_by_key(long amount, ProviderStatus expected)
    {
        var provider = CreateProvider();
        var key = new OperationKey("timeout");
        var result = await provider.Create(key, Brl(amount));
        Assert.Equal(expected, result.Status);
        Assert.Equal(result, await provider.Query(key));
        Assert.Equal(result, await provider.Create(key, Brl(amount)));
        using var replay = await Post("timeout", amount);
        Assert.Equal(HttpStatusCode.GatewayTimeout, replay.StatusCode);
    }

    [Fact]
    public async Task Non_brl_amount_is_rejected_instead_of_becoming_brl()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            CreateProvider().Create(new OperationKey("usd-key"), Triway.Pay.SharedKernel.Money.Create(100, "USD")));
    }

    [Fact]
    public async Task Refund_replay_reserves_only_once_and_excess_is_declined()
    {
        var provider = CreateProvider();
        var id = (await provider.Create(new("capture"), Brl(200))).Reference!.Value;
        var refund = await provider.Refund(new("partial"), id, Brl(103));
        Assert.Equal(ProviderStatus.Captured, refund.Status);
        Assert.Equal(refund, await provider.Refund(new("partial"), id, Brl(103)));
        Assert.Equal(ProviderStatus.Declined, (await provider.Refund(new("excess"), id, Brl(98))).Status);
        Assert.Equal(ProviderStatus.Captured, (await provider.Refund(new("rest"), id, Brl(97))).Status);
    }

    [Fact]
    public async Task Pending_cannot_be_refunded_until_confirmed()
    {
        var provider = CreateProvider();
        var initial = await provider.Create(new("pix"), Brl(102));
        var id = initial.Reference!.Value;
        Assert.Equal(ProviderStatus.Pending, initial.Status);
        Assert.Equal(ProviderStatus.Declined, (await provider.Refund(new("early"), id, Brl(50))).Status);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"sandbox/payments/{id.Value}/confirm");
        request.Headers.Authorization = new("Bearer", token);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        Assert.Equal(ProviderStatus.Captured, (await provider.Query(id)).Status);
        Assert.Equal(initial, await provider.Create(new("pix"), Brl(102)));
        Assert.Equal(ProviderStatus.Captured, (await provider.Refund(new("late"), id, Brl(50))).Status);
    }

    [Fact]
    public async Task Http_requires_authentication_key_and_consistent_body()
    {
        using var anonymous = await client.GetAsync("v1/payments?externalReference=a");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var missing = await Post(null, 105);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var invalid = await Post("bad!", 105);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var first = await Post("a", 105);
        first.EnsureSuccessStatusCode();
        using var conflict = await Post("a", 106);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, conflict.StatusCode);
    }

    private async Task<HttpResponseMessage> Post(string? key, long amount)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/payments");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key != null)
            request.Headers.Add("Idempotency-Key", key);
        request.Content = JsonContent.Create(new { amountMinor = amount, currency = "BRL", externalReference = key ?? "a" });
        return await client.SendAsync(request);
    }

    [Theory]
    [InlineData("Production", "http://127.0.0.1:0")]
    [InlineData("Development", "http://0.0.0.0:5081")]
    [InlineData("Development", "http://127.0.0.1:5081;http://*:5082")]
    public void Unsafe_startup_is_rejected(string environment, string url) =>
        Assert.Throws<InvalidOperationException>(() => Simulator.Build(["--environment", environment, "--urls", url]));

    [Theory]
    [InlineData(409)]
    [InlineData(500)]
    [InlineData(200)]
    [InlineData(0)]
    public async Task Ambiguous_post_is_followed_by_one_lookup_and_never_retried(int code)
    {
        var handler = new Failure(code);
        using var http = new HttpClient(handler) { BaseAddress = client.BaseAddress };
        var result = await new LocalPspPaymentProvider(http, token).Create(new("uncertain"), Brl(105));
        Assert.Equal(ProviderStatus.Unknown, result.Status);
        Assert.Equal(["POST /v1/payments", "GET /v1/payments?externalReference=uncertain"], handler.Calls);
    }

    [Fact]
    public async Task Repeating_an_unconfirmed_operation_only_consults()
    {
        var handler = new Failure(504);
        using var http = new HttpClient(handler) { BaseAddress = client.BaseAddress };
        var provider = new LocalPspPaymentProvider(http, token);
        for (var i = 0; i < 2; i++)
            Assert.Equal(ProviderStatus.Unknown, (await provider.Create(new("retry"), Brl(105))).Status);
        Assert.Equal(["POST /v1/payments", "GET /v1/payments?externalReference=retry",
            "GET /v1/payments?externalReference=retry"], handler.Calls);
    }

    [Fact]
    public async Task Accounts_cannot_read_or_refund_another_capture()
    {
        var first = new LocalPspPaymentProvider(client, token, Guid.NewGuid());
        var second = new LocalPspPaymentProvider(client, token, Guid.NewGuid());
        var key = new OperationKey("shared");
        var id = (await first.Create(key, Brl(105))).Reference!.Value;
        Assert.Equal(ProviderStatus.Unknown, (await second.Query(key)).Status);
        Assert.Equal(ProviderStatus.Unknown, (await second.Query(id)).Status);
        Assert.Equal(ProviderStatus.Declined, (await second.Refund(new("cross"), id, Brl(50))).Status);
        Assert.Equal(ProviderStatus.Declined, (await second.Create(key, Brl(101))).Status);
    }

    [Fact]
    public async Task Duplicate_external_reference_is_resolved_by_lookup()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/payments");
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.Add("Idempotency-Key", "original");
        request.Content = JsonContent.Create(new { amountMinor = 105, currency = "BRL", externalReference = "dup" });
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var provider = CreateProvider();
        var key = new OperationKey("dup");
        var existing = await provider.Query(key);
        Assert.Equal(ProviderStatus.Captured, existing.Status);
        Assert.Equal(existing, await provider.Create(key, Brl(105)));
    }

    [Fact]
    public async Task Simultaneous_refunds_cannot_overdraw()
    {
        var provider = CreateProvider();
        var id = (await provider.Create(new("funds"), Brl(105))).Reference!.Value;
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            provider.Refund(new($"refund-{i}"), id, Brl(60))));
        Assert.Single(results, r => r.Status == ProviderStatus.Captured);
        Assert.Equal(7, results.Count(r => r.Status == ProviderStatus.Declined));
    }

    private sealed class Failure(int code) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            if (request.Method == HttpMethod.Get)
                throw new HttpRequestException();
            if (code == 0)
                throw new TaskCanceledException();
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent("{") });
        }
    }
}
