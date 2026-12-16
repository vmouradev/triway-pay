using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Api;

internal static class OutboxEndpoints
{
    internal static async Task<IResult> ListAsync(Guid tenantId, string? limit, string? cursor,
        [FromServices] IOutboxOperations operations, CancellationToken ct)
    {
        int? size = null;
        if (limit != null)
        {
            if (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                return Results.BadRequest();
            size = parsed;
        }
        return await operations.ListAsync(tenantId, size, cursor, ct) switch
        {
            DeadEventsResult.InvalidQuery => Results.BadRequest(),
            DeadEventsResult.TenantMissing => Results.NotFound(),
            DeadEventsResult.Page page => Results.Ok(page),
            _ => throw new UnreachableException()
        };
    }

    internal static async Task<IResult> ReplayAsync(Guid tenantId, Guid eventId, HttpContext http,
        [FromServices] IOutboxOperations operations, CancellationToken ct)
    {
        var (body, error) = await FinancialPostRequest.ReadExactJsonAsync<ReplayRequest>(http.Request, ct);
        if (error is not null)
            return error;

        var actor = http.Features.GetRequiredFeature<AuthenticatedContext>().Principal;
        return await operations.ReplayAsync(tenantId, eventId, actor, body?.Reason, ct) switch
        {
            ReplayResult.InvalidReason => Results.BadRequest(),
            ReplayResult.NotFound => Results.NotFound(),
            ReplayResult.LimitReached => Results.Conflict(),
            ReplayResult.Accepted => Results.Accepted(value: new { tenantId, eventId }),
            _ => throw new UnreachableException()
        };
    }

    private sealed class ReplayRequest
    {
        public string? Reason { get; init; }
    }
}
