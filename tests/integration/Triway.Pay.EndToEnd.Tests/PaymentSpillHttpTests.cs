using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Api;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.EndToEnd.Tests;

[Collection("Host environment")]
public sealed class PaymentSpillHttpTests
{
    [Theory]
    [InlineData(true, true, HttpStatusCode.Accepted)]
    [InlineData(true, false, HttpStatusCode.ServiceUnavailable)]
    [InlineData(false, true, HttpStatusCode.ServiceUnavailable)]
    public async Task OnlyAuthenticatedAndAcknowledgedRequestsReturn202(bool isAuthenticated, bool isAvailable,
        HttpStatusCode status)
    {
        using var metrics = new MeasurementLog();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var journal = new Journal(isAvailable);
        var detector = new PostgresTransientFailureDetector();
        var auth = new Authenticator(isAuthenticated);
        builder.Services.AddSingleton<ICredentialAuthenticator>(auth);
        builder.Services.AddSingleton<ITransientFailureDetector>(detector);
        builder.Services.AddSingleton<IPaymentCreator>(new SpillingPaymentCreator(new OfflineCreator(), journal,
            detector, TimeProvider.System, TimeSpan.FromSeconds(2)));
        builder.Services.AddTriwayPayApi();
        await using var app = builder.Build();
        app.MapTriwayPayApi();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/payments");
        request.Headers.Authorization = new("Bearer", Guid.NewGuid().ToString("N"));
        request.Headers.Add("Idempotency-Key", "abc");
        request.Content = JsonContent.Create(new CreatePaymentRequest(150, "BRL", "pix", null));

        using var response = await http.SendAsync(request);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(isAuthenticated, journal.IsAttempted);
        Assert.Equal(isAuthenticated ? 1 : 0, metrics.Total("triway.payment.spill"));
        Assert.Equal(isAuthenticated && isAvailable ? 1 : 0, metrics.Total("triway.payment.accepted", "mode=journal"));
        Assert.Equal(0, metrics.Total("triway.payment.accepted", "mode=db"));
        Assert.Equal(isAuthenticated && isAvailable ? 1 : 0, metrics.Total("triway.journal.append", "result=success"));
        Assert.Equal(isAuthenticated && !isAvailable ? 1 : 0, metrics.Total("triway.journal.append", "result=failure"));
        Assert.Equal(isAuthenticated && !isAvailable ? 1 : 0, metrics.Total("triway.payment.transient_rejected"));
        if (status == HttpStatusCode.Accepted)
        {
            var id = PaymentIdentity.For(auth.TenantId, "payments.create", "abc");
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(id, body.GetProperty("id").GetGuid());
            Assert.Equal("created", body.GetProperty("state").GetString());
            Assert.Equal($"/v1/payments/{id}", response.Headers.Location?.ToString());
        }
        else
        {
            Assert.Equal(TimeSpan.FromSeconds(1), response.Headers.RetryAfter?.Delta);
            Assert.DoesNotContain("internal-marker", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task QueuedPaymentRejectedByTheDrainIsGoneAndNoLongerAsksToRetry()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ICredentialAuthenticator>(new Authenticator(true));
        builder.Services.AddSingleton<IPaymentReader>(new EmptyReader());
        builder.Services.AddSingleton(new PendingPaymentHint(2));
        builder.Services.AddSingleton<IIngestRejectionStore>(new AlwaysRejected());
        builder.Services.AddTriwayPayApi();
        await using var app = builder.Build();
        app.MapTriwayPayApi();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/payments/{Guid.NewGuid()}");
        request.Headers.Authorization = new("Bearer", Guid.NewGuid().ToString("N"));

        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Null(response.Headers.RetryAfter);
    }

    private sealed class AlwaysRejected : IIngestRejectionStore
    {
        public Task RecordAsync(TenantId tenantId, Guid paymentId, string reason, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> ContainsAsync(TenantId tenantId, Guid paymentId, CancellationToken ct) => Task.FromResult(true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnknownPaymentAsksToRetryOnlyWhenIngestIsQueued(bool isQueued)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ICredentialAuthenticator>(new Authenticator(true));
        builder.Services.AddSingleton<IPaymentReader>(new EmptyReader());
        if (isQueued)
            builder.Services.AddSingleton(new PendingPaymentHint(2));
        builder.Services.AddTriwayPayApi();
        await using var app = builder.Build();
        app.MapTriwayPayApi();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/payments/{Guid.NewGuid()}");
        request.Headers.Authorization = new("Bearer", Guid.NewGuid().ToString("N"));

        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(isQueued ? TimeSpan.FromSeconds(2) : null, response.Headers.RetryAfter?.Delta);
    }

    private sealed class EmptyReader : IPaymentReader
    {
        public Task<Triway.Pay.Modules.Payments.Domain.PaymentOrder?> FindAsync(TenantId tenantId, Guid paymentId,
            CancellationToken cancellationToken = default) => Task.FromResult<Triway.Pay.Modules.Payments.Domain.PaymentOrder?>(null);

        public Task<PaymentDetail?> FindDetailAsync(TenantId tenantId, Guid paymentId, CancellationToken ct) =>
            Task.FromResult<PaymentDetail?>(null);
    }

    private sealed class Authenticator(bool isAuthenticated) : ICredentialAuthenticator
    {
        public TenantId TenantId { get; } = new(Guid.NewGuid());

        public Task<AuthenticatedContext?> AuthenticateAsync(string bearerToken, CancellationToken ct)
        {
            if (!isAuthenticated)
                throw new TimeoutException("internal-marker");
            var client = new ApiClient(TenantId, Guid.NewGuid(), "fixture", [Scopes.PaymentsWrite, Scopes.PaymentsRead], null);
            return Task.FromResult<AuthenticatedContext?>(new(Principal.FromAuthenticatedIdentity(TenantId, client.ClientId),
                client, new Tenant(TenantId, TenantStatus.Active)));
        }
    }

    private sealed class OfflineCreator : IPaymentCreator
    {
        public Task<CreatePaymentResult> CreateAsync(TenantId tenantId, string operation, string idempotencyKey,
            CreatePaymentRequest request, CancellationToken ct) => throw new TimeoutException();
    }

    private sealed class Journal(bool isAvailable) : IPaymentIngestJournal
    {
        public bool IsAttempted { get; private set; }

        public Task AppendAsync(PaymentIngestRecord record, CancellationToken ct)
        {
            IsAttempted = true;
            return isAvailable ? Task.CompletedTask : throw new InvalidOperationException("internal-marker");
        }

        public Task<IReadOnlyList<IPaymentIngestEntry>> FetchAsync(int maxCount, TimeSpan maxWait, CancellationToken ct)
            => throw new NotSupportedException();
    }
}
