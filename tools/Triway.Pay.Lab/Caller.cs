using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Triway.Pay.Lab;

public sealed record ApiResponse(int Status, JsonElement? Json, string? RetryAfter)
{
    public string? Text(string property) =>
        Json is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(property, out var v) ? v.GetString() : null;
    public Guid? Id(string property = "id") => Guid.TryParse(Text(property), out var id) ? id : null;
}

/// <summary>Cliente HTTP de um lojista simulado (caixa-preta: só a API pública). Token nulo = anônimo.</summary>
public sealed class Caller(HttpClient http, Guid tenant, Guid clientId, string? token)
{
    public Guid Tenant { get; } = tenant;
    public Guid ClientId { get; } = clientId;

    public async Task<ApiResponse> SendAsync(HttpMethod method, string path, object? body = null, string? key = null,
        IDictionary<string, string>? headers = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
            request.Headers.Add(name, value);
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        JsonElement? json = null;
        if (text.Length > 0)
            try { json = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return new((int)response.StatusCode, json, response.Headers.TryGetValues("Retry-After", out var v) ? v.First() : null);
    }

    public Task<ApiResponse> GetAsync(string path, CancellationToken ct = default) => SendAsync(HttpMethod.Get, path, ct: ct);

    public Task<ApiResponse> CreatePaymentAsync(long amountMinor, string key, string? reference = null,
        IDictionary<string, string>? headers = null, object? extra = null, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "/v1/payments", extra ?? new { amountMinor, currency = "BRL", method = "pix", merchantReference = reference },
            key, headers, ct);
}
