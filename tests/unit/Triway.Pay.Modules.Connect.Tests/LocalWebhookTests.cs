using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Triway.Pay.LocalPsp;
using Triway.Pay.Modules.Connect.LocalPsp;

namespace Triway.Pay.Modules.Connect.Tests;

public sealed class LocalWebhookTests
{
    private readonly string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private string Sign(long time, string body) => Sign(time.ToString(), body);

    private string Sign(string time, string body) =>
        $"t={time},v1=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes($"{time}.{body}")));

    [Fact]
    public void Signature_binds_exact_bytes_timestamp_and_full_digest()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var verifier = new LocalWebhookVerifier(secret);
        var header = Sign(now, "{}");
        Assert.True(verifier.Verify(header, "{}"u8, now + 300));
        Assert.False(verifier.Verify(header, "{ }"u8, now));
        Assert.False(verifier.Verify(header, "{}"u8, now + 301));
        Assert.False(verifier.Verify(header, "{}"u8, now - 301));
        foreach (var invalid in new[] { "", header + ",v1=00", header[..^1], header + "0",
                     header[..^1] + (header[^1] == '0' ? "1" : "0"), header.Replace("v1=", "v2=") })
            Assert.False(verifier.Verify(invalid, "{}"u8, now));
        var large = new string('x', 4097);
        Assert.False(verifier.Verify(Sign(now, large), Encoding.UTF8.GetBytes(large), now));
    }

    [Fact]
    public void Timestamp_and_digest_use_the_exact_signed_text()
    {
        var verifier = new LocalWebhookVerifier(secret);
        foreach (var time in new[] { "-1", "+1", " 1", "1 ", "18446744073709551616" })
            Assert.False(verifier.Verify(Sign(time, "{}"), "{}"u8, 1));
        var header = Sign("0001", "{}");
        Assert.True(verifier.Verify(header, "{}"u8, 1));
        Assert.False(verifier.Verify(header.Replace("0001,", "1,"), "{}"u8, 1));
        Assert.False(verifier.Verify(header + "," + header, "{}"u8, 1));
        Assert.False(verifier.Verify(header + header[header.IndexOf(',')..], "{}"u8, 1));
        Assert.True(verifier.Verify(Sign(700, "{}"), "{}"u8, 1000));
        Assert.False(verifier.Verify(Sign(699, "{}"), "{}"u8, 1000));
    }

    [Fact]
    public void Short_secret_is_rejected_without_disclosure()
    {
        var value = secret[..31];
        var error = Assert.Throws<ArgumentException>(() => new LocalWebhookVerifier(value));
        Assert.Contains("32", error.Message);
        Assert.DoesNotContain(value, error.Message);
    }

    [Fact]
    public void Sender_rejects_short_secret_without_disclosure()
    {
        var value = secret[..31];
        var error = Assert.Throws<InvalidOperationException>(() => Simulator.Build(["--environment", "Development",
            "--Webhook:Url", "http://localhost/hook", "--Webhook:Secret", value]));
        Assert.Contains("32", error.Message);
        Assert.DoesNotContain(value, error.Message);
    }

    [Fact]
    public async Task Queue_drops_oldest_and_continues_after_unexpected_delivery_error()
    {
        var transport = new FaultingTransport();
        using var sender = new WebhookSender("http://localhost/hook", secret[..32], false, transport);
        var account = Guid.NewGuid();
        for (var i = 0; i <= 1000; i++)
            sender.Notify(account, i.ToString());
        await sender.StartAsync(default);
        await Task.WhenAny(sender.ExecuteTask!, transport.Done.Task).WaitAsync(TimeSpan.FromSeconds(5));
        await sender.StopAsync(default);
        Assert.Equal(Enumerable.Range(1, 1000).Select(i => i.ToString()), transport.Received);
    }

    private sealed class FaultingTransport : HttpMessageHandler
    {
        public List<string> Received { get; } = [];
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var reference = body.GetProperty("externalReference").GetString()!;
            Received.Add(reference);
            if (reference == "1")
                throw new InvalidOperationException();
            if (reference == "1000")
                Done.SetResult();
            return new(HttpStatusCode.NoContent);
        }
    }

    [Theory]
    [InlineData("http://localhost.evil.test/hook")]
    [InlineData("http://127.0.0.1@evil.test/hook")]
    [InlineData("https://localhost/hook")]
    public void Rejects_unsafe_destination(string url)
    {
        Assert.Throws<InvalidOperationException>(() => Simulator.Build(["--environment", "Development",
            "--Webhook:Url", url, "--Webhook:Secret", secret]));
    }

    [Theory]
    [InlineData(102)]
    [InlineData(103)]
    [InlineData(104)]
    public async Task Retries_and_duplicates_same_signed_event(int amount)
    {
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliveries = new List<(string Body, string Header)>();
        await using var receiver = WebApplication.CreateSlimBuilder().Build();
        receiver.MapPost("/hook", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            deliveries.Add((await reader.ReadToEndAsync(), request.Headers["X-Local-Signature"].ToString()));
            if (deliveries.Count == 4)
                received.TrySetResult();
            return Results.StatusCode(deliveries.Count < 3 ? 503 : 204);
        });
        receiver.Urls.Add("http://127.0.0.1:0");
        await receiver.StartAsync();
        var token = Guid.NewGuid().ToString("N");
        await using var simulator = Simulator.Build(["--environment", "Development", "--urls", "http://127.0.0.1:0",
            "--Psp:LocalPsp:Token", token, "--Webhook:Url", receiver.Urls.Single() + "/hook",
            "--Webhook:Secret", secret, "--Webhook:Duplicate", "true"]);
        await simulator.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            { BaseAddress = new Uri(simulator.Urls.Single()) };
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        var account = Guid.NewGuid().ToString("N");
        client.DefaultRequestHeaders.Add("X-Local-Account", account);
        client.DefaultRequestHeaders.Add("Idempotency-Key", "order");
        using var response = await client.PostAsJsonAsync("/v1/payments",
            new { amountMinor = amount, currency = "BRL", externalReference = "order" });
        if (amount == 102)
        {
            var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
            using var confirm = await client.PostAsync($"/sandbox/payments/{id}/confirm", null);
            confirm.EnsureSuccessStatusCode();
        }
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(deliveries.Select(x => x.Body).Distinct());
        foreach (var (body, header) in deliveries)
            Assert.Equal(Sign(long.Parse(header.Split(',')[0][2..]), body), header);
        using var json = JsonDocument.Parse(deliveries[0].Body);
        Assert.Equal(account, json.RootElement.GetProperty("accountId").GetString());
        Assert.Equal("order", json.RootElement.GetProperty("externalReference").GetString());
        Assert.Equal("payment.updated", json.RootElement.GetProperty("type").GetString());
        Assert.True(Guid.TryParse(json.RootElement.GetProperty("eventId").GetString(), out _));
    }
}
