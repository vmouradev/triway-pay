using System.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Triway.Pay.Modules.Audit.Application;

namespace Triway.Pay.Api;

internal static class AuditEndpoints
{
    internal const string Path = "/v1/audit/proofs";
    private const int ProofFormatVersion = 1;

    /// <summary>Read-only. The tenant comes only from the authenticated identity. The use case is absent when auditing is not registered.</summary>
    internal static async Task<IResult> ProofAsync(string eventId, HttpContext http, [FromServices] GetAuditProof? proofs,
        CancellationToken ct)
    {
        if (proofs is null)
            return Results.StatusCode(StatusCodes.Status501NotImplemented);
        if (!Guid.TryParse(eventId, out var id) || id == Guid.Empty)
            return Results.NotFound();

        var tenant = http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id.Value;
        return await proofs.ExecuteAsync(tenant, id, ct) switch
        {
            AuditProofResult.Found found => Results.Ok(new
            {
                formatVersion = ProofFormatVersion,
                eventId = id,
                leafIndex = found.LeafIndex,
                @event = Convert.ToBase64String(found.EventBytes),
                proof = found.Inclusion,
                checkpoint = found.Checkpoint
            }),
            AuditProofResult.PendingCheckpoint pending => Results.Json(
                new { eventsBehind = pending.EventsBehind, lastCheckpointAt = pending.LastCheckpointAt },
                statusCode: StatusCodes.Status409Conflict),
            AuditProofResult.Unavailable => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
            AuditProofResult.NotFound => Results.NotFound(),
            _ => throw new UnreachableException()
        };
    }
}
