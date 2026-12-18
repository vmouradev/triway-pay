using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Triway.Pay.Host;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class HostOverloadRecoveryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task ApiServesAuthenticatedReadsAgainAfterAStormOfAbortedRequests()
    {
        var tenant = new TenantId(Guid.NewGuid());
        string connection;
        await using (var db = new PaymentsDbContext(postgres.Options))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')
                """);
            connection = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()!)
                { MaxPoolSize = 3, MinPoolSize = 3, Timeout = 2, MaxAutoPrepare = 64, NoResetOnClose = true }.ConnectionString;
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration["ConnectionStrings:Payments"] = connection;
        builder.Configuration["Psp:Mode"] = "Fake";
        builder.Configuration["Psp:Provider"] = "LocalPsp";
        builder.Configuration["Psp:LocalPsp:BaseUrl"] = "http://localhost:5081";
        builder.Configuration["Psp:LocalPsp:Token"] = Guid.NewGuid().ToString("N");
        builder.Configuration["App:LocalDev"] = "true";
        builder.Configuration["Role"] = "api";
        builder.Configuration["RateLimiting:Authenticated:PermitPerMinute"] = "100000";
        builder.Configuration["Lab:AuditKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Lab:WebhookKek"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Lab:WebhookKekId"] = Guid.NewGuid().ToString("N");
        await using var app = HostComposition.Build(builder);
        await app.StartAsync();

        var issued = await app.Services.GetRequiredService<ApiClientIssuer>()
            .IssueAsync(tenant, [Scopes.PaymentsRead, Scopes.PaymentsWrite]);
        var token = issued.TakeToken();
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 600 })
            { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(60) };

        Task<HttpStatusCode?> Get(string path, CancellationToken ct) => Send(http, token, path, ct);

        var holders = Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var held = new NpgsqlConnection(connection);
            await held.OpenAsync();
            await using var sleep = new NpgsqlCommand("SELECT pg_sleep(6)", held);
            await sleep.ExecuteNonQueryAsync();
        }).ToArray();
        await Task.Delay(300);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 1500).Select(async i =>
        {
            await Task.Yield();
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(2 + i % 60 * 5));
            return await Get(i % 3 == 0 ? "/v1/payments?limit=5" : $"/v1/payments/{Guid.NewGuid()}", cancel.Token);
        }));
        await Task.WhenAll(holders);
        Assert.Contains(outcomes, outcome => outcome != HttpStatusCode.OK && outcome != HttpStatusCode.NotFound);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        HttpStatusCode? last = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            last = await Get("/v1/payments?limit=1", cancel.Token);
            if (last == HttpStatusCode.OK)
                break;
            await Task.Delay(250);
        }

        Assert.Equal(HttpStatusCode.OK, last);
    }

    private static async Task<HttpStatusCode?> Send(HttpClient http, string token, string path, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return response.StatusCode;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
