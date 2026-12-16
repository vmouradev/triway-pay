using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triway.Pay.Host;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.EndToEnd.Tests;

[Collection("Host environment")]
public sealed class LocalWebhookHostTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Only_verified_update_queries_original_account_and_captures_once()
    {
        var queries = 0;
        var account = "";
        var reference = "";
        var id = Guid.NewGuid().ToString("N");
        await using var psp = WebApplication.CreateSlimBuilder().Build();
        psp.Urls.Add("http://127.0.0.1:0");
        IResult Reply(string status) => Results.Ok(new { id, status, externalReference = reference,
            amountMinor = 102, currency = "BRL", captureId = (string?)null });
        psp.MapPost("/v1/payments", (HttpRequest request) =>
        {
            account = request.Headers["X-Local-Account"].ToString();
            reference = request.Headers["Idempotency-Key"].ToString();
            return Reply("pending");
        });
        var querying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        psp.MapGet("/v1/payments", async (HttpRequest request) =>
        {
            Interlocked.Increment(ref queries);
            querying.TrySetResult();
            await resume.Task.WaitAsync(request.HttpContext.RequestAborted);
            return request.Headers["X-Local-Account"] == account && request.Query["externalReference"] == reference
                ? Reply("captured") : Results.NotFound();
        });
        await psp.StartAsync();

        await using var db = new PaymentsDbContext(fixture.Options);
        var tenant = new TenantId(Guid.NewGuid());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')
            """);
        var secret = Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["ConnectionStrings:Payments"] = db.Database.GetConnectionString();
        builder.Configuration["Psp:Mode"] = "Fake";
        builder.Configuration["Psp:Provider"] = "LocalPsp";
        builder.Configuration["Psp:LocalPsp:BaseUrl"] = psp.Urls.Single();
        builder.Configuration["Psp:LocalPsp:Token"] = Guid.NewGuid().ToString("N");
        builder.Configuration["Webhook:Secret"] = secret;
        builder.Configuration["App:LocalDev"] = "true";
        await using var host = HostComposition.Build(builder);
        await host.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new(host.Urls.Single()) };
        var created = await host.Services.GetRequiredService<IPaymentCreator>().CreateAsync(tenant, "payments.create",
            "test-key", new(102, "BRL", "pix", null));
        var payment = created.PaymentId!.Value;
        await host.Services.GetRequiredService<PaymentAttemptProcessor>().ProcessAsync(tenant, payment);
        async Task<PaymentState> State() => (await host.Services.GetRequiredService<IPaymentAttemptStore>()
            .LoadAsync(tenant, payment, default))!.Payment.State;
        Assert.Equal(PaymentState.Pending, await State());
        var eventId = Guid.NewGuid();
        string Event(string accountId) => JsonSerializer.Serialize(new { eventId, type = "payment.updated",
            accountId, externalReference = reference });
        async Task<HttpStatusCode> Send(string body, bool valid = true, int age = 0, bool chunked = false)
        {
            var t = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - age;
            var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(valid ? secret : ""), Encoding.UTF8.GetBytes($"{t}.{body}"));
            using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/psp/webhooks/localpsp")
                { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (chunked)
                request.Headers.TransferEncodingChunked = true;
            request.Headers.Add("X-Local-Signature", $"t={t},v1={Convert.ToHexString(hash)}");
            using var result = await client.SendAsync(request);
            return result.StatusCode;
        }

        var body = Event(account);
        Assert.Equal(HttpStatusCode.Unauthorized, await Send(body, false));
        Assert.Equal(HttpStatusCode.Unauthorized, await Send(body, age: 301));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Send(body.PadRight(4097), chunked: true));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(body[..^1] + ",\"status\":\"captured\"}"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Send(new string('x', 4097)));
        Assert.Equal(HttpStatusCode.NoContent, await Send(Event(Guid.NewGuid().ToString("N"))));
        Assert.Equal(0, queries);
        Assert.Equal(PaymentState.Pending, await State());
        var first = Send(body.PadRight(4096), chunked: true);
        try
        {
            await querying.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HttpStatusCode.NoContent, await Send(body).WaitAsync(TimeSpan.FromSeconds(4)));
            Assert.Equal(1, Volatile.Read(ref queries));
        }
        finally
        {
            resume.TrySetResult();
        }
        Assert.Equal(HttpStatusCode.NoContent, await first);
        Assert.Equal(PaymentState.Captured, await State());
        Assert.Equal(HttpStatusCode.NoContent, await Send(body));
        Assert.Equal(1, queries);
    }
}
