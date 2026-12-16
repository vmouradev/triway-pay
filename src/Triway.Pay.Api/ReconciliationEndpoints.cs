using System.Globalization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Api;

internal static class ReconciliationEndpoints
{
    internal const string Path = "/v1/reconciliation";

    private static IResult Error(int status, string code, int? line = null) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?>
        {
            ["code"] = code, ["line"] = line
        });

    internal static async Task<IResult> ImportAsync(HttpContext http, [FromServices] ImportStatement importer,
        CancellationToken ct)
    {
        var request = http.Request;
        if (request.ContentLength > IStatementReader.MaxBytes)
            return Error(413, "ByteLimit");
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ||
            !type.MediaType.Equals("text/csv", StringComparison.OrdinalIgnoreCase) ||
            type.Charset.HasValue && !type.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            return Error(415, "ExpectedCsv");

        var buffer = new byte[IStatementReader.MaxBytes + 1];
        var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
        if (length > IStatementReader.MaxBytes)
            return Error(413, "ByteLimit");

        var principal = http.Features.GetRequiredFeature<AuthenticatedContext>().Principal;
        var result = await importer.ExecuteAsync(principal.TenantId.Value, principal.ClientId, buffer.AsMemory(0, length), ct);
        return result.Switch<IResult>(receipt => Results.Json(receipt, statusCode: 202),
            error => Error(error.Failure is ImportFailure.PeriodTooLong or ImportFailure.CandidateLimit ? 422 : 400,
                error.Failure.ToString(), error.Line));
    }

    internal static async Task<IResult> ListAsync(HttpContext http, string? state, string? cursor, string? limit,
        [FromServices] ListReviewCases list, CancellationToken ct)
    {
        var tenant = http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id.Value;
        var size = 25;
        if (limit != null && !int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out size))
            return Error(400, "InvalidQuery");
        var page = await list.ExecuteAsync(tenant, state, cursor, size, ct);
        return page == null ? Error(400, "InvalidQuery") : Results.Ok(page);
    }

    internal static Task ExportLimitExceeded(HttpContext http)
    {
        http.Response.Headers.RetryAfter = "1";
        return Error(StatusCodes.Status429TooManyRequests, "ExportConcurrencyLimit").ExecuteAsync(http);
    }

    internal static async Task<IResult> ExportAsync(HttpContext http, string? state,
        [FromServices] ExportReviewCases export, ILogger<ExportReviewCases> logger, CancellationToken ct)
    {
        var tenant = http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id.Value;
        var result = await export.ExecuteAsync(tenant, state, ct);
        if (result == null)
            return Error(400, "InvalidQuery");

        if (result.Truncated)
            http.Response.Headers["X-Export-Truncated"] = "true";
        logger.LogInformation("Exported {Count} reconciliation cases for tenant {TenantId}", result.Count, tenant);
        return Results.File(result.Bytes, "text/csv; charset=utf-8", "reconciliation-cases.csv");
    }

    internal static async Task<IResult> DecideAsync(Guid id, HttpContext http, [FromServices] DecideReviewCase decide,
        CancellationToken ct)
    {
        var (body, error) = await FinancialPostRequest.ReadExactJsonAsync<DecisionData>(http.Request, ct);
        if (error != null)
            return error;
        if (body == null)
            return Error(400, "InvalidDecision");

        var principal = http.Features.GetRequiredFeature<AuthenticatedContext>().Principal;
        return await decide.ExecuteAsync(principal.TenantId.Value, principal.ClientId, id, body, ct) switch
        {
            DecisionOutcome.Resolved => Results.Ok(new { id, state = "Resolved", body.Decision }),
            DecisionOutcome.Missing => Results.NotFound(),
            DecisionOutcome.SelfApproval => Error(403, "SelfApproval"),
            DecisionOutcome.Conflict => Error(409, "AlreadyResolved"),
            DecisionOutcome.LineAlreadyAdjusted => Error(409, "LineAlreadyAdjusted"),
            DecisionOutcome.OverLimit => Error(422, "AdjustmentOverLimit"),
            DecisionOutcome.CurrencyMismatch => Error(422, "AdjustmentCurrencyMismatch"),
            DecisionOutcome.AboveLineAmount => Error(422, "AdjustmentAboveLineAmount"),
            DecisionOutcome.LineAmountOutOfRange => Error(422, "AdjustmentLineAmountOutOfRange"),
            _ => Error(400, "InvalidDecision")
        };
    }
}
