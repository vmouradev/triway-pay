using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Ledger.Application;

namespace Triway.Pay.App;

public sealed class LedgerViews(ILedgerReader reader, ILogger<LedgerViews> logger) : AppViews(logger)
{
    public Task<JournalListResult?> ListAsync(HttpContext http)
    {
        var cursor = http.Request.Query.TryGetValue("cursor", out var value) ? value.ToString() : null;
        return ReadAsync<JournalListResult>(http, async (tenant, ct) => await reader.ListAsync(tenant, cursor, null, ct));
    }

    public Task<JournalDetail?> DetailAsync(HttpContext http, Guid id) =>
        ReadAsync(http, (tenant, ct) => reader.FindAsync(tenant, id, ct));
}
