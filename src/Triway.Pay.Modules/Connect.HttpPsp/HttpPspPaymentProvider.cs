using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Connect.HttpPsp;

public sealed class HttpPspPaymentProvider : IPaymentProvider, IDisposable
{
    private const string Payments = "v1/payments";
    private static readonly ProviderResult Unknown = new(ProviderStatus.Unknown, null);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    private readonly HttpClient client;
    private readonly HttpPspSettings settings;

    public HttpPspPaymentProvider(HttpPspSettings settings, HttpMessageHandler? handler = null)
        : this(settings, handler, static (host, token) => Dns.GetHostAddressesAsync(host, token))
    {
    }

    internal HttpPspPaymentProvider(HttpPspSettings settings, HttpMessageHandler? handler,
        PspDestination.Resolver resolve)
    {
        this.settings = settings;
        var isLoopbackOnly = settings.BaseAddress.IsLoopback;
        client = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = (context, token) => PspDestination.ConnectAsync(context.DnsEndPoint.Host,
                context.DnsEndPoint.Port, isLoopbackOnly, resolve, token)
        })
        {
            BaseAddress = settings.BaseAddress,
            Timeout = settings.Timeout,
            MaxResponseContentBufferSize = 64 * 1024
        };
    }

    public void Dispose() => client.Dispose();

    public Task<ProviderResult> Create(OperationKey operationKey, Money amount, CancellationToken ct = default) =>
        Submit(operationKey, amount, null, ct);

    public Task<ProviderResult> Refund(OperationKey operationKey, ProviderReference captureReference, Money amount,
        CancellationToken ct = default)
    {
        Validate(captureReference.Value);
        return Submit(operationKey, amount, captureReference.Value, ct);
    }

    public async Task<ProviderResult> Query(OperationKey operationKey, CancellationToken ct = default)
    {
        Validate(operationKey.Value);
        var lookup = await Lookup(operationKey, ct);
        return Result(lookup.Reply);
    }

    public async Task<ProviderResult> Query(ProviderReference reference, CancellationToken ct = default)
    {
        Validate(reference.Value);
        var lookup = await Send($"{Payments}/{reference.Value}", null, ct);
        return lookup.Reply?.Id == reference.Value ? Result(lookup.Reply) : Unknown;
    }

    private async Task<ProviderResult> Submit(OperationKey key, Money amount, string? captureId, CancellationToken ct)
    {
        Validate(key.Value);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount.AmountMinor, nameof(amount));
        if (amount.Currency != "BRL")
            throw new ArgumentException("Moeda inválida.", nameof(amount));

        var order = new Order(key.Value, amount.AmountMinor, amount.Currency, captureId);
        var existing = await Lookup(key, ct);
        if (existing.Reply is { } found)
        {
            if (found.Order != order)
                throw new ArgumentException("A chave já identifica outra operação.", nameof(key));
            return Result(found);
        }
        if (existing.AbsentKey != key.Value)
            return Unknown;

        var path = captureId == null ? Payments : $"{Payments}/{captureId}/refunds";
        var response = await Send(path, order, ct);
        if (response.IsDuplicate)
            response = await Lookup(key, ct);
        return response.Reply?.Order == order ? Result(response.Reply) : Unknown;
    }

    private async Task<Response> Lookup(OperationKey key, CancellationToken ct)
    {
        var response = await Send($"{Payments}?externalReference={key.Value}", null, ct);
        return response.Reply != null && response.Reply.ExternalReference != key.Value ? new() : response;
    }

    private ProviderResult Result(Reply? reply) =>
        reply != null && settings.StatusMap.TryGetValue(reply.Status, out var status) && status != ProviderStatus.Unknown
        && (status != ProviderStatus.Declined || reply.IsFinal)
            ? new ProviderResult(status, new ProviderReference(reply.Id)) : Unknown;

    private async Task<Response> Send(string path, Order? order, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(order == null ? HttpMethod.Get : HttpMethod.Post, path);
        request.Headers.Authorization = new("Bearer", settings.Token);
        if (order != null)
        {
            request.Headers.Add("Idempotency-Key", order.ExternalReference);
            request.Content = JsonContent.Create(order);
        }

        try
        {
            using var response = await client.SendAsync(request, ct);
            if (order != null && response.StatusCode == HttpStatusCode.Conflict)
                return new(IsDuplicate: true);
            if (order == null && response.StatusCode == HttpStatusCode.NotFound)
            {
                var absence = await response.Content.ReadFromJsonAsync<Absence>(Json, ct);
                return absence is { IsAbsent: true } ? new(AbsentKey: absence.ExternalReference) : new();
            }
            var isRejection = order != null && response.StatusCode == HttpStatusCode.UnprocessableEntity;
            if (!response.IsSuccessStatusCode && !isRejection)
                return new();

            var reply = await response.Content.ReadFromJsonAsync<Reply>(Json, ct);
            if (reply is not { AmountMinor: > 0, Currency: "BRL" } || !IsValid(reply.Id) ||
                !IsValid(reply.ExternalReference) || reply.CaptureId != null && !IsValid(reply.CaptureId) ||
                string.IsNullOrWhiteSpace(reply.Status))
                return new();
            if (isRejection && Result(reply).Status != ProviderStatus.Declined)
                return new();
            return new(reply);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException
            or OperationCanceledException or TimeoutException)
        {
            ct.ThrowIfCancellationRequested();
            return new();
        }
    }

    private static bool IsValid(string? value) =>
        value is not (null or "." or "..") && Regex.IsMatch(value, @"\A[A-Za-z0-9_.-]{1,128}\z");

    private static void Validate(string value)
    {
        if (!IsValid(value))
            throw new ArgumentException("Identificador de operação inválido.", nameof(value));
    }

    private sealed record Response(Reply? Reply = null, string? AbsentKey = null, bool IsDuplicate = false);
    private sealed record Absence(string ExternalReference, bool IsAbsent);
    private sealed record Order(string ExternalReference, long AmountMinor, string Currency, string? CaptureId);
    private sealed record Reply(string Id, string Status, string ExternalReference, long AmountMinor,
        string Currency, string? CaptureId, bool IsFinal = false)
    {
        public Order Order => new(ExternalReference, AmountMinor, Currency, CaptureId);
    }
}
