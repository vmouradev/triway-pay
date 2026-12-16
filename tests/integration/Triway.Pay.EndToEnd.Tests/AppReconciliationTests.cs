using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Identity.LocalDev;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.Modules.Reconciliation.Application;

namespace Triway.Pay.EndToEnd.Tests;

public sealed partial class AppTests
{
    private const string Cases = "/app/reconciliation";

    [Fact]
    public Task ReconciliationRequiresReadScope() => WithApp(async (browser, _, _) =>
    {
        await using var db = new PaymentsDbContext(postgres.Options);
        try
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET roles = ARRAY['Admin']");
            await SignInAsync(browser);
            AssertAppHeaders(await browser.GetAsync(Cases), HttpStatusCode.Forbidden);
            AssertAppHeaders(await browser.GetAsync($"{Cases}/{Guid.NewGuid()}"), HttpStatusCode.Forbidden);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE user_membership SET roles = ARRAY['Viewer']");
        }
    }, platform: true);

    [Fact]
    public Task ReconciliationPagesOnlyTheSignedInTenantAndExplainsMatchingLimits() => WithApp(async (browser, _, app) =>
    {
        await SignInAsync(browser);
        Assert.Contains(Cases, await browser.GetStringAsync("/app/payments"));
        Assert.Contains("Nenhum caso", await browser.GetStringAsync(Cases));
        await using var db = new PaymentsDbContext(postgres.Options);
        var tenant = LocalAuthenticator.Tenant;
        var other = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id,status,plan) VALUES ({other},'Active','test')");
        var issuer = app.Services.GetRequiredService<ApiClientIssuer>();
        async Task<Guid> SeedAsync(Guid owner, string prefix, int count)
        {
            var actor = await issuer.IssueAsync(new TenantId(owner), [Scopes.ReconciliationWrite]);
            var csv = "version,provider,from,to,reference,date,currency,amount_minor,total_minor\n" +
                string.Join("\n", Enumerable.Range(1, count).Select(i =>
                    $"1,SIM,2026-01-01,2026-01-31,{prefix}{i},2026-01-02,BRL,-1234,{-1234 * count}"));
            var result = await app.Services.GetRequiredService<ImportStatement>().ExecuteAsync(
                owner, actor.Client.ClientId, Encoding.UTF8.GetBytes(csv), default);
            Assert.Equal(count, result.Value.CaseCount);
            return (await app.Services.GetRequiredService<IReconciliationStore>().ListAsync(owner, null, null, 1, default)).Single().Id;
        }

        var foreign = await SeedAsync(other, "FOREIGN", 1);
        var resolved = await SeedAsync(tenant, "LOCAL", 27);
        var reviewer = await issuer.IssueAsync(new TenantId(tenant), [Scopes.ReconciliationDecide]);
        Assert.Equal(DecisionOutcome.Resolved, await app.Services.GetRequiredService<DecideReviewCase>().ExecuteAsync(
            tenant, reviewer.Client.ClientId, resolved, new("Aprovado", "teste", 321, "BRL"), default));

        var response = await browser.GetAsync($"{Cases}?state=InReview&tenant_id={other}");
        AssertAppHeaders(response, HttpStatusCode.OK);
        var first = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        const string warning = "lista vazia de candidatos do ledger";
        Assert.Contains(warning, first);
        Assert.Contains("conciliação completa de ponta a ponta", first);
        Assert.Contains("<caption>", first);
        Assert.Contains("scope=\"col\"", first);
        Assert.Equal(25, Regex.Matches(first, "<tr>").Count - 1);
        Assert.DoesNotContain(resolved.ToString(), first);
        var next = Regex.Match(first, "href=\"([^\"]*cursor=[^\"]+)\"").Groups[1].Value;
        Assert.Contains("state=InReview", next);
        var last = await browser.GetStringAsync(next);
        Assert.Equal(1, Regex.Matches(last, "<tr>").Count - 1);
        Assert.DoesNotContain("FOREIGN", first + last);
        Assert.Contains("Recomece", await browser.GetStringAsync(next + "x"));
        Assert.Contains("Recomece", await browser.GetStringAsync(next.Replace("InReview", "Resolved")));
        var page = await browser.GetStringAsync(Cases + "?state=Resolved");
        Assert.Contains($"{Cases}/{resolved}", page);
        Assert.Contains("BRL 3,21", page);
        var detail = WebUtility.HtmlDecode(await browser.GetStringAsync($"{Cases}/{resolved}"));
        Assert.Contains(warning, detail);
        Assert.Contains("LOCAL", detail);
        Assert.Contains("BRL -12,34", detail);
        AssertAppHeaders(await browser.GetAsync($"{Cases}/{foreign}?tenant_id={other}"), HttpStatusCode.NotFound);
    });
}
