using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Api;
using Triway.Pay.Host;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class CheckoutTests : IAsyncLifetime
{
    private readonly TenantId tenant = new(Guid.NewGuid());
    private readonly Guid id = Guid.NewGuid();
    private readonly Clock clock = new();
    private readonly Data data = new();
    private readonly Simulator simulator = new();
    private WebApplication? app;
    private HttpClient http = null!;
    private CheckoutLinks links = null!;

    private static WebApplicationBuilder Builder(string environment = "Development")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["Checkout:Enabled"] = "true";
        builder.Configuration["Checkout:PublicBaseUrl"] = "https://pay.example/";
        builder.Configuration["Checkout:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Psp:Mode"] = "Fake";
        return builder;
    }

    [Theory]
    [InlineData("SigningKey", null)]
    [InlineData("SigningKey", "invalid")]
    [InlineData("SigningKey", "YQ==")]
    [InlineData("TokenMinutes", "4")]
    [InlineData("TokenMinutes", "1441")]
    [InlineData("PublicBaseUrl", "https://pay.example/?x=1")]
    [InlineData("PublicBaseUrl", "http://pay.example")]
    public void InvalidConfigurationStopsHost(string key, string? value)
    {
        var builder = Builder();
        builder.Configuration["Checkout:" + key] = value;
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(builder));
        Assert.Contains("Checkout:" + key, error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HostWiresCreationAndPublicRouteTogether(bool isEnabled)
    {
        var builder = Builder();
        builder.Configuration["ConnectionStrings:Payments"] = "Host=127.0.0.1;Port=1;Database=offline";
        builder.Configuration["Psp:Provider"] = "LocalPsp";
        builder.Configuration["Psp:LocalPsp:BaseUrl"] = "http://127.0.0.1:5081";
        builder.Configuration["Psp:LocalPsp:Token"] = Guid.NewGuid().ToString("N");
        builder.Configuration["Checkout:Enabled"] = isEnabled.ToString();
        builder.Services.AddSingleton<ICheckoutQr, TestQr>();
        await using var host = HostComposition.Build(builder);
        var routes = ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)host).DataSources
            .SelectMany(source => source.Endpoints).OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>();
        Assert.Equal(isEnabled, routes.Any(endpoint => endpoint.RoutePattern.RawText == "/checkout/{id:guid}"));
        Assert.Equal(isEnabled, host.Services.GetService<ICheckoutLinks>() is not null);
        Assert.Equal(isEnabled, host.Services.GetService<ICheckoutSimulator>() is not null);
    }

    private async Task Start(string environment = "Development", string provider = "LocalPsp",
        bool isPrimary = false, int limit = 60, IIngestRejectionStore? rejections = null)
    {
        var builder = Builder(environment);
        builder.Configuration["Psp:Provider"] = provider;
        builder.Configuration["RateLimiting:Anonymous:PermitPerMinute"] = limit.ToString();
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddScoped<ICredentialAuthenticator, NoCredentials>();
        builder.Services.AddTriwayPayApi();
        builder.Services.AddRazorComponents();
        builder.Services.AddSingleton<ICheckoutQr, TestQr>();
        CheckoutComposition.AddServices(builder);
        builder.Services.AddSingleton<IPaymentReader>(data);
        builder.Services.AddSingleton<IPaymentAttemptStore>(data);
        builder.Services.AddSingleton<ICheckoutSimulator>(simulator);
        if (isPrimary)
            builder.Services.AddSingleton(new PendingPaymentHint(2));
        if (rejections is not null)
            builder.Services.AddSingleton(rejections);
        app = builder.Build();
        AppComposition.UseSecurityHeaders(app);
        app.MapTriwayPayApi();
        CheckoutComposition.Map(app);
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { BaseAddress = new Uri(app.Urls.Single()) };
        links = app.Services.GetRequiredService<CheckoutLinks>();
        data.Owner = tenant;
        data.Id = id;
    }

    private string PathFor(TenantId owner) => new Uri(links.Create(owner, id)).PathAndQuery;

    [Fact]
    public async Task InvalidExpiredAndMismatchedLinksHaveSame404BeforeReading()
    {
        await Start();
        var path = PathFor(tenant);
        Assert.StartsWith($"https://pay.example/checkout/{id}?t=v1.", links.Create(tenant, id));
        var other = PathFor(new TenantId(Guid.NewGuid()));
        string? previous = null;
        foreach (var invalid in new[] { path.Split('?')[0], path + "&t=x", path.Split('?')[0] + "?t=v1." + new string('.', 76), path.Replace("v1.", "v2."),
            path.Replace(id.ToString(), Guid.NewGuid().ToString()), path[..^1] + (path[^1] == 'A' ? 'B' : 'A'),
            path[..path.IndexOf("v1.")] + other.Split("t=")[1][..30] + path.Split("t=")[1][30..], path })
        {
            if (invalid == path)
                clock.Now = clock.Now.AddMinutes(60);
            using var result = await http.GetAsync(invalid);
            Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
            Headers(result);
            var body = await result.Content.ReadAsStringAsync();
            Assert.Equal(previous ??= body, body);
            Assert.Contains("Link indisponível", WebUtility.HtmlDecode(body));
            Assert.Contains("<style>", body);
            Assert.DoesNotContain("refresh", body);
        }
        Assert.Empty(data.Reads);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(PathFor(new TenantId(Guid.NewGuid())))).StatusCode);
        Assert.NotEqual(tenant, Assert.Single(data.Reads));
    }

    [Theory]
    [InlineData(PaymentState.Created, "Preparando seu pagamento", true)]
    [InlineData(PaymentState.Processing, "Preparando seu pagamento", true)]
    [InlineData(PaymentState.Pending, "Aguardando pagamento", true)]
    [InlineData(PaymentState.Authorized, "Em análise", true)]
    [InlineData(PaymentState.Unknown, "Em análise", true)]
    [InlineData(PaymentState.Captured, "Pagamento confirmado", false)]
    [InlineData(PaymentState.Declined, "Pagamento recusado", false)]
    [InlineData(PaymentState.Expired, "Pagamento expirado", false)]
    [InlineData(PaymentState.Cancelled, "Pagamento cancelado", false)]
    [InlineData(PaymentState.Refunded, "Pagamento estornado", false)]
    [InlineData(PaymentState.PartiallyRefunded, "Pagamento parcialmente estornado", false)]
    public async Task PublicHtml(PaymentState state, string title, bool isRefreshing)
    {
        await Start();
        data.State = state;
        http.DefaultRequestHeaders.Add("Cookie", "__Host-App=ignored");
        http.DefaultRequestHeaders.Add("Authorization", "Bearer ignored");
        using var response = await http.GetAsync(PathFor(tenant));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Headers(response);
        var raw = await response.Content.ReadAsStringAsync();
        var html = WebUtility.HtmlDecode(raw);
        Assert.Contains(title, html);
        Assert.Contains("R$ 12,34", html);
        Assert.Contains("Pedido", html);
        Assert.Contains("Pagamento processado por <strong>Triway Pay</strong>", html);
        Assert.Contains("lang=\"pt-BR\"", html);
        Assert.DoesNotContain("<script", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<nav", raw);
        Assert.DoesNotContain(tenant.Value.ToString(), html);
        Assert.DoesNotContain(id.ToString(), html);
        Assert.DoesNotContain("?t=", html);
        Assert.DoesNotContain("operation-secret", html);
        Assert.Equal(isRefreshing, html.Contains("http-equiv=\"refresh\" content=\"3\""));
        Assert.Equal(state == PaymentState.Pending, html.Contains("br.gov.bcb.pix"));
        Assert.DoesNotContain(data.Reference, html);
        Assert.Equal(state == PaymentState.Pending, html.Contains("Simular pagamento do cliente"));
        Assert.All(data.Reads, actual => Assert.Equal(tenant, actual));
        if (state == PaymentState.Pending)
        {
            Assert.Contains("QR Code Pix", html);
            Assert.Contains("readonly", html);
            Assert.Contains("60 min", html);
        }
        if (state == PaymentState.Unknown)
            Assert.Contains("não pague de novo", html);
        if (state == PaymentState.Captured)
            Assert.Contains("Comprovante", html);
    }

    [Fact]
    public async Task MissingPrimaryIsPreparingAndRateLimitIncludesFailures()
    {
        await Start(isPrimary: true, limit: 2);
        data.State = null;
        Assert.Contains("Preparando seu pagamento", await http.GetStringAsync(PathFor(tenant)));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/checkout/{id}")).StatusCode);
        using var limited = await http.GetAsync(PathFor(tenant));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        Headers(limited);
    }

    [Fact]
    public async Task RejectedIngestShowsAFinalFailureAndStopsRefreshing()
    {
        await Start(isPrimary: true, rejections: new Rejected(true));
        data.State = null;

        var html = WebUtility.HtmlDecode(await http.GetStringAsync(PathFor(tenant)));

        Assert.Contains("Não foi possível processar", html);
        Assert.Contains("nenhum valor foi cobrado", html);
        Assert.DoesNotContain("Preparando seu pagamento", html);
        Assert.DoesNotContain("refresh", html);
    }

    [Fact]
    public async Task NotRejectedKeepsPreparing()
    {
        await Start(isPrimary: true, rejections: new Rejected(false));
        data.State = null;

        Assert.Contains("Preparando seu pagamento", await http.GetStringAsync(PathFor(tenant)));
    }

    private sealed class Rejected(bool value) : IIngestRejectionStore
    {
        public Task RecordAsync(TenantId tenantId, Guid paymentId, string reason, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> ContainsAsync(TenantId tenantId, Guid paymentId, CancellationToken ct) => Task.FromResult(value);
    }

    [Theory]
    [InlineData("Production", "LocalPsp")]
    [InlineData("Staging", "LocalPsp")]
    [InlineData("Development", "Fake")]
    public async Task SimulationIsLocalOnly(string environment, string provider)
    {
        await Start(environment, provider);
        var path = PathFor(tenant);
        Assert.DoesNotContain("<form", await http.GetStringAsync(path));
        Assert.Contains((await http.PostAsync(path, null)).StatusCode,
            new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Equal(0, simulator.Calls);
    }

    [Fact]
    public async Task OnlyBoundFormCanConfirmPendingAttempt()
    {
        await Start();
        var path = PathFor(tenant);
        var html = await http.GetStringAsync(path);
        var proof = Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(proof);
        Task<HttpResponseMessage> Post(string value) => http.PostAsync(path,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = value }));
        Assert.Contains("action=\"#\"", html);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("wrong")).StatusCode);
        clock.Now = clock.Now.AddMinutes(1);
        using var otherLink = await http.PostAsync(PathFor(tenant),
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = proof }));
        Assert.Equal(HttpStatusCode.BadRequest, otherLink.StatusCode);
        Assert.Equal(0, simulator.Calls);
        Assert.Equal(HttpStatusCode.SeeOther, (await Post(proof)).StatusCode);
        Assert.Equal(1, simulator.Calls);
        data.State = PaymentState.Unknown;
        Assert.Equal(HttpStatusCode.NotFound, (await Post(proof)).StatusCode);
        Assert.Equal(1, simulator.Calls);
    }

    private static void Headers(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.False(response.Headers.Contains("Set-Cookie"));
        var csp = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'none'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        http?.Dispose();
        if (app is not null)
            await app.DisposeAsync();
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class NoCredentials : ICredentialAuthenticator
    {
        public Task<AuthenticatedContext?> AuthenticateAsync(string bearerToken, CancellationToken ct) =>
            throw new InvalidOperationException();
    }

    [Fact]
    public async Task ConfirmationUsesLocalAccountThenQueriesOriginalOperation()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var psp = builder.Build();
        var account = DevelopmentAccounts.StableAccountId(tenant);
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var confirmed = new List<string>();
        psp.MapPost($"/sandbox/payments/{data.Reference}/confirm", (Microsoft.AspNetCore.Http.HttpRequest request) =>
        {
            Assert.True(request.Headers.Authorization == $"Bearer {secret}");
            confirmed.Add(request.Headers["X-Local-Account"].ToString());
        });
        await psp.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(psp.Urls.Single()) };
        var updates = new Updates();
        var local = new CheckoutSimulator(client, secret, updates);
        var attempt = new PaymentAttempt(Guid.NewGuid(), account, new OperationKey("local-operation"),
            new ProviderReference(data.Reference));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            local.ConfirmAsync(tenant, attempt with { ProviderAccountId = Guid.NewGuid() }, default));
        await local.ConfirmAsync(tenant, attempt, default);
        Assert.Equal(account.ToString("N"), Assert.Single(confirmed));
        Assert.Equal(("localpsp", tenant, account, attempt.OperationKey.Value), Assert.Single(updates.Queries));
    }

    private sealed class Updates : IProviderUpdateHandler
    {
        public List<(string, TenantId, Guid, string)> Queries { get; } = [];

        public Task HandleAsync(string provider, Guid eventId, TenantId tenant, Guid accountId, string operationKey,
            CancellationToken ct)
        {
            Queries.Add((provider, tenant, accountId, operationKey));
            return Task.CompletedTask;
        }
    }

    private sealed class TestQr : ICheckoutQr
    {
        public Triway.Pay.App.PixPattern Encode(string reference) => new(1, "M0 0h1v1h-1z");
    }

    private sealed class Simulator : ICheckoutSimulator
    {
        public int Calls { get; private set; }
        public Task ConfirmAsync(TenantId tenant, PaymentAttempt attempt, CancellationToken ct)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class Data : IPaymentReader, IPaymentAttemptStore
    {
        public TenantId Owner { get; set; }
        public Guid Id { get; set; }
        public PaymentState? State { get; set; } = PaymentState.Pending;
        public List<TenantId> Reads { get; } = [];
        public string Reference { get; } = Guid.NewGuid().ToString("N");
        public Task<PaymentDetail?> FindDetailAsync(TenantId tenant, Guid id, CancellationToken ct)
        {
            Reads.Add(tenant);
            return Task.FromResult<PaymentDetail?>(tenant == Owner && id == Id && State is { } state
                ? new(id, state, 1234, "BRL", DateTimeOffset.UnixEpoch, null, "Pedido <script>") : null);
        }

        public Task<PaymentAttemptSnapshot?> LoadAsync(TenantId tenant, Guid id, CancellationToken ct)
        {
            Assert.Equal(Owner, tenant);
            Assert.Equal(Id, id);
            return Task.FromResult<PaymentAttemptSnapshot?>(new(
                PaymentOrder.Rehydrate(id, tenant, Money.Create(1234, "BRL"), State!.Value, 2, TimeProvider.System),
                new(Guid.NewGuid(), Guid.NewGuid(), new OperationKey("operation-secret"), new ProviderReference(Reference))));
        }

        public Task<PaymentOrder?> FindAsync(TenantId tenant, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryStartAsync(TenantId tenant, Guid id, PaymentAttempt attempt, PaymentTransition transition,
            CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryRecordOutcomeAsync(TenantId tenant, Guid id, PaymentAttempt attempt, PaymentTransition transition,
            CancellationToken ct) => throw new NotSupportedException();
        public Task DeferAsync(TenantId tenant, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListStuckPaymentIdsAsync(TenantId tenant, DateTimeOffset cutoff, int limit,
            CancellationToken ct) => throw new NotSupportedException();
    }
}
