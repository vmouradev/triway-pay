using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Triway.Pay.Api;

internal static class FinancialPostRequest
{
    private const int MaxBodyBytes = 16 * 1024;
    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict
    };

    private static readonly JsonSerializerOptions StrictJson = new(RequestJson)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static bool TryGetIdempotencyKey(HttpRequest request, [NotNullWhen(true)] out string? key)
    {
        var keys = request.Headers["Idempotency-Key"];
        key = keys.Count == 1 ? keys[0] : null;
        return key is { Length: > 0 and <= 255 } && !key.Any(c => c is < '!' or > '~' or ',');
    }

    private static readonly JsonSerializerOptions ExactJson = new(StrictJson) { PropertyNameCaseInsensitive = false };

    internal static Task<(T? Body, IResult? Error)> ReadExactJsonAsync<T>(HttpRequest request,
        CancellationToken cancellationToken) where T : class =>
        ReadAsync<T>(request, cancellationToken, ExactJson);

    internal static Task<(T? Body, IResult? Error)> ReadJsonAsync<T>(HttpRequest request,
        CancellationToken cancellationToken, bool strict = false) where T : class =>
        ReadAsync<T>(request, cancellationToken, strict ? StrictJson : RequestJson);

    private static async Task<(T? Body, IResult? Error)> ReadAsync<T>(HttpRequest request,
        CancellationToken cancellationToken, JsonSerializerOptions options) where T : class
    {
        if (request.ContentLength > MaxBodyBytes)
            return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));
        if (!request.HasJsonContentType())
            return (null, Results.BadRequest());

        var buffer = new byte[MaxBodyBytes + 1];
        var size = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken);
        if (size > MaxBodyBytes)
            return (null, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));

        try
        {
            return (JsonSerializer.Deserialize<T>(buffer.AsSpan(0, size), options), null);
        }
        catch (JsonException)
        {
            return (null, Results.BadRequest());
        }
    }
}
