using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Connect.LocalPsp;

public sealed class LocalPspPaymentProvider : IPaymentProvider
{
    private const string Payments = "v1/payments";
    private static readonly ProviderResult Unknown = new(ProviderStatus.Unknown, null);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    private readonly ConcurrentDictionary<OperationKey, Order> consultOnly = new();
    private readonly HttpClient client;
    private readonly AuthenticationHeaderValue authorization;
    private readonly Guid? account;

    public LocalPspPaymentProvider(HttpClient client, string token, Guid? account = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        Validate(client.BaseAddress?.OriginalString, token);
        this.client = client;
        authorization = new("Bearer", token);
        this.account = account;
    }

    public static Uri Validate(string? url, string? token)
    {
        if (url == null || !Regex.IsMatch(url, @"\Ahttp://(?:127\.0\.0\.1|localhost)(?::[0-9]{1,5})?/?\z") ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Port == 0 ||
            token == null || !Regex.IsMatch(token, @"\A[A-Za-z0-9._~+/-]+=*\z"))
            throw new ArgumentException("Configuração inválida do PSP local.");
        return uri;
    }

    public Task<ProviderResult> Create(OperationKey operationKey, Money amount, CancellationToken ct = default) =>
        Submit(operationKey, amount, null, ct);

    public Task<ProviderResult> Refund(OperationKey operationKey, ProviderReference captureReference, Money amount,
        CancellationToken ct = default)
    {
        CheckReference(captureReference.Value);
        return Submit(operationKey, amount, captureReference.Value, ct);
    }

    public async Task<ProviderResult> Query(OperationKey operationKey, CancellationToken ct = default)
    {
        CheckKey(operationKey);
        return (await Lookup(operationKey, ct))?.Result ?? Unknown;
    }

    public async Task<ProviderResult> Query(ProviderReference reference, CancellationToken ct = default)
    {
        CheckReference(reference.Value);
        var response = await Send($"{Payments}/{reference.Value}", null, ct);
        return response?.Id == reference.Value ? response.Result : Unknown;
    }

    private async Task<ProviderResult> Submit(OperationKey key, Money amount, string? captureId, CancellationToken ct)
    {
        CheckKey(key);
        if (amount.Currency != "BRL") // the simulator is BRL only; never turn another currency into BRL
            throw new ArgumentException("O PSP local aceita somente BRL.", nameof(amount));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount.AmountMinor, nameof(amount));
        var order = new Order(key.Value, amount.AmountMinor, captureId);
        var path = captureId == null ? Payments : $"{Payments}/{captureId}/refunds";
        ct.ThrowIfCancellationRequested();
        if (consultOnly.TryGetValue(key, out var previous))
        {
            if (previous != order)
                throw new ArgumentException("Chave já usada por outra operação.", nameof(key));
        }
        else
        {
            try
            {
                var response = await Send(path, order, ct);
                if (response?.Order == order)
                    return response.Result;
            }
            catch (OperationCanceledException)
            {
                consultOnly.TryAdd(key, order);
                throw;
            }
            consultOnly.TryAdd(key, order);
        }

        var existing = await Lookup(key, ct);
        return existing?.Order == order ? existing.Result : Unknown;
    }

    private async Task<Reply?> Lookup(OperationKey key, CancellationToken ct)
    {
        var response = await Send($"{Payments}?externalReference={key.Value}", null, ct);
        return response?.ExternalReference == key.Value ? response : null;
    }

    private async Task<Reply?> Send(string path, Order? order, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(order == null ? HttpMethod.Get : HttpMethod.Post, path);
        request.Headers.Authorization = authorization;
        if (account.HasValue)
            request.Headers.Add("X-Local-Account", account.Value.ToString("N"));
        if (order != null)
        {
            request.Headers.Add("Idempotency-Key", order.ExternalReference);
            request.Content = order.CaptureId == null
                ? JsonContent.Create(new { order.AmountMinor, currency = "BRL", order.ExternalReference })
                : JsonContent.Create(new { order.AmountMinor, order.ExternalReference });
        }

        try
        {
            using var response = await client.SendAsync(request, ct);
            if (order != null && response.StatusCode == HttpStatusCode.UnprocessableEntity)
                throw new ArgumentException("Chave já usada por outra operação.", nameof(order));
            if (!response.IsSuccessStatusCode)
                return null;

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            var reply = JsonSerializer.Deserialize<Reply>(bytes, Json);
            return reply is { AmountMinor: > 0, Currency: "BRL", Status: "captured" or "pending" or "declined" }
                && Guid.TryParseExact(reply.Id, "N", out _) && ValidKey(reply.ExternalReference)
                ? reply : null;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool ValidKey(string? value) => value != null && Regex.IsMatch(value, @"\A[A-Za-z0-9_.-]{1,64}\z");

    private static void CheckKey(OperationKey key)
    {
        if (!ValidKey(key.Value))
            throw new ArgumentException("Chave de operação inválida.", nameof(key));
    }

    private static void CheckReference(string value)
    {
        if (!ValidKey(value) || value is "." or "..")
            throw new ArgumentException("Referência inválida.", nameof(value));
    }

    private sealed record Order(string ExternalReference, long AmountMinor, string? CaptureId);

    private sealed record Reply(string Id, string Status, string ExternalReference, long AmountMinor,
        string Currency, string? CaptureId)
    {
        public Order Order => new(ExternalReference, AmountMinor, CaptureId);
        public ProviderResult Result => new(Status switch
        {
            "captured" => ProviderStatus.Captured,
            "declined" => ProviderStatus.Declined,
            "pending" => ProviderStatus.Pending,
            _ => ProviderStatus.Unknown
        }, new ProviderReference(Id));
    }
}
