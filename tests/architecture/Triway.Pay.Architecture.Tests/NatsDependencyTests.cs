using System.Xml.Linq;

namespace Triway.Pay.Architecture.Tests;

public sealed class NatsDependencyTests
{
    [Fact]
    public void OnlyIngestAdapterReferencesNatsAndOnlyHostConsumesIt()
    {
        const string adapter = "Triway.Pay.Modules.Payments.Ingest.Nats";
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Triway.Pay.sln")))
            root = root.Parent;
        Assert.NotNull(root);

        var projects = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.csproj", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path), path => XDocument.Load(path));
        var natsUsers = projects.Where(project => project.Value.Descendants()
            .Where(element => element.Name.LocalName is "PackageReference" or "Reference")
            .Any(element => ((string?)element.Attribute("Include"))?.StartsWith("NATS", StringComparison.OrdinalIgnoreCase) == true));
        Assert.Equal(adapter, Assert.Single(natsUsers).Key);

        var consumers = projects.Where(project => project.Value.Descendants("ProjectReference")
            .Select(element => Path.GetFileNameWithoutExtension(element.Attribute("Include")!.Value.Replace('\\', '/')))
            .Contains(adapter, StringComparer.OrdinalIgnoreCase));
        Assert.Equal("Triway.Pay.Host", Assert.Single(consumers).Key);
    }
}
