using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Api.Tests;

public sealed partial class PaymentsHttpTests : IAsyncLifetime
{
    private const string ValidBody = """{"amountMinor":50000,"currency":"BRL","method":"pix","merchantReference":"order"}""";
    private const string PaymentsPath = "/v1/payments";
    private readonly PaymentPorts _payments = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public Task InitializeAsync() => StartAsync(null);

    private async Task StartAsync(ICheckoutLinks? links)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddSingleton<ITransientFailureDetector>(new TimeoutIsTransient());
        builder.Services.AddSingleton<IPaymentCreator>(_payments);
        builder.Services.AddSingleton<IPaymentReader>(_payments);
        builder.Services.AddSingleton<IPaymentLister>(new PaymentLister(new ListStore()));
        var refunds = new RefundPorts(_capturedPayment, _uncapturedPayment);
        builder.Services.AddSingleton<IRefundRequester>(refunds);
        builder.Services.AddSingleton<IRefundReader>(refunds);
        _refunds = refunds;
        builder.Services.AddSingleton<ICredentialAuthenticator>(new Credentials());
        if (links is not null)
            builder.Services.AddSingleton(links);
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
    public async Task ListUsesAuthenticatedTenantAndReturnsOnlyPublicFields()
    {
        using var request = Request(HttpMethod.Get,
            $"{PaymentsPath}?tenantId={Credentials.TenantB.Value}&state=unknown&limit=1", "read-only");
        request.Headers.Add("X-Tenant-Id", Credentials.TenantB.Value.ToString());
        using var response = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await ReadJson(response);
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(5, item.EnumerateObject().Count());
        Assert.NotEqual(Guid.Empty, item.GetProperty("id").GetGuid());
        Assert.Equal("unknown", item.GetProperty("state").GetString());
        Assert.Equal(1200, item.GetProperty("amountMinor").GetInt64());
        Assert.Equal("BRL", item.GetProperty("currency").GetString());
        Assert.Equal(DateTimeOffset.UnixEpoch, item.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
    }

    private sealed class ListStore : IPaymentListStore
    {
        public Task<IReadOnlyList<PaymentSummary>> ListAsync(TenantId tenant, PaymentState? state,
            PaymentPosition? after, int take, CancellationToken ct)
        {
            Assert.Equal(Credentials.TenantA, tenant);
            Assert.Equal(PaymentState.Unknown, state);
            Assert.Equal(2, take);
            return Task.FromResult<IReadOnlyList<PaymentSummary>>(
                [new(Guid.NewGuid(), PaymentState.Unknown, 1200, "BRL", DateTimeOffset.UnixEpoch)]);
        }
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("write-only", HttpStatusCode.Forbidden)]
    [InlineData("suspended", HttpStatusCode.Forbidden)]
    public async Task ListRequiresActiveTenantAndReadScope(string? token, HttpStatusCode expected)
    {
        using var request = Request(HttpMethod.Get, PaymentsPath, token);
        using var response = await _http.SendAsync(request);
        if (expected == HttpStatusCode.Forbidden)
            await AssertForbidden(response, token!);
        else
            await AssertProblem(response, expected);
    }

    [Theory]
    [InlineData("limit=abc")]
    [InlineData("limit=101")]
    [InlineData("state=6")]
    [InlineData("cursor=invalid")]
    public async Task ListRejectsInvalidQuery(string query)
    {
        using var request = Request(HttpMethod.Get, $"{PaymentsPath}?{query}", "read-only");
        using var response = await _http.SendAsync(request);
        await AssertProblem(response, HttpStatusCode.BadRequest);
    }

    private sealed class Links : ICheckoutLinks
    {
        public string Create(TenantId tenant, Guid id)
        {
            Assert.Equal(Credentials.TenantA, tenant);
            return $"https://pay.example/checkout/{id}";
        }
    }

    [Fact]
    public async Task OnlyAcceptedCreationIncludesEnabledCheckout()
    {
        await DisposeAsync();
        await StartAsync(new Links());
        using var accepted = await Post();
        var payment = await ReadJson(accepted);
        var id = payment.GetProperty("id").GetGuid();
        Assert.True(accepted.Headers.CacheControl?.NoStore);
        Assert.Equal($"https://pay.example/checkout/{id}", payment.GetProperty("checkoutUrl").GetString());
        using var current = await Get(id, "tenant-a");
        Assert.False((await ReadJson(current)).TryGetProperty("checkoutUrl", out _));
    }

    [Fact]
    public async Task PostReplaysSameIdAndRejectsDifferentBody()
    {
        using var accepted = await Post();
        using var replay = await Post(body: """
            { "merchantReference": "order", "method": "pix", "currency": "BRL", "amountMinor": 50000 }
            """);
        using var conflict = await Post(body: ValidBody.Replace("50000", "50001"));
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        var payment = await ReadJson(accepted);
        Assert.Equal(payment.GetProperty("id").GetGuid(), (await ReadJson(replay)).GetProperty("id").GetGuid());
        Assert.False(payment.TryGetProperty("checkoutUrl", out _));
        Assert.Equal("created", payment.GetProperty("state").GetString());
        Assert.Equal(50000, payment.GetProperty("amountMinor").GetInt64());
        Assert.Equal("BRL", payment.GetProperty("currency").GetString());
        Assert.Equal($"{PaymentsPath}/{payment.GetProperty("id").GetGuid()}", payment.GetProperty("statusUrl").GetString());
        Assert.Equal(payment.GetProperty("statusUrl").GetString(), accepted.Headers.Location?.OriginalString);
        AssertGeneratedCorrelation(accepted);
        await AssertProblem(conflict, HttpStatusCode.Conflict);
        Assert.Equal(1, _payments.Count);
    }

    [Fact]
    public async Task GetReturnsCurrentStateAndHidesCrossTenantPayment()
    {
        using var created = await Post(token: "tenant-b");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var id = (await ReadJson(created)).GetProperty("id").GetGuid();
        _payments.MoveToProcessing(Credentials.TenantB, id);
        using var owner = await Get(id, "tenant-b");
        Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
        var current = await ReadJson(owner);
        Assert.Equal(id, current.GetProperty("id").GetGuid());
        Assert.Equal("processing", current.GetProperty("state").GetString());
        Assert.Equal(50000, current.GetProperty("amountMinor").GetInt64());
        Assert.Equal("BRL", current.GetProperty("currency").GetString());
        AssertGeneratedCorrelation(owner);

        using var hidden = await Get(id, "tenant-a", "tc-08");
        using var missing = await Get(Guid.NewGuid(), "tenant-a", "tc-08");
        await AssertProblem(hidden, HttpStatusCode.NotFound);
        await AssertProblem(missing, HttpStatusCode.NotFound);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await hidden.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task BodyAndHeaderCannotSelectTenant()
    {
        using var request = Request(HttpMethod.Post, PaymentsPath, "tenant-a");
        request.Headers.Add("Idempotency-Key", "shared-key");
        request.Headers.Add("X-Tenant-Id", Credentials.TenantB.Value.ToString());
        request.Content = JsonContent(ValidBody.Replace("}", $",\"tenantId\":\"{Credentials.TenantB.Value}\"}}"));
        using var created = await _http.SendAsync(request);
        using var other = await Post(token: "tenant-b", key: "shared-key");
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, other.StatusCode);
        var id = (await ReadJson(created)).GetProperty("id").GetGuid();
        Assert.NotEqual(id, (await ReadJson(other)).GetProperty("id").GetGuid());
        using var owner = await Get(id, "tenant-a");
        using var hidden = await Get(id, "tenant-b");
        Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
        await AssertProblem(hidden, HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unknown")]
    [InlineData("revoked")]
    public async Task MissingUnknownOrRevokedTokenReturns401(string? token)
    {
        using var post = await Post(token);
        using var get = await Get(Guid.NewGuid(), token);
        foreach (var response in new[] { post, get })
        {
            await AssertProblem(response, HttpStatusCode.Unauthorized);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        }
        Assert.Equal(0, _payments.Count);
    }

    [Theory]
    [InlineData("read-only")]
    [InlineData("suspended")]
    public async Task MissingWriteScopeOrSuspendedTenantReturns403(string token)
    {
        using var response = await Post(token);
        await AssertForbidden(response, token);
        Assert.Equal(0, _payments.Count);
    }

    [Theory]
    [InlineData("write-only")]
    [InlineData("suspended")]
    public async Task MissingReadScopeOrSuspendedTenantReturns403(string token)
    {
        using var response = await Get(Guid.NewGuid(), token);
        await AssertForbidden(response, token);
    }

    [Theory]
    [InlineData(null, ValidBody)]
    [InlineData("", ValidBody)]
    [InlineData("key", "{")]
    [InlineData("key", "{}")]
    [InlineData("key", """{"amountMinor":"50000","currency":"BRL","method":"pix"}""")]
    [InlineData("key", """{"amountMinor":1.5,"currency":"BRL","method":"pix"}""")]
    [InlineData("key", """{"amountMinor":0,"currency":"BRL","method":"pix"}""")]
    [InlineData("key", """{"amountMinor":10,"currency":"USD","method":"pix"}""")]
    [InlineData("key", """{"amountMinor":10,"currency":"BRL","method":"card"}""")]
    public async Task InvalidPostReturns400(string? key, string body)
    {
        using var response = await Post(key: key, body: body);
        await AssertProblem(response, HttpStatusCode.BadRequest);
        Assert.Equal(0, _payments.Count);
    }

    [Fact]
    public async Task BusinessLimitReturns422()
    {
        using var response = await Post(body: ValidBody.Replace("50000", "100001"));
        await AssertProblem(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(0, _payments.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OversizedPayloadReturns413(bool chunked)
    {
        using var request = Request(HttpMethod.Post, PaymentsPath, "tenant-a");
        request.Headers.Add("Idempotency-Key", "large-body");
        request.Content = JsonContent(new string(' ', 64 * 1024) + ValidBody);
        if (chunked)
            request.Headers.TransferEncodingChunked = true;
        using var response = await _http.SendAsync(request);
        await AssertProblem(response, HttpStatusCode.RequestEntityTooLarge);
        Assert.Equal(0, _payments.Count);
    }

    [Fact]
    public async Task CorrelationIdIsEchoedOrReplaced()
    {
        using var accepted = await Post(correlationId: "order_123.dev-1");
        Assert.Equal("order_123.dev-1", Assert.Single(accepted.Headers.GetValues("X-Correlation-Id")));
        using var unsafeId = await Post(key: null, correlationId: "invalid value");
        using var longId = await Post(key: null, correlationId: new string('a', 65));
        foreach (var response in new[] { unsafeId, longId })
        {
            await AssertProblem(response, HttpStatusCode.BadRequest);
            AssertGeneratedCorrelation(response);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnexpectedPortFailureReturnsGenericProblemEvenInDevelopment(bool isAmountFailure)
    {
        _payments.CreationFailure = isAmountFailure
            ? new ArgumentOutOfRangeException("amount", PaymentPorts.InternalMarker)
            : new InvalidOperationException(PaymentPorts.InternalMarker);
        using var request = Request(HttpMethod.Post, PaymentsPath, "tenant-a");
        request.Headers.Add("Idempotency-Key", "key");
        request.Headers.Accept.ParseAdd("text/html");
        request.Content = JsonContent(ValidBody);
        using var response = await _http.SendAsync(request);
        await AssertProblem(response, HttpStatusCode.InternalServerError);
        var content = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(PaymentPorts.InternalMarker, content);
        Assert.DoesNotContain(nameof(InvalidOperationException), content);
        Assert.DoesNotContain(nameof(ArgumentOutOfRangeException), content);
        Assert.DoesNotContain(nameof(PaymentPorts), content);
    }

    [Fact]
    public async Task TransientDependencyFailureReturns503WithRetryAfterAndNoDetails()
    {
        _payments.CreationFailure = new TimeoutException(PaymentPorts.InternalMarker);
        using var request = Request(HttpMethod.Post, PaymentsPath, "tenant-a");
        request.Headers.Add("Idempotency-Key", "key");
        request.Content = JsonContent(ValidBody);
        using var response = await _http.SendAsync(request);
        await AssertProblem(response, HttpStatusCode.ServiceUnavailable);
        Assert.Equal("1", Assert.Single(response.Headers.GetValues("Retry-After")));
        var content = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(PaymentPorts.InternalMarker, content);
        Assert.DoesNotContain(nameof(TimeoutException), content);
    }

    private sealed class TimeoutIsTransient : ITransientFailureDetector
    {
        public bool IsTransient(Exception failure) => failure is TimeoutException;
    }

    private async Task<HttpResponseMessage> Post(string? token = "tenant-a", string? key = "order-key",
        string body = ValidBody, string? correlationId = null)
    {
        using var request = Request(HttpMethod.Post, PaymentsPath, token);
        if (key is not null)
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        if (correlationId is not null)
            request.Headers.Add("X-Correlation-Id", correlationId);
        request.Content = JsonContent(body);
        return await _http.SendAsync(request);
    }

    private async Task<HttpResponseMessage> Get(Guid id, string? token, string? correlationId = null)
    {
        using var request = Request(HttpMethod.Get, $"{PaymentsPath}/{id}", token);
        if (correlationId is not null)
            request.Headers.Add("X-Correlation-Id", correlationId);
        return await _http.SendAsync(request);
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string? token)
    {
        var request = new HttpRequestMessage(method, path);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static StringContent JsonContent(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private static async Task AssertForbidden(HttpResponseMessage response, string token)
    {
        await AssertProblem(response, HttpStatusCode.Forbidden);
        var problem = await ReadJson(response);
        if (token == "suspended")
            Assert.Equal("tenant_suspended", problem.GetProperty("code").GetString());
        else
            Assert.False(problem.TryGetProperty("code", out _));
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await ReadJson(response);
        Assert.Equal((int)expected, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
        Assert.True(response.Headers.Contains("X-Correlation-Id"));
    }

    private static void AssertGeneratedCorrelation(HttpResponseMessage response) =>
        Assert.True(Guid.TryParseExact(Assert.Single(response.Headers.GetValues("X-Correlation-Id")), "N", out _));

    private sealed class Credentials : ICredentialAuthenticator
    {
        internal static readonly TenantId TenantA = new(Guid.NewGuid());
        internal static readonly TenantId TenantB = new(Guid.NewGuid());

        public Task<AuthenticatedContext?> AuthenticateAsync(string bearerToken, CancellationToken ct)
        {
            var tenantId = bearerToken == "tenant-b" ? TenantB : TenantA;
            string[] scopes = bearerToken switch
            {
                "tenant-a" or "tenant-b" or "suspended" or "revoked" =>
                    [Scopes.PaymentsRead, Scopes.PaymentsWrite, Scopes.RefundsWrite],
                "read-only" => [Scopes.PaymentsRead],
                "write-only" => [Scopes.PaymentsWrite],
                "refund-only" => [Scopes.RefundsWrite],
                _ => []
            };
            if (scopes.Length == 0)
                return Task.FromResult<AuthenticatedContext?>(null);

            var client = new ApiClient(tenantId, Guid.NewGuid(), "fixture-reference", scopes,
                bearerToken == "revoked" ? DateTimeOffset.UnixEpoch : null);
            var principal = Principal.FromAuthenticatedIdentity(tenantId, client.ClientId);
            var tenant = new Tenant(tenantId, bearerToken == "suspended" ? TenantStatus.Suspended : TenantStatus.Active);
            return Task.FromResult<AuthenticatedContext?>(new(principal, client, tenant));
        }
    }

    private sealed class PaymentPorts : IPaymentCreator, IPaymentReader
    {
        internal const string InternalMarker = "synthetic-internal-implementation-detail";
        private static readonly PaymentPolicy Policy = new(Money.Create(100000, "BRL"));
        private readonly object _gate = new();
        private readonly Dictionary<(TenantId, string, string), (CreatePaymentRequest Request, Guid Id)> _requests = [];
        private readonly Dictionary<(TenantId, Guid), PaymentOrder> _orders = [];
        internal int Count { get { lock (_gate) return _orders.Count; } }
        internal Exception? CreationFailure { get; set; }

        public Task<CreatePaymentResult> CreateAsync(TenantId tenantId, string operation, string idempotencyKey,
            CreatePaymentRequest request, CancellationToken cancellationToken)
        {
            if (CreationFailure is { } failure)
                throw failure;

            lock (_gate)
            {
                var key = (tenantId, operation, idempotencyKey);
                if (_requests.TryGetValue(key, out var previous))
                    return Task.FromResult(previous.Request == request
                        ? new CreatePaymentResult(CreatePaymentOutcome.Succeeded, previous.Id)
                        : new CreatePaymentResult(CreatePaymentOutcome.Conflict, null));

                var amount = Money.Create(request.AmountMinor, request.Currency);
                if (Policy.IsAboveLimit(amount))
                    return Task.FromResult(new CreatePaymentResult(CreatePaymentOutcome.RejectedByPolicy, null));

                var order = new PaymentOrder(tenantId, amount, Policy, TimeProvider.System);
                _orders.Add((tenantId, order.Id), order);
                _requests.Add(key, (request, order.Id));
                return Task.FromResult(new CreatePaymentResult(CreatePaymentOutcome.Succeeded, order.Id));
            }
        }

        public Task<PaymentDetail?> FindDetailAsync(TenantId tenantId, Guid paymentId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<PaymentOrder?> FindAsync(TenantId tenantId, Guid paymentId, CancellationToken cancellationToken)
        {
            lock (_gate)
                return Task.FromResult(_orders.GetValueOrDefault((tenantId, paymentId)));
        }

        internal void MoveToProcessing(TenantId tenantId, Guid paymentId)
        {
            lock (_gate)
                Assert.True(_orders[(tenantId, paymentId)].TryTransition(PaymentState.Processing,
                    "fixture", "test transition", Guid.NewGuid()));
        }
    }
}
