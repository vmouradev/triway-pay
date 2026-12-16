using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Vault;

namespace Triway.Pay.Modules.Webhooks.Tests;

public sealed class VaultTransitTests
{
    private readonly string token = Guid.NewGuid().ToString("N");
    private readonly string context = $"tenant:{Guid.NewGuid():N}/endpoint:{Guid.NewGuid():N}";
    private const string Address = "https://vault.invalid";
    private const string Ciphertext = "vault:v7:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private VaultTransitKeyEncryptionKey Adapter(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new VaultTransitOptions(Address, "web-hooks", token, "Testing"), new Handler(send));

    [Fact]
    public async Task PostsBase64DataAndBoundContextWithTokenAndPreservesCiphertext()
    {
        var dek = RandomNumberGenerator.GetBytes(32);
        var calls = new List<string>();
        using var vault = Adapter(async (request, ct) =>
        {
            var path = request.RequestUri!.AbsoluteUri;
            calls.Add(path);
            var encrypt = calls.Count == 1;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            var root = body.RootElement;
            Assert.True(request.Method == HttpMethod.Post && request.Headers.GetValues("X-Vault-Token").Single() == token);
            Assert.Equal("application/json", request.Content.Headers.ContentType!.MediaType);
            Assert.Equal(2, root.EnumerateObject().Count());
            Assert.True(root.GetProperty("context").GetBytesFromBase64().SequenceEqual(Encoding.UTF8.GetBytes(context)));
            if (encrypt)
                Assert.True(root.GetProperty("plaintext").GetBytesFromBase64().SequenceEqual(dek));
            else
                Assert.Equal(Ciphertext, root.GetProperty("ciphertext").GetString());
            return new(HttpStatusCode.OK) { Content = new StringContent(encrypt
                ? JsonSerializer.Serialize(new { data = new { ciphertext = Ciphertext } })
                : JsonSerializer.Serialize(new { data = new { plaintext = dek } })) };
        });
        var wrapped = await vault.WrapAsync(dek, context);
        Assert.Equal("vault:web-hooks", wrapped.KekId);
        Assert.Equal(Ciphertext, Encoding.UTF8.GetString(wrapped.Bytes));
        var unwrapped = await vault.UnwrapAsync(wrapped.KekId, wrapped.Bytes, context);
        Assert.True(dek.SequenceEqual(unwrapped));
        Assert.Equal([Address + "/v1/transit/encrypt/web-hooks", Address + "/v1/transit/decrypt/web-hooks"], calls);
    }

    [Theory]
    [InlineData("network")]
    [InlineData("timeout")]
    [InlineData("http")]
    [InlineData("redirect")]
    [InlineData("json")]
    [InlineData("missing")]
    [InlineData("large")]
    [InlineData("stream")]
    public async Task RejectsFailuresWithoutDetails(string failure)
    {
        var sensitive = Address + token + context;
        var valid = JsonSerializer.Serialize(new { data = new { ciphertext = Ciphertext } });
        using var vault = Adapter((_, _) => Task.FromResult(failure switch
        {
            "network" => throw new HttpRequestException(sensitive),
            "timeout" => throw new TaskCanceledException(sensitive),
            "http" => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(sensitive) },
            "redirect" => new HttpResponseMessage(HttpStatusCode.Redirect) { Content = new StringContent(valid) },
            "large" => new HttpResponseMessage { Content = new StringContent(valid + new string(' ', 100_000)) },
            "stream" => new HttpResponseMessage
            {
                Content = new StreamContent(new NonSeekableStream(Encoding.UTF8.GetBytes(valid + new string(' ', 100_000))))
            },
            _ => new HttpResponseMessage { Content = new StringContent(failure == "missing" ? "{}" : sensitive) }
        }));
        var error = await Assert.ThrowsAsync<WebhookSecretException>(() => vault.WrapAsync(new byte[32], context));
        Assert.Null(error.InnerException);
        Assert.Equal("Webhook secret unavailable.", error.Message);
    }

    [Fact]
    public async Task RefusesInvalidInputsBeforeSendingAndInvalidDekAfterSending()
    {
        var calls = 0;
        using var vault = Adapter((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("""{"data":{"plaintext":"AA=="}}""") });
        });
        var bytes = Encoding.UTF8.GetBytes(Ciphertext);
        await Assert.ThrowsAsync<WebhookSecretException>(() => vault.WrapAsync(new byte[31], context));
        await Assert.ThrowsAsync<WebhookSecretException>(() => vault.WrapAsync(new byte[32], ""));
        await Assert.ThrowsAsync<WebhookSecretException>(() => vault.UnwrapAsync("vault:other", bytes, context));
        Assert.Equal(0, calls);
        await Assert.ThrowsAsync<WebhookSecretException>(() => vault.UnwrapAsync("vault:web-hooks", bytes, context));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task PropagatesCallerCancellation()
    {
        using var source = new CancellationTokenSource();
        using var vault = Adapter((_, ct) =>
        {
            source.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(ct);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vault.WrapAsync(new byte[32], context, source.Token));
    }

    [Theory]
    [InlineData("http://vault.invalid")]
    [InlineData("http://localhost.invalid")]
    [InlineData("http://loopback")]
    [InlineData("https://user@vault.invalid")]
    [InlineData("https://vault.invalid/path")]
    [InlineData("ftp://localhost")]
    [InlineData("invalid")]
    [InlineData(Address, "../key")]
    [InlineData(Address, "")]
    [InlineData(Address, "key", "Production")]
    public void RejectsUnsafeOptions(string address, string key = "key", string environment = "Testing") =>
        Assert.Throws<ArgumentException>(() => new VaultTransitOptions(address, key, token, environment));

    [Fact]
    public void LocalConfigurationRequiresTokenAndDoesNotSerializeIt()
    {
        const string local = "http://localhost:8200";
        Assert.Throws<ArgumentException>(() => new VaultTransitOptions(local, "key", " ", "Testing"));
        Assert.Throws<ArgumentException>(() => new VaultTransitOptions(local, "key", token + "\r\n", "Testing"));
        var options = new VaultTransitOptions(local, "key", token, "Development");
        var exposed = (options + JsonSerializer.Serialize(options)).Contains(token);
        Assert.False(exposed);
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
