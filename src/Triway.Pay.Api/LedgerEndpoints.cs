using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Triway.Pay.Modules.Ledger.Application;

namespace Triway.Pay.Api;

internal static class LedgerEndpoints
{
    internal const string Path = "/v1/ledger/journals";

    internal static async Task<IResult> ListAsync(HttpContext http, string? cursor, string? limit,
        [FromServices] ILedgerReader reader, CancellationToken ct)
    {
        int? size = null;
        if (limit is not null)
        {
            if (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                return Results.BadRequest();
            size = parsed;
        }

        var tenant = http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id;
        var result = await reader.ListAsync(tenant, cursor, size, ct);
        return result.Page is null ? Results.BadRequest() : Results.Ok(result.Page);
    }

    internal static async Task<IResult> ReadAsync(string journalId, HttpContext http,
        [FromServices] ILedgerReader reader, CancellationToken ct)
    {
        if (!Guid.TryParse(journalId, out var id) || id == Guid.Empty)
            return Results.NotFound();

        var tenant = http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id;
        var detail = await reader.FindAsync(tenant, id, ct);
        if (detail is null)
            return Results.NotFound();

        var journal = detail.Journal;
        return Results.Ok(new
        {
            journal.Id,
            journal.SourceEventId,
            journal.Currency,
            journal.PostedAt,
            journal.ReversesJournalId,
            entries = detail.Entries.Select(entry => new
            {
                entry.AccountId,
                side = JsonNamingPolicy.CamelCase.ConvertName(entry.Side.ToString()),
                entry.Amount.AmountMinor,
                entry.Amount.Currency
            })
        });
    }
}
