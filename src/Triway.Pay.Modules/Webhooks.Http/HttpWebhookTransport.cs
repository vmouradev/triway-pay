using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Modules.Webhooks.Http;

public sealed class HttpWebhookTransport : IWebhookTransport
{
    private const int MaxBodyBytes = 256 * 1024;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _totalTimeout;
    private readonly Func<IPEndPoint, CancellationToken, ValueTask<Stream>> _connect;
    private readonly X509ChainPolicy? _testTrust;

    public HttpWebhookTransport(TimeSpan? connectTimeout = null, TimeSpan? totalTimeout = null)
        : this(ConnectAsync, null, connectTimeout, totalTimeout) { }

    internal HttpWebhookTransport(Func<IPEndPoint, CancellationToken, ValueTask<Stream>> connect,
        X509ChainPolicy? testTrust, TimeSpan? connectTimeout = null, TimeSpan? totalTimeout = null)
    {
        _connect = connect;
        _testTrust = testTrust;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(3);
        _totalTimeout = totalTimeout ?? TimeSpan.FromSeconds(10);
        ValidateTimeout(_connectTimeout, nameof(connectTimeout));
        ValidateTimeout(_totalTimeout, nameof(totalTimeout));
    }

    private static void ValidateTimeout(TimeSpan timeout, string name)
    {
        // Teto de 60 s: um valor enorme anularia a proteção contra conexões lentas (slowloris).
        if (timeout.TotalMilliseconds is < 1 or > 60_000)
            throw new ArgumentOutOfRangeException(name);
    }

    public async Task<WebhookSendResult> SendAsync(ValidatedDestination destination, string eventId,
        ReadOnlyMemory<byte> body, string signatureHeader, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        cancellationToken.ThrowIfCancellationRequested();
        if (body.Length > MaxBodyBytes || !WebhookVerifier.IsValidHeaderFormat(eventId, signatureHeader))
            return WebhookSendResult.Blocked;

        var endpoint = new IPEndPoint(destination.Addresses[0], destination.Uri.Port);
        if (!PublicIpAddresses.Contains(endpoint.Address))
            return WebhookSendResult.Blocked;

        // A pool shared across deliveries could reuse a connection approved for a different DNS answer.
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = (_, token) => _connect(endpoint, token),
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ActivityHeadersPropagator = null,
            ConnectTimeout = _connectTimeout,
            MaxResponseHeadersLength = 16,
            MaxResponseDrainSize = 0,
            SslOptions = { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }
        };
        if (_testTrust != null)
            handler.SslOptions.CertificateChainPolicy = _testTrust;

        using var client = new HttpClient(handler) { Timeout = _totalTimeout };
        using var request = new HttpRequestMessage(HttpMethod.Post, destination.Uri)
        {
            Content = new ReadOnlyMemoryContent(body)
        };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.UserAgent.ParseAdd("Triway-Pay-Webhooks/1");
        request.Headers.Add(WebhookSigner.HeaderName, signatureHeader);
        request.Headers.Add("Triway-Event-Id", eventId);

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            return (int)response.StatusCode switch
            {
                >= 200 and < 300 => WebhookSendResult.Delivered,
                408 or 429 or >= 500 and < 600 => WebhookSendResult.RetryableFailure,
                _ => WebhookSendResult.PermanentFailure
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return WebhookSendResult.RetryableFailure;
        }
        catch (HttpRequestException ex)
        {
            if (ex.InnerException is BlockedPeerException)
                return WebhookSendResult.Blocked;
            return ClassifyError(ex.HttpRequestError);
        }
        catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException)
        {
            return WebhookSendResult.RetryableFailure;
        }
    }

    /// <summary>
    /// Falha de rede/protocolo é retentável: a entrega é "pelo menos uma vez" e o receptor deduplica por Event-Id
    /// (ADR-007). Só o estouro de limite de cabeçalho é determinístico e, portanto, permanente.
    /// </summary>
    internal static WebhookSendResult ClassifyError(HttpRequestError error) =>
        error == HttpRequestError.ConfigurationLimitExceeded
            ? WebhookSendResult.PermanentFailure
            : WebhookSendResult.RetryableFailure;

    internal static async ValueTask<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken token)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(endpoint, token).ConfigureAwait(false);
            if (socket.RemoteEndPoint is not IPEndPoint peer || !endpoint.Equals(peer) ||
                !PublicIpAddresses.Contains(peer.Address))
                throw new BlockedPeerException();

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal sealed class BlockedPeerException : Exception;
}
