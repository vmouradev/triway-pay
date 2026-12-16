using System.Text.Json;

namespace Triway.Pay.App;

public sealed record ApiOperation(string Method, string Path, string Summary, string? RequiredScope);

public sealed record ApiContract(string Title, string Version, IReadOnlyList<ApiOperation> Operations);

public static class ApiContractParser
{
    public static ApiContract Parse(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        var info = RequiredObject(document.RootElement, "info");
        var paths = RequiredObject(document.RootElement, "paths");
        var operations = new List<ApiOperation>();
        foreach (var path in paths.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (!path.Name.StartsWith('/'))
                continue;
            if (path.Value.ValueKind != JsonValueKind.Object)
                throw new JsonException();
            foreach (var method in path.Value.EnumerateObject().OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                if (method.Name is not ("get" or "put" or "post" or "delete" or "options" or "head" or "patch" or "trace"))
                    continue;
                operations.Add(new(method.Name.ToUpperInvariant(), path.Name,
                    Text(method.Value, "summary") ?? "—", Text(method.Value, "x-required-scope")));
            }
        }
        return new(Text(info, "title") ?? throw new JsonException(),
            Text(info, "version") ?? throw new JsonException(), operations);
    }

    private static JsonElement RequiredObject(JsonElement parent, string key) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.Object ? value : throw new JsonException();

    private static string? Text(JsonElement parent, string key)
    {
        if (parent.ValueKind != JsonValueKind.Object)
            throw new JsonException();
        if (!parent.TryGetProperty(key, out var value))
            return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : throw new JsonException();
    }
}
