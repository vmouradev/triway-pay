using System.Net;
using System.Net.Sockets;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Http;

namespace Triway.Pay.EndToEnd.Tests;

// Ressalvas 1, 2 e 5 da revisão independente do B11b.
public sealed class HttpWebhookTransportReviewTests
{
    [Theory]
    [InlineData(HttpRequestError.InvalidResponse, WebhookSendResult.RetryableFailure)]
    [InlineData(HttpRequestError.HttpProtocolError, WebhookSendResult.RetryableFailure)]
    [InlineData(HttpRequestError.ConnectionError, WebhookSendResult.RetryableFailure)]
    [InlineData(HttpRequestError.SecureConnectionError, WebhookSendResult.RetryableFailure)]
    [InlineData(HttpRequestError.ConfigurationLimitExceeded, WebhookSendResult.PermanentFailure)]
    public void ProtocolAndNetworkErrorsAreRetryableButLimitsAreDeterministic(HttpRequestError error,
        WebhookSendResult expected) =>
        Assert.Equal(expected, HttpWebhookTransport.ClassifyError(error));

    [Fact]
    public async Task ProductionConnectRejectsAPeerThatIsNotPublicAndClosesTheSocket()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var accepted = listener.AcceptSocketAsync();

        await Assert.ThrowsAsync<HttpWebhookTransport.BlockedPeerException>(async () =>
            await HttpWebhookTransport.ConnectAsync(endpoint, CancellationToken.None));

        using var server = await accepted;
        server.ReceiveTimeout = 2000;
        Assert.Equal(0, server.Receive(new byte[1])); // cliente fechou: nada vaza para um destino não público
    }

    [Theory]
    [InlineData(0)]
    [InlineData(61_000)]
    [InlineData(86_400_000)]
    public void TimeoutsAboveTheCapOrBelowOneMillisecondAreRejected(int milliseconds)
    {
        var timeout = TimeSpan.FromMilliseconds(milliseconds);

        Assert.Throws<ArgumentOutOfRangeException>(() => new HttpWebhookTransport(totalTimeout: timeout));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HttpWebhookTransport(connectTimeout: timeout));
    }

    [Fact]
    public void TheDefaultAndTheCapItselfAreAccepted()
    {
        _ = new HttpWebhookTransport();
        _ = new HttpWebhookTransport(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
    }
}
