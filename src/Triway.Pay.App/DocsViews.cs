using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Triway.Pay.App;

public interface IApiContractSource
{
    byte[] Read();
}

public sealed class EmbeddedApiContractSource : IApiContractSource
{
    public byte[] Read()
    {
        using var stream = typeof(EmbeddedApiContractSource).Assembly
            .GetManifestResourceStream("Triway.Pay.App.openapi.json") ?? throw new FileNotFoundException();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}

public sealed record DocsView(ApiContract Contract, byte[] Bytes);

public sealed class DocsViews(IApiContractSource source, ILogger<DocsViews> logger) : AppViews(logger)
{
    public Task<DocsView?> LoadAsync(HttpContext http) =>
        ReadAsync<DocsView>(http, (_, _) =>
        {
            var bytes = source.Read();
            return Task.FromResult<DocsView?>(new(ApiContractParser.Parse(bytes), bytes));
        });
}
