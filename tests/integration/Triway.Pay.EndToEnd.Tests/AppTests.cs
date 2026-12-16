using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Triway.Pay.App;
using Triway.Pay.Host;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.EndToEnd.Tests;

[Collection("Host environment")]
public sealed partial class AppTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private WebApplicationBuilder Builder(string environment)
    {
        using var db = new PaymentsDbContext(postgres.Options);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Configuration["ConnectionStrings:Payments"] = db.Database.GetConnectionString();
        builder.Configuration["Psp:Mode"] = "Fake";
        builder.Configuration["App:LocalDev"] = "true";
        return builder;
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void LocalLoginHasItsOwnStartupGuard(string environment)
    {
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(Builder(environment)));
        Assert.Contains("App:LocalDev", error.Message);
    }

    [Fact]
    public async Task LocalLoginRequiresExplicitOptIn()
    {
        var builder = Builder("Development");
        builder.Configuration["App:LocalDev"] = null;
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = HostComposition.Build(builder);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/app/login")).StatusCode);
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/app/payments")).StatusCode);
    }

    [Theory]
    [InlineData("JPY", 1234, "JPY 1.234")]
    [InlineData("BRL", -1234, "BRL -12,34")]
    [InlineData("BRL", 0, "BRL 0,00")]
    [InlineData("BHD", 5, "BHD 0,005")]
    [InlineData("ZZZ", 1234, "ZZZ 1234 (unidades mínimas)")]
    public void AmountUsesCurrencyScale(string currency, long minor, string expected) =>
        Assert.Equal(expected, PaymentViews.Amount(minor, currency));

    private static void AssertAppHeaders(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("default-src 'none'; script-src 'none'; style-src 'unsafe-inline'; img-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'",
            Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Theory]
    [InlineData("triway-pay-logo.png")]
    [InlineData("triway-pay-mark.png")]
    public Task BrandImagesAreServedAnonymouslyWithAppHeaders(string name) => WithApp(async (browser, _, _) =>
    {
        var response = await browser.GetAsync($"/app/assets/{name}");
        AssertAppHeaders(response, HttpStatusCode.OK);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, (await response.Content.ReadAsByteArrayAsync()).Take(4));
    }, followRedirects: false);

    [Theory]
    [InlineData("missing.png")]
    [InlineData("..%2Fappsettings.json")]
    public Task OnlyListedBrandImagesAreServed(string name) => WithApp(async (browser, _, _) =>
        AssertAppHeaders(await browser.GetAsync($"/app/assets/{name}"), HttpStatusCode.NotFound), followRedirects: false);

    [Fact]
    public Task HeadersAreScopedToAppIncludingChallengesAndMissingRoutes() => WithApp(async (browser, _, _) =>
    {
        foreach (var path in new[] { "/v1/payments", "/application" })
        {
            var response = await browser.GetAsync(path);
            // ADR-032: fora do app valem os cabeçalhos da API JSON, sem a CSP do app nem o no-store dele.
            Assert.Equal("default-src 'none'; frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
            Assert.False(response.Headers.Contains("Cache-Control"));
        }
        AssertAppHeaders(await browser.GetAsync("/app/missing"), HttpStatusCode.NotFound);
        AssertAppHeaders(await browser.GetAsync("/app/payments"), HttpStatusCode.Unauthorized);
        browser.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        var root = await browser.GetAsync("/app");
        AssertAppHeaders(root, HttpStatusCode.Redirect);
        Assert.Equal("/app/login", root.Headers.Location?.OriginalString);
        var redirect = await browser.GetAsync("/app/payments?returnUrl=https://example.invalid");
        AssertAppHeaders(redirect, HttpStatusCode.Redirect);
        Assert.Equal("/app/login", redirect.Headers.Location?.OriginalString);
    }, followRedirects: false);

    [Fact]
    public Task LocalNavigationPostsLogoutWithAntiforgery() => WithApp(async (browser, _, _) =>
    {
        browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await browser.GetStringAsync("/app/login"));
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/app/login", null)).StatusCode);
        browser.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var html = await browser.GetStringAsync("/app/payments");
        Assert.Contains("href=\"/app/payments\" aria-current=\"page\"", html);
        var logout = Regex.Match(html, "<form method=\"post\" action=\"/app/logout\">(.*?)</form>", RegexOptions.Singleline).Value;
        Assert.Contains(">Sair</button>", logout);
        var token = Regex.Match(logout, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });
        var result = await browser.PostAsync("/app/logout", form);
        AssertAppHeaders(result, HttpStatusCode.Redirect);
        Assert.Equal("/app/login", result.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/app/payments")).StatusCode);
    }, followRedirects: false);

    [Fact]
    public Task PaymentPagesArePrivateAndTenantScoped() => WithApp(async (browser, service, app) =>
    {
        const string list = "/app/payments";
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(list)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/app")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync($"{list}/{Guid.NewGuid()}")).StatusCode);
        browser.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        var login = await browser.GetStringAsync("/app/login");
        Assert.Contains("Entrar", login);
        var token = Regex.Match(login, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });
        var signedIn = await browser.PostAsync("/app/login", form);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.Equal(list, signedIn.RequestMessage!.RequestUri!.AbsolutePath);

        await using var db = new PaymentsDbContext(postgres.Options);
        var tenant = await db.Database.SqlQueryRaw<Guid>("SELECT tenant_id AS \"Value\" FROM user_membership").SingleAsync();
        var other = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var empty = WebUtility.HtmlDecode(await browser.GetStringAsync("/app"));
        Assert.Contains("Nenhum pagamento ainda", empty);
        Assert.Contains("Atualizado em", empty);
        Assert.Contains(" UTC", empty);
        var unknown = Guid.NewGuid();
        var pending = Guid.NewGuid();
        var account = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id,status,plan) VALUES ({other},'Active','test');
            INSERT INTO payments (tenant_id,id,amount_minor,currency,state,version,merchant_ref,created_at) VALUES
              ({tenant},{unknown},1234,'BRL','Unknown',2,'<script>alert(1)</script>','2026-01-02 10:00Z'),
              ({tenant},{pending},555,'BRL','Pending',2,NULL,'2026-01-02 09:00Z'),
              ({other},{foreign},111,'BRL','Pending',2,NULL,'2026-01-03 10:00Z');
            INSERT INTO payment_transitions (tenant_id,payment_id,version,"from","to",source,reason,occurred_at,event_id)
              VALUES ({tenant},{unknown},2,'Processing','Unknown','private-source','private-reason','2026-01-02 10:01Z',{Guid.NewGuid()});
            INSERT INTO payment_attempts (tenant_id,id,payment_id,provider_account_id,provider_ref,state,operation_key,created_at,updated_at)
              VALUES ({tenant},{Guid.NewGuid()},{unknown},{account},'private-provider-ref','Unknown','private-operation',now(),now());
            INSERT INTO payments (tenant_id,id,amount_minor,currency,state,version,created_at)
              SELECT {tenant},gen_random_uuid(),100,'BRL','Created',0,'2025-01-01 00:00Z' FROM generate_series(1,26);
            """);
        var issued = await app.Services.GetRequiredService<ApiClientIssuer>().IssueAsync(new TenantId(tenant), [Scopes.PaymentsRead]);
        service.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issued.TakeToken());
        Assert.Equal(HttpStatusCode.Unauthorized, (await service.GetAsync(list)).StatusCode);

        var response = await browser.GetAsync($"/app?tenant_id={other}");
        AssertAppHeaders(response, HttpStatusCode.OK);
        var overview = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("href=\"/app\" aria-current=\"page\"", overview);
        Assert.Contains("Visão geral", overview);
        Assert.Contains("Resultado incerto", overview);
        Assert.Contains("/app/payments?state=Unknown", overview);
        Assert.Contains("/app/payments?state=Pending", overview);
        Assert.Contains("<td>26</td>", overview);
        Assert.Contains("<td>0</td>", overview);
        var html = await browser.GetStringAsync($"{list}?tenant_id={other}");
        foreach (var marker in new[] { "href=\"#main\"", "<main", "<caption", "<label", "scope=\"col\"", unknown.ToString(),
                     pending.ToString() })
            Assert.Contains(marker, WebUtility.HtmlDecode(html));
        const string warning = "não repita a cobrança";
        var rows = Regex.Matches(WebUtility.HtmlDecode(html), "<tr>.*?</tr>", RegexOptions.Singleline);
        var uncertainRow = Assert.Single(rows, row => row.Value.Contains(unknown.ToString())).Value;
        Assert.Contains("Resultado incerto", uncertainRow);
        Assert.Contains(warning, uncertainRow);
        Assert.Single(rows, row => row.Value.Contains(warning));
        Assert.Contains("Pendente", Assert.Single(rows, row => row.Value.Contains(pending.ToString())).Value);
        Assert.DoesNotContain(foreign.ToString(), html);
        var filtered = await browser.GetStringAsync(list + "?state=Pending");
        Assert.Contains(pending.ToString(), filtered);
        Assert.DoesNotContain(unknown.ToString(), filtered);
        Assert.DoesNotContain(foreign.ToString(), filtered);
        Assert.Contains("Nenhum pagamento", await browser.GetStringAsync(list + "?state=Expired"));
        Assert.Contains("Filtro inválido", WebUtility.HtmlDecode(await browser.GetStringAsync(list + "?state=999")));
        var first = await browser.GetStringAsync(list + "?state=Created");
        Assert.Equal(25, Regex.Matches(first, "<tr>").Count - 1);
        var next = WebUtility.HtmlDecode(Regex.Match(first, "href=\"([^\"]*cursor=[^\"]+)\"").Groups[1].Value);
        Assert.Contains("state=Created", next);
        var last = await browser.GetStringAsync(next);
        Assert.Equal(1, Regex.Matches(last, "<tr>").Count - 1);
        Assert.DoesNotContain("cursor=", last);
        Assert.Contains("Recomece", await browser.GetStringAsync(next + "x"));

        var detail = await browser.GetStringAsync($"{list}/{unknown}");
        Assert.Contains("Resultado incerto", WebUtility.HtmlDecode(detail));
        Assert.Contains(warning, WebUtility.HtmlDecode(detail));
        var pendingDetail = WebUtility.HtmlDecode(await browser.GetStringAsync($"{list}/{pending}"));
        Assert.Contains("Pendente", pendingDetail);
        Assert.DoesNotContain(warning, pendingDetail);
        Assert.Contains("BRL 12,34", detail);
        Assert.Contains("02/01/2026 10:00 UTC", detail);
        Assert.Contains("02/01/2026 10:01 UTC", detail);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", detail);
        foreach (var marker in new[] { "<script", account.ToString(), "private-provider-ref", "private-operation", "private-source", "private-reason" })
            Assert.DoesNotContain(marker, html + detail);
        async Task<string> Missing(Guid id)
        {
            var missing = await browser.GetAsync($"{list}/{id}?tenant_id={other}");
            AssertAppHeaders(missing, HttpStatusCode.NotFound);
            var page = await missing.Content.ReadAsStringAsync();
            return Regex.Replace(page, "(name=\"__RequestVerificationToken\" value=\")[^\"]+\"", "$1\"");
        }
        var neutral = await Missing(foreign);
        Assert.Contains("Pagamento não encontrado", WebUtility.HtmlDecode(neutral));
        Assert.Equal(neutral, await Missing(Guid.NewGuid()));

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id,id,amount_minor,currency,state,version) VALUES
              ({tenant},gen_random_uuid(),321,'BRL','Captured',2),
              ({other},gen_random_uuid(),987,'USD','Captured',2);
            """);
        var totals = await browser.GetStringAsync($"/app?tenant_id={other}");
        Assert.Contains("BRL 3,21", totals);
        Assert.DoesNotContain("USD", totals);

        await db.Database.ExecuteSqlRawAsync("ALTER TABLE payments RENAME TO payments_offline");
        try
        {
            var unavailable = await browser.GetAsync("/app");
            AssertAppHeaders(unavailable, HttpStatusCode.ServiceUnavailable);
            Assert.Contains("Consulta indisponível", WebUtility.HtmlDecode(await unavailable.Content.ReadAsStringAsync()));
            var failure = await browser.GetAsync(list);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failure.StatusCode);
            var message = await failure.Content.ReadAsStringAsync();
            Assert.Contains("Referência", WebUtility.HtmlDecode(message));
            Assert.DoesNotContain("Postgres", message);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE payments_offline RENAME TO payments");
        }
    });

    [Fact]
    public Task OperationsOnlySessionCannotReadPayments() => WithApp(async (browser, _, _) =>
    {
        await using var db = new PaymentsDbContext(postgres.Options);
        try
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET roles = ARRAY['Admin']");
            browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await browser.GetStringAsync("/app/login"));
            Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/app/login", null)).StatusCode);
            AssertAppHeaders(await browser.GetAsync("/app"), HttpStatusCode.Forbidden);
            Assert.DoesNotContain("href=\"/app\"", await browser.GetStringAsync("/app/docs"));
            AssertAppHeaders(await browser.GetAsync("/app/payments"), HttpStatusCode.Forbidden);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"/app/payments/{Guid.NewGuid()}")).StatusCode);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET roles = ARRAY['Viewer']");
        }
    }, platform: true, followRedirects: false);

    private sealed class LedgerTestClaims : IClaimsTransformation
    {
        public bool Enabled { get; set; }

        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            if (Enabled && principal.Identity is ClaimsIdentity { AuthenticationType: "AppCookie" } identity)
                identity.AddClaim(new("scope", Scopes.LedgerRead));
            return Task.FromResult(principal);
        }
    }

    [Fact]
    public async Task LedgerRequiresScopeAndIsolatesAppAndApiReads()
    {
        var claims = new LedgerTestClaims();
        await WithApp(async (browser, service, app) =>
        {
            const string list = "/app/ledger";
            const string api = "/v1/ledger/journals";
            var tenant = Modules.Identity.LocalDev.LocalAuthenticator.Tenant;
            var other = Guid.NewGuid();
            await using var db = new PaymentsDbContext(postgres.Options);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tenants (id,status,plan) VALUES ({other},'Active','test');
                INSERT INTO ledger_accounts (tenant_id,id,currency,account_type)
                SELECT t.id,a.id,'BRL',a.kind FROM tenants t
                CROSS JOIN (VALUES ('Receber','Asset'),('Vendas','Revenue')) a(id,kind)
                WHERE t.id IN ({tenant},{other});
                INSERT INTO journals (tenant_id,id,source_event_id,currency,posted_at)
                SELECT {tenant},gen_random_uuid(),gen_random_uuid(),'BRL',now() FROM generate_series(1,26)
                UNION ALL SELECT {other},gen_random_uuid(),gen_random_uuid(),'BRL',now();
                INSERT INTO ledger_entries (tenant_id,journal_id,account_id,currency,side,amount_minor)
                SELECT j.tenant_id,j.id,a.id,'BRL',a.side,1234 FROM journals j
                CROSS JOIN (VALUES ('Receber','Debit'),('Vendas','Credit')) a(id,side)
                WHERE j.tenant_id IN ({tenant},{other});
                """);
            var foreign = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM journals WHERE tenant_id={other}").SingleAsync();
            async Task Problem(string path, HttpStatusCode code)
            {
                using var response = await service.GetAsync(path);
                Assert.Equal(code, response.StatusCode);
                Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            }
            async Task Authorize(string scope)
            {
                var issued = await app.Services.GetRequiredService<ApiClientIssuer>().IssueAsync(new(tenant), [scope]);
                service.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issued.TakeToken());
            }
            await Problem(api, HttpStatusCode.Unauthorized);
            await Problem($"{api}/{foreign}", HttpStatusCode.Unauthorized);
            await Authorize(Scopes.PaymentsRead);
            await Problem(api, HttpStatusCode.Forbidden);
            await Problem($"{api}/{foreign}", HttpStatusCode.Forbidden);
            await Authorize(Scopes.LedgerRead);
            await Problem($"{api}/{foreign}?tenant_id={other}", HttpStatusCode.NotFound);
            await Problem($"{api}?cursor=bad", HttpStatusCode.BadRequest);
            await Problem($"{api}?limit=101", HttpStatusCode.BadRequest);
            using var page = JsonDocument.Parse(await service.GetStringAsync($"{api}?limit=1"));
            var id = Assert.Single(page.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
            Assert.NotNull(page.RootElement.GetProperty("nextCursor").GetString());
            using var detail = JsonDocument.Parse(await service.GetStringAsync($"{api}/{id}"));
            var entries = detail.RootElement.GetProperty("entries");
            Assert.Equal(2, entries.GetArrayLength());
            Assert.Equal(1234, entries[0].GetProperty("amountMinor").GetInt64());
            Assert.Equal("debit", entries[0].GetProperty("side").GetString());

            browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await browser.GetStringAsync("/app/login"));
            Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/app/login", null)).StatusCode);
            AssertAppHeaders(await browser.GetAsync(list), HttpStatusCode.Forbidden);
            AssertAppHeaders(await browser.GetAsync($"{list}/{id}"), HttpStatusCode.Forbidden);
            Assert.DoesNotContain(list, await browser.GetStringAsync("/app/payments"));
            claims.Enabled = true;
            var html = await browser.GetStringAsync($"{list}?tenant_id={other}");
            Assert.DoesNotContain(foreign.ToString(), html);
            Assert.Contains($"href=\"{list}/{id}\"", html);
            var next = Regex.Match(html, "rel=\"next\" href=\"([^\"]+)\"").Groups[1].Value;
            Assert.StartsWith("/app/ledger?cursor=", next);
            Assert.DoesNotContain(id.ToString(), await browser.GetStringAsync(next));
            var journal = WebUtility.HtmlDecode(await browser.GetStringAsync($"{list}/{id}"));
            foreach (var marker in new[] { "<caption", "scope=\"col\"", "Receber", "Vendas", "BRL 12,34", "Equilibrado" })
                Assert.Contains(marker, journal);
            AssertAppHeaders(await browser.GetAsync($"{list}/{foreign}"), HttpStatusCode.NotFound);
        }, ledgerClaims: claims);
    }

    private async Task WithApp(Func<HttpClient, HttpClient, WebApplication, Task> test, bool platform = false,
        bool followRedirects = true, LedgerTestClaims? ledgerClaims = null, IApiContractSource? contract = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        // Windows SChannel needs a key container for the Kestrel server certificate.
        using var cert = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
        var builder = Builder("Development");
        if (contract is not null)
            builder.Services.AddSingleton(contract);
        if (ledgerClaims is not null)
            builder.Services.AddSingleton<IClaimsTransformation>(ledgerClaims);
        if (platform)
            builder.Configuration["Operations:PlatformTenantId"] = Modules.Identity.LocalDev.LocalAuthenticator.Tenant.ToString();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(cert)));
        await using var app = HostComposition.Build(builder);
        app.MapGet("/probe", (HttpContext context) => context.User.FindFirst("tenant_id")!.Value
            + "/" + string.Join(",", context.User.FindAll("scope").Select(c => c.Value).Order(StringComparer.Ordinal))).RequireAuthorization("AppUser");
        await app.StartAsync();
        HttpClient Client() => new(new HttpClientHandler
        {
            AllowAutoRedirect = followRedirects,
            ServerCertificateCustomValidationCallback = (_, presented, _, _) => cert.Equals(presented)
        }) { BaseAddress = new Uri(app.Urls.Single()) };
        using var browser = Client();
        using var service = Client();
        await test(browser, service, app);
    }

    [Fact]
    public Task AppEnforcesCsrfSchemeSeparationAndLiveMembership() => WithApp(async (browser, service, app) =>
    {
        const string login = "/app/login";
        const string logout = "/app/logout";
        const string csrf = "X-CSRF-TOKEN";
        var api = $"/v1/payments/{Guid.NewGuid()}";
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync(login, null)).StatusCode);
        browser.DefaultRequestHeaders.Add(csrf, await browser.GetStringAsync(login));
        var signedIn = await browser.PostAsync(login, null);
        Assert.Equal(HttpStatusCode.NoContent, signedIn.StatusCode);
        var cookie = Assert.Single(signedIn.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Host-App="));
        foreach (var attribute in new[] { "httponly", "secure", "samesite=strict" })
            Assert.Contains(attribute, cookie, StringComparison.OrdinalIgnoreCase);
        browser.DefaultRequestHeaders.Remove(csrf);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(api)).StatusCode);
        await using var db = new PaymentsDbContext(postgres.Options);
        var tenant = await db.Database.SqlQueryRaw<Guid>("SELECT tenant_id AS \"Value\" FROM user_membership").SingleAsync();
        Assert.Equal($"{tenant}/payments:read,reconciliation:read", await browser.GetStringAsync("/probe"));
        await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET roles = ARRAY['Operator']");
        Assert.Equal($"{tenant}/ledger:read,payments:read,payments:write,reconciliation:read,reconciliation:write",
            await browser.GetStringAsync("/probe"));
        await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET roles = ARRAY['Viewer']");
        Assert.Equal($"{tenant}/payments:read,reconciliation:read", await browser.GetStringAsync("/probe"));
        var issued = await app.Services.GetRequiredService<ApiClientIssuer>().IssueAsync(new TenantId(tenant), [Scopes.PaymentsRead]);
        service.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issued.TakeToken());
        Assert.Equal(HttpStatusCode.NotFound, (await service.GetAsync(api)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await service.PostAsync(logout, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync(logout, null)).StatusCode);
        browser.DefaultRequestHeaders.Add(csrf, await browser.GetStringAsync(logout));
        await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET status = 'Disabled'");
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/probe")).StatusCode);
        await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET status = 'Active'");
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tenants SET status = 'Suspended' WHERE id = {tenant}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/probe")).StatusCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tenants SET status = 'Active' WHERE id = {tenant}");
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync(logout, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/probe")).StatusCode);
    });
}
