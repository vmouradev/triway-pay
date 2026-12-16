using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Triway.Pay.Lab;
using Triway.Pay.Lab.Scenarios;

namespace Triway.Pay.Lab.Tests;

public sealed class LabTests
{
    private const string Db = "Host=127.0.0.1;Port=1;Database=x;Username=u;Password=p";

    private static Func<string, string?> Env(params (string Key, string Value)[] values) =>
        key => values.Where(v => v.Key == key).Select(v => v.Value).FirstOrDefault();

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("http://10.0.0.5:5090")]
    [InlineData("https://api.triwaypay.example")]
    public void RefusesAnyTargetThatIsNotLoopback(string url) =>
        Assert.Throws<LabConfigurationException>(() =>
            LabOptions.FromEnvironment([], Env(("LAB_BASE_URL", url), ("LAB_DB_WRITE", Db))));

    [Fact]
    public void RefusesARemoteDatabase() =>
        Assert.Throws<LabConfigurationException>(() => LabOptions.FromEnvironment([],
            Env(("LAB_DB_WRITE", "Host=db.internal;Database=x;Username=u;Password=p"))));

    [Fact]
    public void RefusesARemoteReadOnlyDatabase() =>
        Assert.Throws<LabConfigurationException>(() => LabOptions.FromEnvironment([],
            Env(("LAB_DB_WRITE", Db), ("LAB_DB_READ", "Host=db.internal;Database=x;Username=u;Password=p"))));

    [Fact]
    public void AcceptsLoopbackAndRequiresTheWriteConnection()
    {
        var ok = LabOptions.FromEnvironment(["S1"], Env(("LAB_BASE_URL", "http://localhost:5090"), ("LAB_DB_WRITE", Db)));
        Assert.Equal(600, ok.AuthenticatedLimit);
        Assert.Throws<LabConfigurationException>(() => LabOptions.FromEnvironment([], Env()));
    }

    [Fact]
    public void EveryInvariantIsAReadOnlySelectWithAUniqueId()
    {
        Assert.Equal(InvariantVerifier.All.Count, InvariantVerifier.All.Select(i => i.Id).Distinct().Count());
        var forbidden = new Regex(@"\b(INSERT|UPDATE|DELETE|DROP|ALTER|TRUNCATE|CREATE|GRANT|COPY|CALL)\b", RegexOptions.IgnoreCase);
        foreach (var invariant in InvariantVerifier.All)
            foreach (var sql in new[] { invariant.Sql, invariant.InfoSql }.OfType<string>())
            {
                Assert.Matches(@"^\s*(SELECT|WITH)\b", sql);
                Assert.DoesNotMatch(forbidden, sql);
            }
    }

    private sealed class FakeRows(Func<string, IReadOnlyList<string>> answer) : IRowSource
    {
        public List<Guid[]?> Scopes { get; } = [];
        public Task<IReadOnlyList<string>> QueryAsync(string sql, Guid[]? tenants, Guid? arg, CancellationToken ct)
        {
            Scopes.Add(tenants);
            return Task.FromResult(answer(sql));
        }
    }

    [Fact]
    public async Task ReportsViolationsWithTruncatedEvidenceAndSurvivesQueryErrors()
    {
        var ids = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid().ToString()).ToList();
        var failing = InvariantVerifier.All[0].Sql;
        var rows = new FakeRows(sql => sql == failing ? ids : []);
        var results = await new InvariantVerifier(rows).VerifyAsync([Guid.NewGuid()], default);
        var first = results[0];
        Assert.False(first.Passed);
        Assert.Contains("8 violacao", first.Evidence);
        Assert.Contains(ids[0][..8] + "...", first.Evidence);
        Assert.DoesNotContain(ids[0], first.Evidence);
        Assert.EndsWith("...", first.Evidence);
        Assert.All(results.Skip(1), r => Assert.True(r.Passed));

        var broken = await new InvariantVerifier(new ThrowingRows()).VerifyAsync(null, default);
        Assert.All(broken, r => { Assert.False(r.Passed); Assert.StartsWith("erro:", r.Evidence); });
    }

    private sealed class ThrowingRows : IRowSource
    {
        public Task<IReadOnlyList<string>> QueryAsync(string sql, Guid[]? tenants, Guid? arg, CancellationToken ct) =>
            throw new InvalidOperationException("boom");
    }

    [Fact]
    public async Task UnscopedInvariantsLookAtTheWholeDatabase()
    {
        var rows = new FakeRows(_ => []);
        var tenant = Guid.NewGuid();
        await new InvariantVerifier(rows).VerifyAsync([tenant], default);
        var audit = Array.FindIndex(InvariantVerifier.All.ToArray(), i => !i.Scoped);
        Assert.Null(rows.Scopes[audit + 1]); // I5 tem 2 consultas (violacao + info); a de auditoria vem depois
        Assert.Equal([tenant], rows.Scopes[0]!);
    }

    private sealed class Scripted(string id, bool requiresPsp, Func<Recorder, Task> body) : ICenario
    {
        public string Id => id;
        public string Nome => "cenario " + id;
        public bool RequerPspLocal => requiresPsp;
        public Task ExecutarAsync(CenarioContexto ctx, Recorder r, CancellationToken ct) => body(r);
    }

    private static CenarioContexto Context(IRowSource? rows = null, HttpMessageHandler? handler = null) =>
        new(new HttpClient(handler ?? new Api()) { BaseAddress = new("http://127.0.0.1:1") }, new FakeProvisioner(),
            rows ?? new FakeRows(_ => []), LabOptions.FromEnvironment([], Env(("LAB_DB_WRITE", Db))));

    private sealed class FakeProvisioner : IProvisioner
    {
        public Task<(Guid ClientId, string Token)> IssueAsync(Guid tenant, string plan, IReadOnlyList<string> scopes, CancellationToken ct) =>
            Task.FromResult((Guid.NewGuid(), "tpk_fake_secret-do-not-print"));
    }

    [Fact]
    public async Task RunnerPassesWhenEverythingHoldsAndFailsOnAnyBrokenCheckOrInvariant()
    {
        var pass = new Scripted("A", false, r => { r.Check("ok", true); return Task.CompletedTask; });
        var fail = new Scripted("B", false, r => { r.Check("quebrado", false, "evidencia"); return Task.CompletedTask; });
        var crash = new Scripted("C", false, _ => throw new InvalidOperationException("falhou"));

        var clean = await new LabRunner(new InvariantVerifier(new FakeRows(_ => []))).RunAsync([pass], () => Context(), false, default);
        Assert.Equal(0, clean.ExitCode);

        var mixed = await new LabRunner(new InvariantVerifier(new FakeRows(_ => []))).RunAsync([pass, fail, crash], () => Context(), false, default);
        Assert.Equal(1, mixed.ExitCode);
        Assert.Equal([true, false, false], mixed.Scenarios.Select(s => s.Passed));
        Assert.Contains("[FAIL] B", mixed.Render());
        Assert.Contains("quebrado | evidencia", mixed.Render());
        Assert.Contains("InvalidOperationException: falhou", mixed.Render());

        var dirty = await new LabRunner(new InvariantVerifier(new FakeRows(sql => sql == InvariantVerifier.All[2].Sql ? ["pay-1"] : [])))
            .RunAsync([pass], () => Context(), false, default);
        Assert.Equal(1, dirty.ExitCode);
        Assert.Contains("FAIL invariante I3", dirty.Render());
    }

    [Fact]
    public async Task ScenariosThatNeedTheLocalPspAreSkippedExplicitlyWithoutFailing()
    {
        var needs = new Scripted("P", true, _ => throw new InvalidOperationException("nao deveria rodar"));
        var report = await new LabRunner(new InvariantVerifier(new FakeRows(_ => []))).RunAsync([needs], () => Context(), false, default);
        Assert.Equal(0, report.ExitCode);
        Assert.Contains("[SKIP] P", report.Render());
    }

    // API em memória: um lojista, idempotência correta (ou quebrada) para S1.
    private sealed class Api(bool broken = false) : HttpMessageHandler
    {
        private readonly Dictionary<string, (string Body, Guid Id)> _keys = [];
        private readonly List<Guid> _payments = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.PathAndQuery;
            if (request.Method == HttpMethod.Post && path == "/v1/payments")
            {
                var key = request.Headers.GetValues("Idempotency-Key").Single();
                var body = await request.Content!.ReadAsStringAsync(ct);
                lock (_keys)
                {
                    if (!broken && _keys.TryGetValue(key, out var seen))
                        return seen.Body == body ? Json(202, new { id = seen.Id }) : new(HttpStatusCode.Conflict);
                    var id = Guid.NewGuid();
                    _keys[key] = (body, id);
                    _payments.Add(id);
                    return Json(202, new { id });
                }
            }
            if (path.StartsWith("/v1/payments"))
                lock (_keys)
                    return Json(200, new { items = _payments.Select(id => new { id }) });
            return new(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(int status, object value) =>
            new((HttpStatusCode)status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    }

    [Fact]
    public async Task S1PassesAgainstACorrectApiAndFailsAgainstOneThatDuplicates()
    {
        var good = new Recorder();
        await new S1IdempotenciaConcorrente().ExecutarAsync(Context(handler: new Api()), good, default);
        Assert.All(good.Checks, c => Assert.True(c.Passed, c.Name + " " + c.Evidence));

        var bad = new Recorder();
        await new S1IdempotenciaConcorrente().ExecutarAsync(Context(handler: new Api(broken: true)), bad, default);
        Assert.Contains(bad.Checks, c => !c.Passed && c.Name.Contains("unico id"));
        Assert.Contains(bad.Checks, c => !c.Passed && c.Name.Contains("exatamente 1 pagamento"));
    }

    [Fact]
    public async Task TheReportNeverContainsTheCredentialToken()
    {
        var scenario = new Scripted("T", false, async r =>
        {
            var ctx = Context();
            var caller = await ctx.NewMerchantAsync(default);
            r.Check("usa credencial", caller.Tenant != Guid.Empty);
        });
        var report = await new LabRunner(new InvariantVerifier(new FakeRows(_ => []))).RunAsync([scenario], () => Context(), false, default);
        Assert.DoesNotContain("secret-do-not-print", report.Render());
        Assert.DoesNotContain("tpk_", report.Render());
    }

    [Fact]
    public void TheRegistryListsTheSixScenariosWithUniqueIdsAndTheLocalPspOnesFlagged()
    {
        Assert.Equal(["S1", "S2", "S3", "S4", "S5", "S6"], CenarioRegistry.All.Select(s => s.Id));
        Assert.Equal(["S2", "S3"], CenarioRegistry.All.Where(s => s.RequerPspLocal).Select(s => s.Id));
    }
}
