using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Api.Tests;

public sealed class ReconciliationExportHttpTests
{
    private const string Path = "/v1/reconciliation/cases/export";
    private const string Key = "Reconciliation:Export:MaxConcurrent";
    private readonly TenantId tenant = new(Guid.NewGuid());
    private readonly TenantId second = new(Guid.NewGuid());

    private WebApplication CreateApp(Store store, string? limit = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ICredentialAuthenticator>(new Credentials(tenant, second));
        builder.Services.AddSingleton<IReconciliationStore>(store);
        builder.Services.AddSingleton<ListReviewCases>();
        builder.Services.AddSingleton<ExportReviewCases>();
        builder.Services.AddTriwayPayApi();
        if (limit != null)
            builder.Configuration[Key] = limit;
        return builder.Build().MapTriwayPayApi();
    }

    [Fact]
    public async Task TruncationHeaderAndContentsFollowAuthenticatedTenant()
    {
        var other = Guid.NewGuid();
        await using var app = CreateApp(new Store(tenant.Value));
        await app.StartAsync();

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "reader");
        http.DefaultRequestHeaders.Add("X-Tenant-Id", other.ToString());
        using var response = await http.GetAsync($"/v1/reconciliation/cases/export?tenantId={other}");
        response.EnsureSuccessStatusCode();
        Assert.Equal("true", Assert.Single(response.Headers.GetValues("X-Export-Truncated")));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("reconciliation-cases.csv", response.Content.Headers.ContentDisposition?.FileName);
        Assert.Equal("text/csv; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        var csv = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("foreign", csv);
        Assert.Equal(10002, csv.Split("\r\n").Length);
        Assert.Contains("\"'=1+1\"", csv);
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData("1", 1)]
    [InlineData("20", 20)]
    public async Task PartitionUsesOnlyAuthenticatedTenantAndNeverQueues(string? limit, int permits)
    {
        var configuration = new ConfigurationManager();
        if (limit != null)
            configuration[Key] = limit;
        var policy = new ReconciliationExportPolicy(configuration);
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Tenant-Id"] = second.Value.ToString();
        context.Request.QueryString = new QueryString($"?tenantId={second.Value}");
        var credentials = new Credentials(tenant, second);
        context.Features.Set(await credentials.AuthenticateAsync("reader", default));
        var partition = policy.GetPartition(context);
        Assert.Equal(tenant.Value, partition.PartitionKey);
        using var limiter = partition.Factory(partition.PartitionKey);
        using var all = limiter.AttemptAcquire(permits);
        Assert.True(all.IsAcquired);
        var pending = limiter.AcquireAsync();
        Assert.True(pending.IsCompletedSuccessfully);
        using var denied = await pending;
        Assert.False(denied.IsAcquired);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("21")]
    [InlineData("1.5")]
    [InlineData("")]
    [InlineData("+5")]
    [InlineData(" 5 ")]
    [InlineData("-1")]
    [InlineData("abc")]
    public async Task InvalidLimitFailsAtStartup(string value)
    {
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(async () =>
        {
            await using var app = CreateApp(new Store(tenant.Value), value);
            await app.StartAsync();
        });
        Assert.Contains(Key, error.Message);
        Assert.Contains("1", error.Message);
        Assert.Contains("20", error.Message);
    }

    [Fact]
    public async Task OnlyAuthorizedExportsShareTheAuthenticatedTenantLimit()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var store = new Store(tenant.Value, async (id, ct) =>
        {
            if (id != tenant.Value)
                return;
            var count = Interlocked.Increment(ref calls);
            if (count <= 2)
            {
                if (count == 2)
                    entered.SetResult();
                await release.Task.WaitAsync(ct);
            }
        });
        await using var app = CreateApp(store);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(10) };
        async Task<HttpResponseMessage> Export(string? token, string query = "")
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Path + query);
            if (token != null)
                request.Headers.Authorization = new("Bearer", token);
            if (query.Length > 0)
                request.Headers.Add("X-Tenant-Id", second.Value.ToString());
            return await http.SendAsync(request);
        }

        var first = Export("reader");
        var next = Export("reader");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var anonymous = await Export(null);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            using var forbidden = await Export("writer");
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            using var rejected = await Export("reader", $"?tenantId={second.Value}");
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(1), rejected.Headers.RetryAfter?.Delta);
            Assert.True(rejected.Headers.CacheControl?.NoStore);
            Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
            var body = await rejected.Content.ReadAsStringAsync();
            Assert.DoesNotContain(tenant.Value.ToString(), body);
            using var problem = JsonDocument.Parse(body);
            Assert.Equal("ExportConcurrencyLimit", problem.RootElement.GetProperty("code").GetString());
            Assert.Equal(429, problem.RootElement.GetProperty("status").GetInt32());
            Assert.Equal(2, calls);
            using var independent = await Export("other");
            independent.EnsureSuccessStatusCode();
        }
        finally
        {
            release.TrySetResult();
        }
        using var one = await first;
        using var two = await next;
        one.EnsureSuccessStatusCode();
        two.EnsureSuccessStatusCode();
        using var retry = await Export("reader");
        retry.EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AbortedOrFailedExportReleasesSinglePermit(bool cancel)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var store = new Store(tenant.Value, async (_, ct) =>
        {
            if (Interlocked.Increment(ref calls) != 1)
                return;
            entered.SetResult();
            if (cancel)
                await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        });
        await using var app = CreateApp(store, "1");
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "reader");
        using var abort = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pending = http.GetAsync(Path, abort.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (cancel)
        {
            using var blocked = await http.GetAsync(Path);
            Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
            abort.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        else
        {
            using var failed = await pending;
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }

        // Kestrel may observe the disconnect after the client sees cancellation.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            using var retry = await http.GetAsync(Path, timeout.Token);
            if (retry.StatusCode != HttpStatusCode.TooManyRequests)
            {
                retry.EnsureSuccessStatusCode();
                break;
            }
            await Task.Delay(20, timeout.Token);
        }
    }

    private sealed class Credentials(TenantId owner, TenantId second) : ICredentialAuthenticator
    {
        public Task<AuthenticatedContext?> AuthenticateAsync(string bearerToken, CancellationToken ct)
        {
            var tenant = bearerToken == "other" ? second : owner;
            var scope = bearerToken == "writer" ? Scopes.ReconciliationWrite : Scopes.ReconciliationRead;
            var client = new ApiClient(tenant, Guid.NewGuid(), "fixture-reference", [scope], null);
            return Task.FromResult<AuthenticatedContext?>(new(Principal.FromAuthenticatedIdentity(tenant, client.ClientId),
                client, new Tenant(tenant, TenantStatus.Active)));
        }
    }

    private sealed class Store(Guid owner, Func<Guid, CancellationToken, Task>? onList = null) : IReconciliationStore
    {
        public async Task<List<CaseSummary>> ListAsync(Guid tenant, string? state, Guid? after, int take, CancellationToken ct)
        {
            if (onList != null)
            {
                await onList(tenant, ct);
                return [];
            }
            return Enumerable.Range(0, take).Select(_ => new CaseSummary(Guid.NewGuid(), "hash",
                tenant == owner ? "=1+1" : "foreign", "kind", "InReview", null, null, null)).ToList();
        }

        public Task<ImportReceipt?> FindImportAsync(Guid tenant, string fingerprint, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<ImportReceipt> ImportAsync(Statement statement, Guid actor, ReviewCase[] reviews, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<ReviewInput?> FindAsync(Guid tenant, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<ResolveOutcome> ResolveAsync(Guid tenant, Guid id, Guid actor, ReviewCase resolved, AdjustmentLimit limit, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
