using System.Buffers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Modules.Webhooks.Vault;

public sealed class VaultTransitKeyEncryptionKey : IKeyEncryptionKey, IDisposable
{
    private const int ResponseLimit = 64 * 1024;
    private readonly HttpClient client;
    private readonly string keyName;
    private string KekId => "vault:" + keyName;

    public VaultTransitKeyEncryptionKey(VaultTransitOptions options)
        : this(options, new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            // Piso TLS explícito e renovação periódica das conexões (reavalia DNS num adaptador de vida longa).
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }
        })
    {
    }

    internal VaultTransitKeyEncryptionKey(VaultTransitOptions options, HttpMessageHandler handler)
    {
        keyName = options.KeyName;
        client = new HttpClient(handler) { BaseAddress = options.Address, Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.Add("X-Vault-Token", options.Token);
    }

    public async Task EnsureKeyAsync(CancellationToken cancellationToken = default)
    {
        await SendAsync("keys", writer =>
        {
            writer.WriteString("type", "aes256-gcm96");
            writer.WriteBoolean("derived", true);
            writer.WriteBoolean("exportable", false);
            writer.WriteBoolean("allow_plaintext_backup", false);
        }, _ => true, cancellationToken);

        await SendAsync("keys", null, data =>
        {
            if (data.GetProperty("type").GetString() != "aes256-gcm96" ||
                !data.GetProperty("derived").GetBoolean() || data.GetProperty("exportable").GetBoolean() ||
                data.GetProperty("allow_plaintext_backup").GetBoolean())
                throw new WebhookSecretException();
            return true;
        }, cancellationToken);
    }

    public Task<WrappedDataKey> WrapAsync(ReadOnlyMemory<byte> dek, string context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (dek.Length != 32 || string.IsNullOrWhiteSpace(context))
            throw new WebhookSecretException();

        return SendAsync("encrypt", writer =>
        {
            writer.WriteBase64String("plaintext", dek.Span);
            WriteContext(writer, context);
        }, data =>
        {
            var bytes = Encoding.UTF8.GetBytes(data.GetProperty("ciphertext").GetString()!);
            ValidateCiphertext(bytes);
            return new WrappedDataKey(KekId, bytes);
        }, cancellationToken);
    }

    public Task<byte[]> UnwrapAsync(string kekId, ReadOnlyMemory<byte> wrappedDek, string context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (kekId != KekId || string.IsNullOrWhiteSpace(context))
            throw new WebhookSecretException();
        ValidateCiphertext(wrappedDek.Span);

        return SendAsync("decrypt", writer =>
        {
            writer.WriteString("ciphertext"u8, wrappedDek.Span);
            WriteContext(writer, context);
        }, data =>
        {
            var dek = data.GetProperty("plaintext").GetBytesFromBase64();
            if (dek.Length == 32)
                return dek;
            CryptographicOperations.ZeroMemory(dek);
            throw new WebhookSecretException();
        }, cancellationToken);
    }

    private static void ValidateCiphertext(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 33 or > 4096 || !bytes.StartsWith("vault:v"u8) ||
            bytes[7] is < (byte)'1' or > (byte)'9')
            throw new WebhookSecretException();
        var separator = bytes[7..].IndexOf((byte)':');
        if (separator < 1 || separator + 8 >= bytes.Length ||
            bytes.Slice(7, separator).ContainsAnyExceptInRange((byte)'0', (byte)'9'))
            throw new WebhookSecretException();
    }

    private static void WriteContext(Utf8JsonWriter writer, string context)
    {
        var bytes = Encoding.UTF8.GetBytes(context);
        try { writer.WriteBase64String("context", bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private async Task<T> SendAsync<T>(string operation, Action<Utf8JsonWriter>? write,
        Func<JsonElement, T> read, CancellationToken cancellationToken)
    {
        var body = new ArrayBufferWriter<byte>(8192);
        var buffer = new byte[ResponseLimit + 1];
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(client.Timeout);
            using var request = new HttpRequestMessage(write is null ? HttpMethod.Get : HttpMethod.Post,
                $"/v1/transit/{operation}/{keyName}");
            if (write is not null)
            {
                using var writer = new Utf8JsonWriter(body);
                writer.WriteStartObject();
                write(writer);
                writer.WriteEndObject();
                writer.Flush();
                request.Content = new ReadOnlyMemoryContent(body.WrittenMemory);
                request.Content.Headers.ContentType = new("application/json");
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > ResponseLimit)
                throw new WebhookSecretException();
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token);
            if (length > ResponseLimit)
                throw new WebhookSecretException();
            if (operation == "keys" && write is not null)
                return read(default);
            using var document = JsonDocument.Parse(buffer.AsMemory(0, length));
            return read(document.RootElement.GetProperty("data"));
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new WebhookSecretException();
        }
        finally
        {
            body.Clear();
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    public void Dispose() => client.Dispose();
}
