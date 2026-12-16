using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Api;
using Triway.Pay.Modules.Connect;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class PaymentsEndToEndTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string PaymentsPath = "/v1/payments";
    private const string Key = "end-to-end-order";
    private const string TokenA = "tenant-a";
    private const string TokenB = "tenant-b";
    private const long AmountMinor = 1200;
    private const long PolicyLimit = 10_000;
    private readonly TenantId _tenantA = new(Guid.NewGuid());
    private readonly TenantId _tenantB = new(Guid.NewGuid());
    private WebApplication? _app;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan)
            VALUES ({_tenantA.Value}, 'Active', 'test'), ({_tenantB.Value}, 'Active', 'test')
            """);

        var clock = TimeProvider.System;
        var policy = new PaymentPolicy(Money.Create(PolicyLimit, "BRL"));
        var retention = TimeSpan.FromDays(1);
        var payments = new PaymentIdempotencyService(postgres.Options, policy, clock, retention);
        var refunds = new RefundStore(postgres.Options, clock, retention);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton<IPaymentCreator>(payments);
        builder.Services.AddSingleton<IPaymentReader>(payments);
        builder.Services.AddSingleton<IRefundRequester>(refunds);
        builder.Services.AddSingleton<IRefundReader>(refunds);
        builder.Services.AddSingleton<ICredentialAuthenticator>(new Credentials(_tenantA, _tenantB));
        builder.Services.AddTriwayPayApi();
        _app = builder.Build();
        _app.MapTriwayPayApi();
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) };
    }

    public async Task DisposeAsync()
    {
        _http?.Dispose();
        if (_app is not null)
            await _app.DisposeAsync();
    }

    [Fact]
    public async Task TC01_ConcurrentIdenticalPostsCreateExactlyOnePayment()
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = Enumerable.Range(0, 100).Select(async _ =>
        {
            await start.Task;
            return await CreatePaymentAsync();
        }).ToArray();

        start.SetResult();
        var payments = await Task.WhenAll(calls);

        var id = Assert.Single(payments.Select(payment => payment.Id).Distinct());
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal((1, 1), await CountRowsAsync());
        await using var db = new PaymentsDbContext(postgres.Options);
        var storedId = await db.Database.SqlQuery<Guid>(
            $"""SELECT id AS "Value" FROM payments WHERE tenant_id = {_tenantA.Value}""").SingleAsync();
        Assert.Equal(id, storedId);
    }

    [Fact]
    public async Task TC02_DifferentBodyWithSameKeyConflictsWithoutExtraRows()
    {
        await CreatePaymentAsync();
        using var conflict = await PostAsync(AmountMinor + 1);

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal((1, 1), await CountRowsAsync());
    }

    [Fact]
    public async Task TC08_OwnerReadsCreatedPaymentAndAnotherTenantGets404()
    {
        var created = await CreatePaymentAsync();

        using var ownerRequest = Request(HttpMethod.Get, $"{PaymentsPath}/{created.Id}", TokenA);
        using var owner = await _http.SendAsync(ownerRequest);
        Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
        var payment = await owner.Content.ReadFromJsonAsync<PaymentResponse>();
        Assert.NotNull(payment);
        Assert.Equal(created.Id, payment.Id);
        Assert.Equal("created", payment.State);

        using var crossTenantRequest = Request(HttpMethod.Get, $"{PaymentsPath}/{created.Id}", TokenB);
        using var hidden = await _http.SendAsync(crossTenantRequest);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [Fact]
    public async Task AmountAbovePolicyLimitReturns422WithoutPaymentOrIdempotencyRecord()
    {
        using var rejected = await PostAsync(PolicyLimit + 1);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal((0, 0), await CountRowsAsync());
    }

    [Fact]
    public async Task RefundHttpReservesOnceAndNeverCallsTheProvider()
    {
        var payment = await CreatePaymentAsync();
        using var uncaptured = await PostRefundAsync(payment.Id, 700, "shared");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, uncaptured.StatusCode);

        var provider = new FakePaymentProvider();
        await CaptureAsync(_tenantA, payment.Id, provider);
        using var accepted = await PostRefundAsync(payment.Id, 700, "shared");
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var refund = await accepted.Content.ReadFromJsonAsync<PaymentResponse>();
        Assert.NotNull(refund);
        Assert.Equal("requested", refund.State);
        using var replay = await PostRefundAsync(payment.Id, 700, "shared");
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(refund, await replay.Content.ReadFromJsonAsync<PaymentResponse>());

        using var conflict = await PostRefundAsync(payment.Id, 701, "shared");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var exceeds = await PostRefundAsync(payment.Id, 501, "exceeds");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, exceeds.StatusCode);

        var payments = new PaymentIdempotencyService(postgres.Options, new(Money.Create(PolicyLimit, "BRL")),
            TimeProvider.System, TimeSpan.FromDays(1));
        var otherPayment = await payments.CreateAsync(_tenantB, "payments.create", Key,
            new(AmountMinor, "BRL", "pix", null), CancellationToken.None);
        await CaptureAsync(_tenantB, otherPayment.PaymentId!.Value, provider);
        using var hiddenPost = await PostRefundAsync(otherPayment.PaymentId.Value, 700, "other-tenant");
        Assert.Equal(HttpStatusCode.NotFound, hiddenPost.StatusCode);

        using var owner = Request(HttpMethod.Get, $"/v1/refunds/{refund.Id}", TokenA);
        using var read = await _http.SendAsync(owner);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(refund, await read.Content.ReadFromJsonAsync<PaymentResponse>());
        using var outsider = Request(HttpMethod.Get, $"/v1/refunds/{refund.Id}", TokenB);
        using var hiddenRead = await _http.SendAsync(outsider);
        Assert.Equal(HttpStatusCode.NotFound, hiddenRead.StatusCode);

        await using var db = new PaymentsDbContext(postgres.Options);
        var reserved = await db.Database.SqlQuery<long>(
            $"""SELECT amount_minor AS "Value" FROM refunds WHERE tenant_id = {_tenantA.Value}""").SingleAsync();
        var keys = await db.Database.SqlQuery<int>(
            $"""SELECT count(*)::int AS "Value" FROM refund_idempotency_records WHERE tenant_id = {_tenantA.Value}""")
            .SingleAsync();
        var events = await db.Database.SqlQuery<string>(
            $"""SELECT type AS "Value" FROM outbox WHERE tenant_id = {_tenantA.Value} AND aggregate_id = {refund.Id}""")
            .ToListAsync();
        Assert.Equal(700, reserved);
        Assert.Equal(1, keys);
        Assert.Equal("RefundRequested", Assert.Single(events));
        // O provider fica fora do DI da API: a prova de que o POST não executou o estorno é o estado no banco.
        var state = await db.Database.SqlQuery<string>(
            $"""SELECT state AS "Value" FROM refunds WHERE tenant_id = {_tenantA.Value}""").SingleAsync();
        var otherTenantRefunds = await db.Database.SqlQuery<int>(
            $"""SELECT count(*)::int AS "Value" FROM refunds WHERE tenant_id = {_tenantB.Value}""").SingleAsync();
        Assert.Equal("Requested", state);
        Assert.Equal(0, otherTenantRefunds);
        Assert.Equal(2, provider.AppliedEffectCount); // só as 2 capturas; o estorno nunca chegou ao PSP
    }

    private async Task CaptureAsync(TenantId tenant, Guid paymentId, FakePaymentProvider provider)
    {
        var account = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference",
            [ProviderCapability.Pix, ProviderCapability.Refund]);
        var clock = TimeProvider.System;
        var capture = new PaymentAttemptProcessor(new PaymentAttemptStore(postgres.Options, clock),
            new ProviderRegistry([(account, provider)]), clock, TimeSpan.FromMinutes(1));
        Assert.Equal(PaymentAttemptResult.Processed, await capture.ProcessAsync(tenant, paymentId));
    }

    private async Task<HttpResponseMessage> PostRefundAsync(Guid paymentId, long amountMinor, string key)
    {
        using var request = Request(HttpMethod.Post, $"{PaymentsPath}/{paymentId}/refunds", TokenA);
        request.Headers.Add("Idempotency-Key", key);
        request.Content = JsonContent.Create(new { amountMinor, currency = "BRL" });
        return await _http.SendAsync(request);
    }

    private async Task<PaymentResponse> CreatePaymentAsync()
    {
        using var response = await PostAsync(AmountMinor);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var payment = await response.Content.ReadFromJsonAsync<PaymentResponse>();
        Assert.NotNull(payment);
        return payment;
    }

    private async Task<HttpResponseMessage> PostAsync(long amountMinor)
    {
        using var request = Request(HttpMethod.Post, PaymentsPath, TokenA);
        request.Headers.Add("Idempotency-Key", Key);
        request.Content = JsonContent.Create(new { amountMinor, currency = "BRL", method = "pix" });
        return await _http.SendAsync(request);
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string token) =>
        new(method, path) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } };

    private async Task<(int Payments, int Keys)> CountRowsAsync()
    {
        await using var db = new PaymentsDbContext(postgres.Options);
        var payments = await db.Database.SqlQuery<int>(
            $"""SELECT count(*)::int AS "Value" FROM payments WHERE tenant_id IN ({_tenantA.Value}, {_tenantB.Value})""")
            .SingleAsync();
        var keys = await db.Database.SqlQuery<int>(
            $"""SELECT count(*)::int AS "Value" FROM idempotency_records WHERE tenant_id IN ({_tenantA.Value}, {_tenantB.Value})""")
            .SingleAsync();
        return (payments, keys);
    }

    private sealed record PaymentResponse(Guid Id, string State);

    private sealed class Credentials(TenantId tenantA, TenantId tenantB) : ICredentialAuthenticator
    {
        private readonly AuthenticatedContext _identityA = CreateIdentity(tenantA);
        private readonly AuthenticatedContext _identityB = CreateIdentity(tenantB);

        public Task<AuthenticatedContext?> AuthenticateAsync(string bearerToken, CancellationToken ct) =>
            Task.FromResult<AuthenticatedContext?>(bearerToken switch
            {
                TokenA => _identityA,
                TokenB => _identityB,
                _ => null
            });

        private static AuthenticatedContext CreateIdentity(TenantId tenantId)
        {
            var client = new ApiClient(tenantId, Guid.NewGuid(), "fixture-reference",
                [Scopes.PaymentsRead, Scopes.PaymentsWrite, Scopes.RefundsWrite]);
            return new(Principal.FromAuthenticatedIdentity(tenantId, client.ClientId), client,
                new Tenant(tenantId, TenantStatus.Active));
        }
    }
}
