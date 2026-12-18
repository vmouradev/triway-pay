using System.Net;
using System.Net.Http.Json;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.HttpPsp;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Connect.ContractTests;

public sealed class HttpPspTests
{
    private static readonly Dictionary<string, ProviderStatus> Map = new()
    {
        ["done"] = ProviderStatus.Captured,
        ["held"] = ProviderStatus.Authorized,
        ["waiting"] = ProviderStatus.Pending,
        ["denied"] = ProviderStatus.Declined,
        ["uncertain"] = ProviderStatus.Unknown,
        ["late"] = ProviderStatus.Expired,
        ["void"] = ProviderStatus.Cancelled
    };

    private static readonly OperationKey Key = new("key");
    private static readonly Money Amount = Money.Create(105, "BRL");
    private static HttpPspSettings Settings(string url = "http://127.0.0.1:8081") =>
        new(url, Guid.NewGuid().ToString("N"), 1, Map);

    [Theory]
    [InlineData("169.254.169.254")]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1", "8.8.8.8")]
    [InlineData("fd00::1")]
    public async Task Public_name_resolving_to_an_internal_address_is_refused_without_connecting(params string[] resolved)
    {
        var lookups = 0;
        using var provider = new HttpPspPaymentProvider(Settings("https://psp.example/api"), null,
            (_, _) => { lookups++; return Task.FromResult(resolved.Select(IPAddress.Parse).ToArray()); });

        var result = await provider.Create(Key, Amount);

        Assert.Equal(ProviderStatus.Unknown, result.Status);
        Assert.Equal(1, lookups);
    }

    [Fact]
    public async Task Loopback_mode_connects_to_the_approved_address()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepted = listener.AcceptTcpClientAsync();

        await using var stream = await PspDestination.ConnectAsync("localhost", port, true,
            (_, _) => Task.FromResult(new[] { IPAddress.Loopback }), default);

        using var peer = await accepted.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(peer.Connected);
    }

    [Fact]
    public async Task Approval_requires_every_address_to_be_public_and_loopback_mode_only_loopback()
    {
        Task<IPAddress[]> Resolve(string host, CancellationToken token) =>
            Task.FromResult(new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Parse("1.1.1.1") });
        Task<IPAddress[]> Mixed(string host, CancellationToken token) =>
            Task.FromResult(new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Parse("10.0.0.1") });

        Assert.Equal(2, (await PspDestination.ApprovedAsync("psp.example", false, Resolve, default)).Length);
        await Assert.ThrowsAsync<HttpRequestException>(() => PspDestination.ApprovedAsync("psp.example", false, Mixed, default));
        await Assert.ThrowsAsync<HttpRequestException>(() => PspDestination.ApprovedAsync("psp.example", true, Resolve, default));
        Assert.Single(await PspDestination.ApprovedAsync("localhost", true,
            (_, _) => Task.FromResult(new[] { IPAddress.Loopback }), default));
    }

    [Fact]
    public void Status_map_that_only_yields_unknown_fails_closed() =>
        Assert.Throws<ArgumentException>(() => new HttpPspSettings("https://psp.example/", Guid.NewGuid().ToString("N"), 1,
            new Dictionary<string, ProviderStatus> { ["ok"] = ProviderStatus.Unknown }));

    [Theory]
    [InlineData("https://sandbox.psp.example/api")]
    [InlineData("https://8.8.8.8/")]
    [InlineData("http://127.0.0.1:8081")]
    public void Public_and_loopback_addresses_are_accepted(string url) => Assert.NotNull(Settings(url));

    [Theory]
    [InlineData("http://psp.invalid")]
    [InlineData("http://localhost.other.invalid/")]
    [InlineData("https://user@psp.invalid/")]
    [InlineData("https://psp.invalid/?q=1")]
    [InlineData("https://psp.invalid/#frag")]
    [InlineData("ftp://localhost")]
    [InlineData("https://169.254.169.254/")]
    [InlineData("https://10.0.0.5/internal/")]
    [InlineData("https://172.16.0.1/")]
    [InlineData("https://192.168.1.1/")]
    [InlineData("https://100.64.0.1/")]
    [InlineData("https://[fe80::1]/")]
    [InlineData("https://[fd00::1]/")]
    [InlineData("https://[::ffff:10.0.0.1]/")]
    [InlineData("https://intranet/")]
    [InlineData("relative")]
    public void Invalid_address_fails_closed(string url) =>
        Assert.Throws<ArgumentException>(() => Settings(url));

    [Theory]
    [InlineData("done", ProviderStatus.Captured)]
    [InlineData("held", ProviderStatus.Authorized)]
    [InlineData("waiting", ProviderStatus.Pending)]
    [InlineData("denied", ProviderStatus.Declined)]
    [InlineData("uncertain", ProviderStatus.Unknown)]
    [InlineData("late", ProviderStatus.Expired)]
    [InlineData("void", ProviderStatus.Cancelled)]
    [InlineData("not-mapped", ProviderStatus.Unknown)]
    public async Task Only_configured_statuses_are_interpreted(string status, ProviderStatus expected)
    {
        using var provider = new HttpPspPaymentProvider(Settings(), new Stub(_ => Reply(200, status)));
        Assert.Equal(expected, (await provider.Query(Key)).Status);
    }

    [Theory]
    [InlineData(422, "denied", true, ProviderStatus.Declined)]
    [InlineData(422, "denied", false, ProviderStatus.Unknown)]
    [InlineData(422, "done", true, ProviderStatus.Unknown)]
    [InlineData(401, "denied", true, ProviderStatus.Unknown)]
    [InlineData(404, "denied", true, ProviderStatus.Unknown)]
    [InlineData(408, "denied", true, ProviderStatus.Unknown)]
    [InlineData(429, "denied", true, ProviderStatus.Unknown)]
    [InlineData(500, "done", true, ProviderStatus.Unknown)]
    [InlineData(504, "denied", true, ProviderStatus.Unknown)]
    [InlineData(302, "done", true, ProviderStatus.Unknown)]
    public async Task Only_confirmed_business_rejection_is_definitive(int code, string status, bool IsFinal,
        ProviderStatus expected)
    {
        using var provider = new HttpPspPaymentProvider(Settings(),
            new Stub(i => i == 1 ? Absent() : Reply(code, status, IsFinal)));
        Assert.Equal(expected, (await provider.Create(Key, Amount)).Status);
    }

    [Fact]
    public async Task Non_final_decline_does_not_close_a_payment()
    {
        using var provider = new HttpPspPaymentProvider(Settings(), new Stub(_ => Reply(200, "denied", false)));
        Assert.Equal(ProviderStatus.Unknown, (await provider.Query(Key)).Status);
    }

    [Fact]
    public async Task Absence_must_be_confirmed_for_the_same_key()
    {
        var stub = new Stub(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = JsonContent.Create(new { externalReference = "other", isAbsent = true })
        });
        using var provider = new HttpPspPaymentProvider(Settings(), stub);
        Assert.Equal(ProviderStatus.Unknown, (await provider.Create(Key, Amount)).Status);
        Assert.Equal(["GET"], stub.Methods);
    }

    [Fact]
    public async Task Duplicate_is_looked_up_by_key()
    {
        var stub = new Stub(i => i switch
        {
            1 => Absent(),
            2 => Reply(409, "denied"),
            _ => Reply(200, "done")
        });
        using var provider = new HttpPspPaymentProvider(Settings(), stub);
        Assert.Equal(ProviderStatus.Captured, (await provider.Create(Key, Amount)).Status);
        Assert.Equal(["GET", "POST", "GET"], stub.Methods);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(503)]
    [InlineData(200)]
    public async Task Inconclusive_recovery_lookup_cannot_trigger_a_post(int code)
    {
        var stub = new Stub(_ => new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent("{") });
        using var provider = new HttpPspPaymentProvider(Settings(), stub);
        Assert.Equal(ProviderStatus.Unknown, (await provider.Query(Key)).Status);
        Assert.Equal(ProviderStatus.Unknown, (await provider.Create(Key, Amount)).Status);
        Assert.Equal(ProviderStatus.Unknown, (await provider.Refund(Key, new("id"), Amount)).Status);
        Assert.Equal(["GET", "GET", "GET"], stub.Methods);
    }

    [Fact]
    public async Task Unrelated_reply_does_not_confirm_an_operation()
    {
        using var provider = new HttpPspPaymentProvider(Settings(),
            new Stub(i => i == 1 ? Absent() : Reply(200, "done", externalReference: "other")));
        Assert.Equal(ProviderStatus.Unknown, (await provider.Create(Key, Amount)).Status);
        Assert.Equal(ProviderStatus.Unknown, (await provider.Query(Key)).Status);
        Assert.Equal(ProviderStatus.Unknown, (await provider.Query(new ProviderReference("other"))).Status);
    }

    [Fact]
    public async Task Timeout_is_unknown_and_caller_cancellation_propagates()
    {
        using var provider = new HttpPspPaymentProvider(Settings(), new SlowServer());
        Assert.Equal(ProviderStatus.Unknown, (await provider.Create(Key, Amount)).Status);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.Query(Key, cancellation.Token));
    }

    private static HttpResponseMessage Absent() => new(HttpStatusCode.NotFound)
    {
        Content = JsonContent.Create(new { externalReference = "key", isAbsent = true })
    };

    private static HttpResponseMessage Reply(int code, string status, bool isFinal = true, string externalReference = "key") =>
        new((HttpStatusCode)code)
        {
            Content = JsonContent.Create(new
            {
                id = "id", status, externalReference, amountMinor = 105, currency = "BRL", captureId = (string?)null, isFinal
            })
        };

    private sealed class Stub(Func<int, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<string> Methods { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Methods.Add(request.Method.Method);
            return Task.FromResult(reply(Methods.Count));
        }
    }

    private sealed class SlowServer : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get && !IsSubmitted)
                return Absent();
            IsSubmitted = true;
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return Reply(200, "done");
        }

        private bool IsSubmitted { get; set; }
    }
}
