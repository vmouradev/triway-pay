using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.EndToEnd.Tests;

[Collection("Host environment")]
public sealed class ReconciliationHttpTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Csv = "version,provider,from,to,reference,date,currency,amount_minor,total_minor\n" +
        "1,SIM,2026-01-01,2026-01-31,A,2026-01-02,BRL,10,6\n" +
        "1,SIM,2026-01-01,2026-01-31,B,2026-01-03,BRL,-4,6";

    [Fact]
    public async Task ImportMatchesCapturedPaymentsOfTheTenantAndRefusesOversizedPeriodsAndCandidateSets()
    {
        await using var db = new PaymentsDbContext(postgres.Options);
        await using var app = HostTests.Build(db.Database.GetConnectionString());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/v1/reconciliation/") };
        var issuer = app.Services.GetRequiredService<ApiClientIssuer>();
        var resolver = app.Services.GetRequiredService<IPaymentAccountResolver>();
        var (a, b, c) = (new TenantId(Guid.NewGuid()), new TenantId(Guid.NewGuid()), new TenantId(Guid.NewGuid()));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id,status,plan) VALUES ({a.Value},'Active','test'),({b.Value},'Active','test'),({c.Value},'Active','test')
            """);
        string[] scopes = [Scopes.ReconciliationWrite, Scopes.ReconciliationRead, "reconciliation:decide"];
        var author = (await issuer.IssueAsync(a, scopes)).TakeToken();
        var reviewer = (await issuer.IssueAsync(a, ["reconciliation:decide"])).TakeToken();
        var writerC = (await issuer.IssueAsync(c, [Scopes.ReconciliationWrite])).TakeToken();
        var accountA = resolver.Resolve(a, ProviderCapability.Pix)!.AccountId;
        var accountC = resolver.Resolve(c, ProviderCapability.Pix)!.AccountId;

        async Task Capture(Guid tenant, Guid account, string reference, long amount, string capturedAt)
        {
            var payment = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version)
                VALUES ({tenant}, {payment}, {amount}, 'BRL', 'Captured', 1);
                INSERT INTO payment_attempts (tenant_id, id, payment_id, provider_account_id, provider_ref, state,
                    operation_key, created_at, updated_at)
                VALUES ({tenant}, {Guid.NewGuid()}, {payment}, {account}, {reference}, 'Captured',
                    {"payment-" + payment.ToString("N")}, {DateTimeOffset.Parse(capturedAt)}, {DateTimeOffset.Parse(capturedAt)});
                INSERT INTO payment_transitions (tenant_id, payment_id, version, "from", "to", source, reason, occurred_at, event_id)
                VALUES ({tenant}, {payment}, 1, 'Pending', 'Captured', 'test', 'seed', {DateTimeOffset.Parse(capturedAt)}, {Guid.NewGuid()})
                """);
        }

        async Task<HttpResponseMessage> Post(string? token, string path, HttpContent content)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await http.SendAsync(request);
        }

        async Task<(int Status, JsonElement Body)> Import(string? token, string csv)
        {
            using var response = await Post(token, "imports", new StringContent(csv, Encoding.UTF8, "text/csv"));
            return ((int)response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>());
        }

        static string Statement(string to, params (string Reference, long Amount)[] rows) =>
            "version,provider,from,to,reference,date,currency,amount_minor,total_minor\n" + string.Join("\n",
                rows.Select(r => $"1,fake,2026-01-01,{to},{r.Reference},2026-01-15,BRL,{r.Amount},{rows.Sum(x => x.Amount)}"));

        async Task<List<(string Reference, string Kind)>> Cases(Guid tenant) =>
            (await db.Database.SqlQuery<string>($"""
                SELECT reference || ':' || kind AS "Value" FROM review_cases WHERE tenant_id = {tenant} ORDER BY reference
                """).ToListAsync()).Select(x => (x.Split(':')[0], x.Split(':')[1])).ToList();

        await Capture(a.Value, accountA, "psp-1", 1000, "2026-01-10T12:00:00Z");
        await Capture(a.Value, accountA, "psp-2", 500, "2026-01-12T12:00:00Z");
        await Capture(a.Value, accountA, "psp-3", 700, "2026-01-20T12:00:00Z");
        await Capture(a.Value, accountA, "psp-out", 800, "2026-03-01T12:00:00Z");
        await Capture(a.Value, Guid.NewGuid(), "psp-5", 300, "2026-01-10T12:00:00Z");
        await Capture(b.Value, accountA, "psp-4", 900, "2026-01-10T12:00:00Z");

        var csv = Statement("2026-01-31", ("psp-1", 1000), ("psp-2", 450), ("psp-4", 900), ("psp-5", 300), ("psp-none", 100));
        Assert.Equal(401, (await Import(null, csv)).Status);
        var (status, receipt) = await Import(author, csv);

        Assert.Equal(202, status);
        Assert.Equal((5, 5), (receipt.GetProperty("lineCount").GetInt32(), receipt.GetProperty("caseCount").GetInt32()));
        // psp-1 matched (no case). psp-4 belongs to another tenant and psp-5 to another account: no candidate.
        Assert.Equal([("psp-2", "ValorDivergente"), ("psp-3", "CandidatoSemLinha"), ("psp-4", "LinhaSemCandidato"),
            ("psp-5", "LinhaSemCandidato"), ("psp-none", "LinhaSemCandidato")], await Cases(a.Value));
        Assert.Empty(await Cases(b.Value));

        // A replay neither re-matches against later captures nor changes the stored result.
        await Capture(a.Value, accountA, "psp-late", 50, "2026-01-25T12:00:00Z");
        var replay = await Import(author, csv);
        Assert.Equal((202, receipt.ToString()), (replay.Status, replay.Body.ToString()));
        Assert.Equal(5, (await Cases(a.Value)).Count);

        // The persisted candidate lets the exact difference (statement minus ledger) be approved; others are refused.
        var cases = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM review_cases WHERE tenant_id = {a.Value} AND reference = 'psp-2'
            """).SingleAsync();
        async Task<int> Decide(Guid id, object body)
        {
            using var response = await Post(reviewer, $"cases/{id}/decisions", JsonContent.Create(body));
            return (int)response.StatusCode;
        }
        Assert.Equal(400, await Decide(cases, new { decision = "Aprovado", reason = "sinal errado", amountMinor = 50, currency = "BRL" }));
        Assert.Equal(200, await Decide(cases, new { decision = "Aprovado", reason = "diferenca exata", amountMinor = -50, currency = "BRL" }));
        var orphan = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM review_cases WHERE tenant_id = {a.Value} AND reference = 'psp-3'
            """).SingleAsync();
        Assert.Equal(200, await Decide(orphan, new { decision = "Rejeitado" }));

        // Captures whose reference the CSV format cannot express never become candidates nor break the import.
        var badRefs = new[] { new string('x', 65), "=cmd", "a\u0001b" };
        foreach (var bad in badRefs)
            await Capture(a.Value, accountA, bad, 100, "2026-01-18T12:00:00Z");
        await Capture(a.Value, accountA, "psp-valid", 60, "2026-01-18T12:00:00Z");
        var (badStatus, badReceipt) = await Import(author, Statement("2026-01-30", ("psp-valid", 60)));
        Assert.Equal(202, badStatus);
        var fingerprint = badReceipt.GetProperty("statementId").GetString();
        var references = await db.Database.SqlQuery<string>($"""
            SELECT reference AS "Value" FROM review_cases WHERE tenant_id = {a.Value} AND fingerprint = {fingerprint}
            """).ToListAsync();
        Assert.DoesNotContain("psp-valid", references);
        Assert.All(references, r => Assert.StartsWith("psp-", r));
        // The three invalid captures have amount 100 and no valid payment does: none may have been stored.
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM review_case_candidates WHERE tenant_id = {a.Value} AND amount_minor = 100
            """).SingleAsync());

        // Period: 93 days (both ends counted) is accepted, 94 is refused before any lookup or write.
        Assert.Equal(202, (await Import(author, Statement("2026-04-03", ("psp-1", 1000)))).Status);
        var (longStatus, longBody) = await Import(author, Statement("2026-04-04", ("psp-1", 1000)));
        Assert.Equal((422, "PeriodTooLong"), (longStatus, longBody.GetProperty("code").GetString()));

        // Candidate cap: 10001 captured payments of the tenant refuse the whole import and write nothing.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version)
            SELECT {c.Value}, md5(i::text || {c.Value}::text)::uuid, 100, 'BRL', 'Captured', 1 FROM generate_series(1, 10001) i;
            INSERT INTO payment_attempts (tenant_id, id, payment_id, provider_account_id, provider_ref, state, operation_key,
                created_at, updated_at)
            SELECT {c.Value}, gen_random_uuid(), md5(i::text || {c.Value}::text)::uuid, {accountC}, 'cap-' || i, 'Captured',
                'op-' || i, now(), now() FROM generate_series(1, 10001) i;
            INSERT INTO payment_transitions (tenant_id, payment_id, version, "from", "to", source, reason, occurred_at, event_id)
            SELECT {c.Value}, md5(i::text || {c.Value}::text)::uuid, 1, 'Pending', 'Captured', 'test', 'seed',
                timestamptz '2026-01-10 12:00:00+00', gen_random_uuid() FROM generate_series(1, 10001) i
            """);
        var (capStatus, capBody) = await Import(writerC, Statement("2026-01-31", ("cap-1", 100)));
        Assert.Equal((422, "CandidateLimit"), (capStatus, capBody.GetProperty("code").GetString()));
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM statement_imports WHERE tenant_id = {c.Value}
            """).SingleAsync());
    }

    [Fact]
    public async Task ImportAndReviewAreTenantBoundAtomicAndReplaySafe()
    {
        await using var db = new PaymentsDbContext(postgres.Options);
        await using var app = HostTests.Build(db.Database.GetConnectionString());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/v1/reconciliation/") };
        var issuer = app.Services.GetRequiredService<ApiClientIssuer>();
        var a = new TenantId(Guid.NewGuid());
        var b = new TenantId(Guid.NewGuid());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id,status,plan) VALUES ({a.Value},'Active','test'),({b.Value},'Active','test')
            """);
        var read = (await issuer.IssueAsync(a, [Scopes.ReconciliationRead])).TakeToken();
        var write = (await issuer.IssueAsync(a, [Scopes.ReconciliationWrite])).TakeToken();

        async Task<JsonElement> Send(string token, string path, int status, HttpContent? content = null)
        {
            using var request = new HttpRequestMessage(content == null ? HttpMethod.Get : HttpMethod.Post, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("X-Tenant-Id", b.Value.ToString());
            request.Content = content;
            if (content is StreamContent)
                request.Headers.TransferEncodingChunked = true;
            using var response = await http.SendAsync(request);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        Task<JsonElement> Import(string token, int status, string data = Csv) =>
            Send(token, "imports", status, new StringContent(data, Encoding.UTF8, "text/csv"));

        await Import(read, 403);
        await Send(write, "imports", 415, JsonContent.Create(new { csv = Csv }));
        await Send(write, "cases", 403);
        var invalid = await Import(write, 400, Csv.Replace("BRL", "private-marker"));
        Assert.Equal("MalformedRow", invalid.GetProperty("code").GetString());
        Assert.DoesNotContain("private-marker", invalid.ToString());
        await Import(write, 413, new string('x', 1_048_577));
        using var stream = new MemoryStream(new byte[1_048_577]);
        var chunked = new StreamContent(stream);
        chunked.Headers.ContentType = new("text/csv");
        await Send(write, "imports", 413, chunked);

        string[] scopes = [Scopes.ReconciliationWrite, Scopes.ReconciliationRead, "reconciliation:decide"];
        var author = (await issuer.IssueAsync(a, scopes)).TakeToken();
        var other = (await issuer.IssueAsync(b, scopes)).TakeToken();
        var reviewer = (await issuer.IssueAsync(a, ["reconciliation:decide"])).TakeToken();
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE review_cases ADD CONSTRAINT simulate_failure CHECK (reference <> 'B')
            """);
        await Import(author, 500);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM statement_imports WHERE tenant_id = {a.Value}
            """).SingleAsync());
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE review_cases DROP CONSTRAINT simulate_failure");
        var imports = await Task.WhenAll(Import(author, 202), Import(author, 202));
        Assert.Equal(imports[0].ToString(), imports[1].ToString());
        Assert.Equal(2, imports[0].GetProperty("caseCount").GetInt32());
        Assert.Empty((await Send(other, "cases", 200)).GetProperty("items").EnumerateArray());
        await Import(other, 202);
        await Send(read, "cases?limit=101", 400);
        await Send(read, "cases?state=1", 400);
        var page = await Send(read, "cases?state=InReview&limit=1", 200);
        var cursor = page.GetProperty("nextCursor").GetString();
        var next = $"cases?state=InReview&cursor={cursor}";
        await Send(other, next, 400);
        await Send(read, $"cases?cursor={cursor}", 400);
        var id = Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
        var second = Assert.Single((await Send(read, next, 200)).GetProperty("items").EnumerateArray());
        Assert.NotEqual(id, second.GetProperty("id").GetGuid());

        Task<JsonElement> Approve(string token, int status) => Send(token, $"cases/{id}/decisions", status,
            JsonContent.Create(new { decision = "Aprovado", reason = "synthetic", amountMinor = 2, currency = "BRL" }));
        await Approve(write, 403);
        await Approve(other, 404);
        Assert.Equal("SelfApproval", (await Approve(author, 403)).GetProperty("code").GetString());
        await Send(reviewer, $"cases/{id}/decisions", 400, JsonContent.Create(new
        {
            decision = "Aprovado", reason = "synthetic", amountMinor = 2, currency = "USD"
        }));
        await Approve(reviewer, 200);
        await Approve(reviewer, 200);
        await Send(author, $"cases/{id}/decisions", 409, JsonContent.Create(new { decision = "Rejeitado" }));
        Assert.Single((await Send(read, "cases?state=Resolved", 200)).GetProperty("items").EnumerateArray());
        Assert.Equal(imports[0].ToString(), (await Import(write, 202)).ToString());
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM statement_lines WHERE tenant_id = {a.Value}
            """).SingleAsync());
        Assert.Equal(3, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM review_transitions WHERE tenant_id = {a.Value}
            """).SingleAsync());
        using var anonymous = await http.GetAsync("cases/export");
        Assert.Equal(401, (int)anonymous.StatusCode);
        await Send(write, "cases/export", 403);
        Assert.Equal("InvalidQuery", (await Send(read, "cases/export?state=1", 400)).GetProperty("code").GetString());

        async Task<string[]> Export(string query)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "cases/export" + query);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", read);
            request.Headers.Add("X-Tenant-Id", b.Value.ToString());
            using var response = await http.SendAsync(request);
            Assert.Equal(200, (int)response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.False(response.Headers.Contains("X-Export-Truncated"));
            Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
            Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal("reconciliation-cases.csv", response.Content.Headers.ContentDisposition?.FileName);
            var lines = (await response.Content.ReadAsStringAsync()).Split("\r\n");
            Assert.Equal("id,state,currency,amountMinor,statementId,reference", lines[0]);
            Assert.Empty(lines[^1]);
            return lines[1..^1];
        }

        var exported = await Export($"?tenantId={b.Value}");
        Assert.Equal(2, exported.Length);
        Assert.StartsWith($"{id},", exported[0]);
        Assert.StartsWith($"{second.GetProperty("id").GetGuid()},", exported[1]);
        Assert.StartsWith($"{id},\"Resolved\",\"BRL\",2,", Assert.Single(await Export("?state=Resolved")));

        var secondId = second.GetProperty("id").GetGuid();
        await Send(author, $"cases/{secondId}/decisions", 200, JsonContent.Create(new { decision = "Rejeitado" }));
        await Send(author, $"cases/{secondId}/decisions", 200, JsonContent.Create(new { decision = "Rejeitado" }));
        Assert.Empty((await Send(read, "cases?state=InReview", 200)).GetProperty("items").EnumerateArray());

        var foreignId = (await Send(other, "cases", 200)).GetProperty("items")[0].GetProperty("id").GetGuid();
        async Task<int> Race(string reason)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"cases/{foreignId}/decisions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                (await issuer.IssueAsync(b, ["reconciliation:decide"])).TakeToken());
            request.Content = JsonContent.Create(new { decision = "Aprovado", reason, amountMinor = 2, currency = "BRL" });
            using var response = await http.SendAsync(request);
            return (int)response.StatusCode;
        }
        Assert.Equal([200, 409], (await Task.WhenAll(Race("one"), Race("two"))).Order());
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM reconciliation_adjustments WHERE tenant_id = {b.Value}
            """).SingleAsync());
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM reconciliation_adjustments WHERE tenant_id = {a.Value}
            """).SingleAsync());

        // Over the default limit (10000 minor units): 422 with a generic code and no effect on the case.
        var big = (await Send(other, "cases", 200)).GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("state").GetString() == "InReview").GetProperty("id").GetGuid();
        using var overLimit = new HttpRequestMessage(HttpMethod.Post, $"cases/{big}/decisions");
        overLimit.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
            (await issuer.IssueAsync(b, ["reconciliation:decide"])).TakeToken());
        overLimit.Content = JsonContent.Create(new { decision = "Aprovado", reason = "grande", amountMinor = 10_001, currency = "BRL" });
        using var refused = await http.SendAsync(overLimit);
        Assert.Equal(422, (int)refused.StatusCode);
        Assert.Equal("AdjustmentOverLimit", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM reconciliation_adjustments WHERE tenant_id = {b.Value}
            """).SingleAsync());
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM review_transitions"));
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("UPDATE review_transitions SET actor = actor"));
    }
}
