using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Http;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class HttpWebhookTransportTests : IAsyncLifetime, IDnsResolver, IWebhookKeyring
{
    private const string Host = "hooks.invalid";
    private const string EventId = "evt_1";
    private readonly byte[] _body = "{ \"name\": \"ação\" }\n"u8.ToArray();
    private readonly WebhookKey _key = new("test", RandomNumberGenerator.GetBytes(32));
    private readonly ConcurrentQueue<IPEndPoint> _connections = new();
    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly TaskCompletionSource _aborted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebApplication _server = null!;
    private ValidatedDestination _destination = null!;
    private int _dnsCalls;
    private int _requests;
    private int _status = 200;
    private string? _sni;
    private IHeaderDictionary? _headers;
    private byte[]? _received;
    private string? _method;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0,
            listen => listen.UseHttps(https => https.ServerCertificateSelector = (_, name) =>
            {
                _sni = name;
                return _certificate;
            })));
        _server = builder.Build();
        _server.Run(async context =>
        {
            Interlocked.Increment(ref _requests);
            _method = context.Request.Method;
            _headers = new HeaderDictionary(context.Request.Headers.ToDictionary());
            using var bytes = new MemoryStream();
            await context.Request.Body.CopyToAsync(bytes);
            _received = bytes.ToArray();
            if (_status == 0)
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
            if (_status == -1)
            {
                context.Response.ContentLength = 100_000_000;
                using var registration = context.RequestAborted.Register(() => _aborted.TrySetResult());
                await context.Response.Body.WriteAsync(new byte[4096]);
                await context.Response.Body.FlushAsync();
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
                return;
            }
            if (_status == -2)
            {
                context.Response.Headers["X-Large"] = new string('x', 20 * 1024);
                return;
            }
            context.Response.StatusCode = _status;
            if (_status is 301 or 302)
                context.Response.Headers.Location = "/second";
        });
        await _server.StartAsync();
        _destination = (await new DestinationPolicy(this).Evaluate("https://HOOKS.invalid/event")).Destination!;
    }

    [Theory]
    [InlineData(200, WebhookSendResult.Delivered)]
    [InlineData(204, WebhookSendResult.Delivered)]
    [InlineData(301, WebhookSendResult.PermanentFailure)]
    [InlineData(302, WebhookSendResult.PermanentFailure)]
    [InlineData(400, WebhookSendResult.PermanentFailure)]
    [InlineData(408, WebhookSendResult.RetryableFailure)]
    [InlineData(429, WebhookSendResult.RetryableFailure)]
    [InlineData(500, WebhookSendResult.RetryableFailure)]
    [InlineData(0, WebhookSendResult.RetryableFailure)]
    [InlineData(-1, WebhookSendResult.Delivered)]
    [InlineData(-2, WebhookSendResult.PermanentFailure)]
    public async Task SendsExactlyOneSignedPost(int status, WebhookSendResult expected)
    {
        _status = status;
        using var activity = new Activity("delivery").Start();
        var trust = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            CustomTrustStore = { _certificate },
            RevocationMode = X509RevocationMode.NoCheck
        };
        IWebhookTransport transport = new HttpWebhookTransport(Connect, trust,
            totalTimeout: TimeSpan.FromSeconds(status == 0 ? 2 : 10));
        var signature = new WebhookSigner(this, TimeProvider.System).Sign(EventId, _body);
        Assert.Equal(expected, await transport.SendAsync(_destination, EventId, _body, signature));
        if (status == -1)
            await _aborted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, _dnsCalls);
        Assert.Equal(new IPEndPoint(IPAddress.Parse("8.8.8.8"), 443), Assert.Single(_connections));
        Assert.Equal(1, _requests);
        Assert.Equal(Host, _sni);
        Assert.Equal("POST", _method);
        Assert.Equal(_body, _received);
        Assert.NotNull(_headers);
        Assert.Equal(new[] { "Content-Length", "Content-Type", "Host", "Triway-Event-Id", "Triway-Signature", "User-Agent" },
            _headers.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Host, _headers.Host.ToString());
        Assert.Equal(_body.Length, _headers.ContentLength);
        Assert.Equal("application/json", _headers.ContentType.ToString());
        Assert.Equal("Triway-Pay-Webhooks/1", _headers.UserAgent.ToString());
        var id = Assert.Single(_headers["Triway-Event-Id"]);
        var header = Assert.Single(_headers["Triway-Signature"]);
        Assert.Equal(EventId, id);
        Assert.Equal(signature, header);
        Assert.Equal(WebhookVerificationResult.Valid,
            new WebhookVerifier(this, TimeProvider.System).Verify(id!, _received, header));
    }

    [Fact]
    public async Task RejectsUntrustedCertificateBeforeSending()
    {
        var transport = new HttpWebhookTransport(Connect, null);
        Assert.Equal(WebhookSendResult.RetryableFailure, await transport.SendAsync(_destination, EventId, _body,
            new WebhookSigner(this, TimeProvider.System).Sign(EventId, _body)));
        Assert.Single(_connections);
        Assert.Equal(0, _requests);
    }

    [Fact]
    public async Task BlocksOversizeOrInjectedHeadersAndHidesNetworkDetails()
    {
        var transport = new HttpWebhookTransport((_, _) => throw new IOException("internal.example"), null);
        var signature = new WebhookSigner(this, TimeProvider.System).Sign(EventId, _body);
        Assert.Equal(WebhookSendResult.Blocked,
            await transport.SendAsync(_destination, EventId, new byte[256 * 1024 + 1], signature));
        Assert.Equal(WebhookSendResult.Blocked,
            await transport.SendAsync(_destination, EventId + "\r\nCookie: x", _body, signature));
        Assert.Equal(WebhookSendResult.Blocked,
            await transport.SendAsync(_destination, EventId, _body, signature + "\r\nCookie: x"));
        Assert.Equal(WebhookSendResult.RetryableFailure,
            await transport.SendAsync(_destination, EventId, _body, signature));
    }

    private async ValueTask<Stream> Connect(IPEndPoint endpoint, CancellationToken token)
    {
        _connections.Enqueue(endpoint);
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback, new Uri(_server.Urls.Single()).Port, token);
        return new NetworkStream(socket, ownsSocket: true);
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={Host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(Host);
        request.CertificateExtensions.Add(san.Build());
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddMinutes(-1), now.AddHours(1));
        // Schannel requires a non-ephemeral server key on Windows.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }

    public ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<IPAddress>>([++_dnsCalls == 1 ? IPAddress.Parse("8.8.8.8") : IPAddress.Loopback]);

    WebhookKey IWebhookKeyring.GetCurrentSigningKey() => _key;
    WebhookKey? IWebhookKeyring.FindVerificationKey(string keyId) => keyId == _key.KeyId ? _key : null;

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _certificate.Dispose();
    }
}
