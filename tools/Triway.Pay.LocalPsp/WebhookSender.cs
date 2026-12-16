using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Triway.Pay.LocalPsp;

internal sealed class WebhookSender : BackgroundService
{
    private readonly Channel<byte[]> events = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1000)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropOldest
    }, _ => Console.Error.WriteLine("Aviso local descartado: fila cheia."));
    private readonly HttpClient client;
    private readonly Uri destination;
    private readonly byte[] key;
    private readonly bool duplicate;

    public WebhookSender(string url, string? secret, bool duplicate, HttpMessageHandler? transport = null)
    {
        if (!Regex.IsMatch(url, @"\Ahttp://(?:localhost|127\.0\.0\.1)(?::[0-9]{1,5})?(?:/[A-Za-z0-9_./-]*)?\z") ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Port == 0)
            throw new InvalidOperationException("Verifique Webhook:Url.");
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32)
            throw new InvalidOperationException("Webhook:Secret requer pelo menos 32 caracteres.");
        destination = new UriBuilder(uri) { Host = "127.0.0.1" }.Uri;
        key = Encoding.UTF8.GetBytes(secret);
        this.duplicate = duplicate;
        client = new(transport ?? new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(35) }; // above the Host requery deadline (30 s), so a slow query is not retried
    }

    public void Notify(Guid account, string externalReference) =>
        events.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(new
        {
            eventId = Guid.NewGuid(), type = "payment.updated", accountId = account.ToString("N"), externalReference
        }));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var body in events.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await DeliverAsync(body, stoppingToken);
                if (duplicate)
                    await DeliverAsync(body, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                Console.Error.WriteLine("Falha inesperada na entrega de webhook local.");
            }
        }
    }

    private async Task DeliverAsync(byte[] body, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(100 * attempt, ct);
            var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
            mac.AppendData(Encoding.ASCII.GetBytes($"{time}."));
            mac.AppendData(body);
            using var request = new HttpRequestMessage(HttpMethod.Post, destination) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new("application/json");
            request.Headers.Add("X-Local-Signature", $"t={time},v1={Convert.ToHexString(mac.GetHashAndReset())}");
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
    }

    public override void Dispose()
    {
        client.Dispose();
        base.Dispose();
    }
}
