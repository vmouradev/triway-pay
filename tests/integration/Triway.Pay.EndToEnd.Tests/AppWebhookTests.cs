using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.LocalDev;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.EndToEnd.Tests;

public sealed partial class AppTests
{
    private const string Hooks = "/app/webhooks";

    [Fact]
    public Task WebhooksRequireReadScopeOnBothRoutes() => WithApp(async (browser, _, _) =>
    {
        AssertAppHeaders(await browser.GetAsync(Hooks), HttpStatusCode.Unauthorized);
        await SignInAsync(browser);
        await using var db = new PaymentsDbContext(postgres.Options);
        try
        {
            foreach (var role in new[] { "Viewer", "Operator" })
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE user_membership SET roles = ARRAY[{role}]");
                Assert.DoesNotContain(Hooks, await browser.GetStringAsync("/app/payments"));
                AssertAppHeaders(await browser.GetAsync(Hooks), HttpStatusCode.Forbidden);
                AssertAppHeaders(await browser.GetAsync($"{Hooks}/{Guid.NewGuid()}"), HttpStatusCode.Forbidden);
            }
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET roles = ARRAY['Viewer']");
        }
    });

    private static async Task SignInAsync(HttpClient browser)
    {
        browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await browser.GetStringAsync("/app/login"));
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/app/login", null)).StatusCode);
        browser.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
    }

    [Fact]
    public Task WebhooksRenderOnlySafeTenantDataAndPageDeliveries() => WithApp(async (browser, _, _) =>
    {
        await SignInAsync(browser);
        await using var db = new PaymentsDbContext(postgres.Options);
        var tenant = LocalAuthenticator.Tenant;
        var other = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var id = Guid.NewGuid();
        var active = Guid.NewGuid();
        var url = "https://private-user:private-pass@receiver.example/hook/<script>?private-query#private-fragment";
        try
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET roles = ARRAY['Admin']");
            Assert.Contains(Hooks, await browser.GetStringAsync("/app/payments"));
            Assert.Contains("Nenhum endpoint", await browser.GetStringAsync(Hooks));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tenants (id,status,plan) VALUES ({other},'Active','test');
                INSERT INTO webhook_endpoints (tenant_id,id,url,event_types,enabled,created_at) VALUES
                  ({other},{foreign},'https://foreign.example/',ARRAY['ForeignEvent'],true,now()),
                  ({tenant},{active},'https://active.example/',ARRAY['PaymentCaptured'],true,now());
                INSERT INTO webhook_endpoints (tenant_id,id,url,event_types,enabled,created_at,disabled_at,
                    disabled_reason,failure_streak_count,failure_streak_started_at)
                VALUES ({tenant},{id},{url},ARRAY['RefundConfirmed'],false,'2026-01-01','2026-01-10 12:00Z',
                    'ConsecutiveFailures',10,'2026-01-02');
                INSERT INTO webhook_endpoint_secrets (tenant_id,endpoint_id,key_id,ciphertext,nonce,tag,wrapped_dek,kek_id,created_at)
                VALUES ({tenant},{id},'private-kid',rpad('private-secret',32,'x')::bytea,
                    repeat('x',12)::bytea,repeat('x',16)::bytea,repeat('x',33)::bytea,'private-kek',now());
                INSERT INTO webhook_deliveries (tenant_id,id,endpoint_id,event_id,destination_url,body,state,
                    attempts,next_attempt_at,last_result,created_at,updated_at)
                SELECT {tenant},gen_random_uuid(),{id},'private-event-' || n,{url},'private-payload'::bytea,
                    'Pending',2,'2099-01-01 10:00Z','RetryableFailure',now(),now() FROM generate_series(1,26) n;
                """);
            var list = await Read(Hooks + "?tenant_id=" + other);
            Assert.DoesNotContain("Reativar endpoint", list);
            Assert.Contains("aria-current=\"page\"", list);
            Assert.Contains(">ATIVO<", list);
            Assert.Contains($"{Hooks}/{id}", list);
            Assert.Contains("Nenhuma entrega", await browser.GetStringAsync($"{Hooks}/{active}"));
            var detail = await Read($"{Hooks}/{id}?tenant_id={other}");
            var action = $"{Hooks}/{id}/enable";
            var form = Regex.Match(detail, $"<form method=\"post\" action=\"{action}\">(.*?)</form>", RegexOptions.Singleline).Groups[1].Value;
            Assert.Contains("Reativar endpoint", form);
            var token = Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            Assert.NotEmpty(token);
            Assert.Contains("Pendente", detail);
            Assert.Contains("Falha temporária", WebUtility.HtmlDecode(detail));
            Assert.Contains("01/01/2099 10:00 UTC", detail);
            Assert.Contains(">2</td>", detail);
            Assert.Equal(25, Regex.Matches(detail, "<tr>").Count - 1);
            var next = WebUtility.HtmlDecode(Regex.Match(detail, "href=\"([^\"]*cursor=[^\"]+)\"").Groups[1].Value);
            Assert.StartsWith($"{Hooks}/{id}?cursor=", next);
            var last = await Read(next);
            Assert.Equal(1, Regex.Matches(last, "<tr>").Count - 1);
            Assert.DoesNotContain("cursor=", last);
            Assert.Contains("Recomece", await browser.GetStringAsync(next + "x"));

            async Task<string> Read(string path)
            {
                var response = await browser.GetAsync(path);
                AssertAppHeaders(response, HttpStatusCode.OK);
                var html = await response.Content.ReadAsStringAsync();
                Assert.Contains("https://receiver.example/hook/%3Cscript%3E", html);
                Assert.Contains("RefundConfirmed", html);
                Assert.Contains("DESATIVADO", html);
                Assert.Contains("10/01/2026 12:00 UTC", html);
                Assert.Contains("Falhas consecutivas", html);
                Assert.Contains("<caption>", html);
                Assert.Contains("scope=\"col\"", html);
                Assert.Contains("href=\"#main\"", html);
                foreach (var marker in new[] { "private-", "<script", "foreign.example", "ForeignEvent", foreign.ToString() })
                    Assert.DoesNotContain(marker, html);
                return html;
            }

            async Task<string> Missing(Guid endpoint)
            {
                var response = await browser.GetAsync($"{Hooks}/{endpoint}?tenant_id={other}");
                AssertAppHeaders(response, HttpStatusCode.NotFound);
                return Regex.Replace(await response.Content.ReadAsStringAsync(), "(name=\"__RequestVerificationToken\" value=\")[^\"]+\"", "$1\"");
            }
            var neutral = await Missing(foreign);
            Assert.Contains("Endpoint não encontrado", WebUtility.HtmlDecode(neutral));
            Assert.Equal(neutral, await Missing(Guid.NewGuid()));

            using var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });
            var enabled = await browser.PostAsync(action, body);
            AssertAppHeaders(enabled, HttpStatusCode.OK);
            var updated = WebUtility.HtmlDecode(await enabled.Content.ReadAsStringAsync());
            Assert.Contains("role=\"status\">O endpoint está ativo.", updated);
            Assert.DoesNotContain("Reativar endpoint", updated);

            await db.Database.ExecuteSqlRawAsync("ALTER TABLE webhook_deliveries RENAME TO deliveries_offline");
            try
            {
                var failure = await browser.GetAsync($"{Hooks}/{id}");
                AssertAppHeaders(failure, HttpStatusCode.ServiceUnavailable);
                Assert.Contains("Referência", WebUtility.HtmlDecode(await failure.Content.ReadAsStringAsync()));
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE deliveries_offline RENAME TO webhook_deliveries");
            }
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET roles = ARRAY['Viewer']");
        }
    });
}
