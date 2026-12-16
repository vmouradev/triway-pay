using System.Net;
using System.Text.Json;
using Triway.Pay.App;

namespace Triway.Pay.EndToEnd.Tests;

public sealed partial class AppTests
{
    private sealed class BrokenContract(bool missing) : IApiContractSource
    {
        public byte[] Read() => missing ? throw new FileNotFoundException() : "{"u8.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task DocsUnavailableForMissingOrInvalidContract(bool missing) => WithApp(async (browser, _, _) =>
    {
        browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await browser.GetStringAsync("/app/login"));
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/app/login", null)).StatusCode);
        using var page = await browser.GetAsync("/app/docs");
        AssertAppHeaders(page, HttpStatusCode.ServiceUnavailable);
        Assert.Contains("Consulta indisponível", WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync()));
        AssertAppHeaders(await browser.GetAsync("/app/docs/openapi.json"), HttpStatusCode.ServiceUnavailable);
    }, contract: new BrokenContract(missing));

    [Fact]
    public Task DocsAndDownloadRequireAppLoginAndServeTheEmbeddedContract() => WithApp(async (browser, _, _) =>
    {
        const string page = "/app/docs";
        const string download = "/app/docs/openapi.json";
        foreach (var path in new[] { page, download })
            AssertAppHeaders(await browser.GetAsync(path), HttpStatusCode.Unauthorized);

        browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await browser.GetStringAsync("/app/login"));
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/app/login", null)).StatusCode);
        Assert.Contains("href=\"/app/docs\"", await browser.GetStringAsync("/app/payments"));
        using var response = await browser.GetAsync(page);
        AssertAppHeaders(response, HttpStatusCode.OK);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        foreach (var marker in new[] { "Triway Pay API", "v1", "<caption>", "scope=\"col\"", "<td>GET</td>",
            "/v1/payments", "Listar pagamentos", "payments:read", "href=\"/app/docs/openapi.json\"" })
            Assert.Contains(marker, html);

        using var file = await browser.GetAsync(download);
        AssertAppHeaders(file, HttpStatusCode.OK);
        Assert.Equal("application/json", file.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition?.DispositionType);
        var bytes = await file.Content.ReadAsByteArrayAsync();
        using var json = JsonDocument.Parse(bytes);
        Assert.True(json.RootElement.GetProperty("paths").GetProperty("/v1/payments").TryGetProperty("get", out _));
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Triway.Pay.sln")))
            root = root.Parent ?? throw new DirectoryNotFoundException();
        Assert.Equal(File.ReadAllBytes(Path.Combine(root.FullName, "docs/api/openapi.json")), bytes);
    }, followRedirects: false);
}
