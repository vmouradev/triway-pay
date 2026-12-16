using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Triway.Pay.Modules.Connect.LocalPsp;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Host;

internal static class LocalWebhookEndpoint
{
    private sealed record Notice(Guid EventId, string Type, string AccountId, string ExternalReference);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    internal static async Task<IResult> ReceiveAsync(HttpRequest request, LocalWebhookVerifier verifier,
        ITenantDirectory directory, IProviderUpdateHandler updates,
        TimeProvider clock, IOperationalLog log, CancellationToken ct)
    {
        if (request.ContentLength > LocalWebhookVerifier.Limit)
            return Results.StatusCode(413);
        var buffer = new byte[LocalWebhookVerifier.Limit + 1];
        var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        if (length == buffer.Length)
            return Results.StatusCode(413);
        if (!verifier.Verify(request.Headers["X-Local-Signature"].ToString(), buffer.AsSpan(0, length),
                clock.GetUtcNow().ToUnixTimeSeconds()))
            return Results.Unauthorized();

        Notice? notice;
        try
        {
            notice = JsonSerializer.Deserialize<Notice>(buffer.AsSpan(0, length), Json);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }
        if (notice is not { Type: "payment.updated", ExternalReference: not null } ||
            notice.EventId == Guid.Empty || !Guid.TryParseExact(notice.AccountId, "N", out var account) ||
            !Regex.IsMatch(notice.ExternalReference, @"\A[A-Za-z0-9_.-]{1,64}\z"))
            return Results.BadRequest();

        try
        {
            if (await DevelopmentAccounts.FindLocalTenantAsync(account, directory, ct) is { } tenant)
                await updates.HandleAsync("localpsp", notice.EventId, tenant, account, notice.ExternalReference, ct);
        }
        catch (Exception exception)
        {
            log.TryError("payment.webhook.failed", exception, new Dictionary<string, string>());
            return Results.StatusCode(503);
        }
        return Results.NoContent();
    }
}
