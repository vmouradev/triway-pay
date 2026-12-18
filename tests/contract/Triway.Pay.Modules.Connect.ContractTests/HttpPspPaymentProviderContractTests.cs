using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.HttpPsp;

namespace Triway.Pay.Modules.Connect.ContractTests;

public sealed class HttpPspPaymentProviderContractTests : IPaymentProviderContract, IDisposable
{
    private readonly Server server = new();
    private readonly HttpPspPaymentProvider provider;

    public HttpPspPaymentProviderContractTests()
    {
        var settings = new HttpPspSettings("https://sandbox.invalid/api/", server.Token, 5,
            new Dictionary<string, ProviderStatus> { ["paid"] = ProviderStatus.Captured, ["denied"] = ProviderStatus.Declined });
        provider = new HttpPspPaymentProvider(settings, server);
    }

    public void Dispose() => provider.Dispose();

    protected override Scenario CreateScenario() =>
        new(provider, () => server.AppliedEffects, CreateWithTransportFailure);

    private Task<ProviderResult> CreateWithTransportFailure(OperationKey key)
    {
        server.IsOfflineOnSubmit = true;
        return provider.Create(key, Brl(105));
    }

    [Fact]
    public async Task Lost_reply_is_resolved_without_a_second_post()
    {
        var key = new OperationKey("lost");
        server.IsOfflineOnSubmit = true;
        Assert.Equal(ProviderStatus.Unknown, (await provider.Create(key, Brl(105))).Status);
        Assert.Equal(ProviderStatus.Captured, (await provider.Create(key, Brl(105))).Status);
        Assert.Equal(1, server.Posts);
        Assert.Equal(1, server.AppliedEffects);
    }

    private sealed class Server : HttpMessageHandler
    {
        private sealed record Entry(string Id, string Status, string ExternalReference, long AmountMinor,
            string Currency, string? CaptureId, bool IsFinal);

        private readonly Dictionary<string, Entry> entries = [];
        public string Token { get; } = Guid.NewGuid().ToString("N");
        public bool IsOfflineOnSubmit { get; set; }
        public int Posts { get; private set; }
        public int AppliedEffects => entries.Values.Count(entry => entry.Status == "paid");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.True(request.Headers.Authorization?.Scheme == "Bearer" && request.Headers.Authorization.Parameter == Token);
            var uri = request.RequestUri!;
            const string path = "/api/v1/payments";
            if (request.Method == HttpMethod.Get)
            {
                if (uri.AbsolutePath == path)
                {
                    Assert.StartsWith("?externalReference=", uri.Query);
                    var key = uri.Query.Split('=')[1];
                    return entries.TryGetValue(key, out var found)
                        ? Reply(found) : Reply(new { externalReference = key, isAbsent = true }, HttpStatusCode.NotFound);
                }
                return Reply(Assert.Single(entries.Values, item => uri.AbsolutePath == $"{path}/{item.Id}"));
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            Posts++;
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var external = body.GetProperty("externalReference").GetString()!;
            Assert.Equal(external, Assert.Single(request.Headers.GetValues("Idempotency-Key")));
            var amount = body.GetProperty("amountMinor").GetInt64();
            Assert.Equal("BRL", body.GetProperty("currency").GetString());
            string? captureId = null;
            var status = "paid";
            if (uri.AbsolutePath != path)
            {
                var capture = Assert.Single(entries.Values, item => uri.AbsolutePath == $"{path}/{item.Id}/refunds");
                captureId = capture.Id;
                if (amount > capture.AmountMinor - entries.Values
                    .Where(item => item.CaptureId == captureId && item.Status == "paid").Sum(item => item.AmountMinor))
                    status = "denied";
            }
            var operation = new Entry(Guid.NewGuid().ToString("N"), status, external, amount, "BRL", captureId, true);
            entries.Add(external, operation);
            if (IsOfflineOnSubmit)
                throw new HttpRequestException();
            return Reply(operation);
        }

        private static HttpResponseMessage Reply(object body, HttpStatusCode code = HttpStatusCode.OK) =>
            new(code) { Content = JsonContent.Create(body) };
    }
}
