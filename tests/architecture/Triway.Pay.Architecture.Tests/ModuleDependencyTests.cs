using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Triway.Pay.Api;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Architecture.Tests;

public sealed class ModuleDependencyTests
{
    private static readonly Assembly SharedKernel = typeof(Money).Assembly;
    private static readonly Assembly Identity = typeof(TenantId).Assembly;
    private static readonly Assembly Payments = typeof(PaymentOrder).Assembly;
    private static readonly Assembly Connect = typeof(IPaymentProvider).Assembly;
    private static readonly Assembly Api = typeof(ICredentialAuthenticator).Assembly;
    private static readonly Assembly Vaep = typeof(Modules.Vaep.ExecutionIntent).Assembly;
    private static readonly Assembly Compiler = typeof(Modules.ContextCompiler.CompileRequest).Assembly;
    private static readonly Assembly Audit = typeof(Modules.Audit.AuditEvent).Assembly;
    private static readonly Assembly Risk = typeof(Modules.Risk.RiskEngine).Assembly;
    private static readonly Assembly Reconciliation = typeof(Modules.Reconciliation.Domain.Statement).Assembly;
    private static readonly Assembly Ledger = typeof(Journal).Assembly;
    private static readonly Assembly Webhooks = typeof(WebhookSigner).Assembly;
    private const string WebhooksHttp = "Triway.Pay.Modules.Webhooks.Http";
    private const string WebhooksVault = "Triway.Pay.Modules.Webhooks.Vault";
    private const string LocalDev = "Triway.Pay.Modules.Identity.LocalDev";
    private const string HttpPsp = "Triway.Pay.Modules.Connect.HttpPsp";
    private const string LocalPsp = "Triway.Pay.Modules.Connect.LocalPsp";
    private const string AiOpenAi = "Triway.Pay.Modules.Ai.OpenAi";

    private static readonly Dictionary<string, string[]> AllowedModuleReferences = new()
    {
        [Name(Vaep)] = [],
        [Name(Compiler)] = [],
        [Name(Audit)] = [Name(SharedKernel)],
        [Name(Risk)] = [],
        [Name(SharedKernel)] = [],
        [Name(Identity)] = [Name(SharedKernel)],
        [Name(Payments)] = [Name(SharedKernel), Name(Identity), Name(Connect)],
        [Name(Connect)] = [Name(SharedKernel), Name(Identity)],
        [Name(Reconciliation)] = [],
        [Name(Ledger)] = [Name(SharedKernel), Name(Identity)],
        [Name(Webhooks)] = [Name(SharedKernel)]
    };

    private static readonly Dictionary<string, string[]> References =
        new[] { Vaep, Compiler, Audit, Risk, SharedKernel, Identity, Payments, Connect, Ledger, Reconciliation, Webhooks }
        .ToDictionary(Name, assembly => assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name!).ToArray(), StringComparer.OrdinalIgnoreCase);

    private static readonly string[] TechnologyPrefixes =
    [
        "Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore", "RabbitMQ", "NATS", "Testcontainers",
        "System.Data.Common.", "System.Data.SqlClient", "Microsoft.Data.SqlClient", "Microsoft.Data.Sqlite",
        "System.Data.SQLite", "MySql", "Oracle.ManagedDataAccess", "Oracle.DataAccess"
    ];

    [Fact]
    public void RiskHasOnlyBaseLibrariesAndNoProductionConsumers()
    {
        Assert.DoesNotContain(ReadProject(Name(Risk)).Descendants(), element => element.Name.LocalName is
            "PackageReference" or "Reference" or "ProjectReference" or "FrameworkReference");
        Assert.DoesNotContain(References[Name(Risk)], name => name.StartsWith("System.Net", StringComparison.Ordinal));
        var source = Path.Combine(FindSolutionDirectory().FullName, "src");
        foreach (var path in Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories))
            Assert.DoesNotContain(Name(Risk), ProjectNames(XDocument.Load(path)), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ContextCompilerUsesOnlyTheBclAndIsOptionalForAllProductionProjects()
    {
        Assert.DoesNotContain(ReadProject(Name(Compiler)).Descendants(), element => element.Name.LocalName is
            "PackageReference" or "ProjectReference" or "Reference" or "FrameworkReference");
        Assert.DoesNotContain(References[Name(Compiler)], name => name.StartsWith("System.Net", StringComparison.Ordinal));
        Assert.Empty(Violations((_, dependency) => dependency == Name(Compiler)));

        var source = Path.Combine(FindSolutionDirectory().FullName, "src");
        foreach (var path in Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories))
            Assert.DoesNotContain(Name(Compiler), ProjectNames(XDocument.Load(path)), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void VaepUsesOnlyTheBclAndIsOptionalForAllProductionProjects()
    {
        Assert.DoesNotContain(ReadProject(Name(Vaep)).Descendants(), element => element.Name.LocalName is
            "PackageReference" or "ProjectReference" or "Reference" or "FrameworkReference");
        Assert.DoesNotContain(References[Name(Vaep)], name => name.StartsWith("System.Net", StringComparison.Ordinal));
        Assert.Empty(Violations((_, dependency) => dependency == Name(Vaep)));

        var source = Path.Combine(FindSolutionDirectory().FullName, "src");
        foreach (var path in Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories))
            Assert.DoesNotContain(Name(Vaep), ProjectNames(XDocument.Load(path)), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void SharedKernelDoesNotMentionWebhookTypes()
    {
        var kernel = Path.Combine(FindSolutionDirectory().FullName, "src", Name(SharedKernel));
        foreach (var file in Directory.EnumerateFiles(kernel, "*.cs", SearchOption.AllDirectories))
        {
            if (Path.GetRelativePath(kernel, file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
                continue;
            Assert.DoesNotContain("Webhook", File.ReadAllText(file), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void SharedKernelUsesOnlyTheDotNetBaseFramework()
    {
        var project = ReadProject(Name(SharedKernel));
        Assert.DoesNotContain(project.Descendants(), element => element.Name.LocalName is
            "PackageReference" or "ProjectReference" or "Reference" or "FrameworkReference");
    }

    [Fact]
    public void AuditUsesOnlySharedKernelAndIsConsumedOnlyByApiPersistenceAndHost()
    {
        AssertFixedTimeComparison(Audit);
        var project = ReadProject(Name(Audit));
        Assert.DoesNotContain(project.Descendants(), element => element.Name.LocalName is
            "PackageReference" or "Reference" or "FrameworkReference");
        Assert.Equal(Name(SharedKernel), Assert.Single(ProjectNames(project)));
        var source = Path.Combine(FindSolutionDirectory().FullName, "src");
        var consumers = Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories)
            .Where(path => ProjectNames(XDocument.Load(path)).Contains(Name(Audit), StringComparer.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension);
        Assert.Equal(new[] { "Triway.Pay.Api", "Triway.Pay.Host", "Triway.Pay.Modules.Payments.Persistence" }, consumers.Order());
    }

    [Fact]
    public void AuditVerifyIsAnOfflineToolWithNoProductionConsumers()
    {
        const string tool = "Triway.Pay.AuditVerify";
        var root = FindSolutionDirectory().FullName;
        var project = XDocument.Load(Path.Combine(root, "tools", tool, tool + ".csproj"));
        Assert.Equal("Exe", Assert.Single(project.Descendants("OutputType")).Value);
        Assert.Equal(Name(Audit), Assert.Single(ProjectNames(project)));
        Assert.DoesNotContain(project.Descendants(), element => element.Name.LocalName is
            "PackageReference" or "Reference" or "FrameworkReference");
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories))
            Assert.DoesNotContain(tool, ProjectNames(XDocument.Load(path)), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void LabIsADevelopmentToolThatSeesOnlyTheHttpApiAndNpgsql()
    {
        const string tool = "Triway.Pay.Lab";
        var root = FindSolutionDirectory().FullName;
        var project = XDocument.Load(Path.Combine(root, "tools", tool, tool + ".csproj"));
        Assert.Equal("Exe", Assert.Single(project.Descendants("OutputType")).Value);
        Assert.Empty(ProjectNames(project));
        Assert.Equal(["Npgsql"], project.Descendants("PackageReference").Select(p => (string?)p.Attribute("Include")));
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories))
            Assert.DoesNotContain(tool, ProjectNames(XDocument.Load(path)), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReconciliationIsIsolated()
    {
        var project = ReadProject(Name(Reconciliation));
        Assert.DoesNotContain(project.Descendants(), element => element.Name.LocalName is
            "PackageReference" or "ProjectReference" or "Reference" or "FrameworkReference");
        Assert.DoesNotContain("System.Net.Http", References[Name(Reconciliation)]);
        Assert.DoesNotContain("System.Data.Common", References[Name(Reconciliation)]);
        var source = Path.Combine(FindSolutionDirectory().FullName, "src");
        var consumers = Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories)
            .Where(path => ProjectNames(XDocument.Load(path)).Contains(Name(Reconciliation), StringComparer.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension);
        Assert.Equal(new[] { "Triway.Pay.Api", App, "Triway.Pay.Host", "Triway.Pay.Modules.Payments.Persistence" }, consumers.Order());
    }

    [Fact]
    public void LedgerProjectUsesOnlySharedKernelAndIdentity()
    {
        var project = ReadProject(Name(Ledger));
        Assert.DoesNotContain(project.Descendants(), element => element.Name.LocalName is
            "PackageReference" or "Reference" or "FrameworkReference");
        Assert.Equal(AllowedModuleReferences[Name(Ledger)].Order(), project.Descendants("ProjectReference")
            .Select(reference => Path.GetFileNameWithoutExtension((string?)reference.Attribute("Include"))).Order());

        var source = Path.Combine(FindSolutionDirectory().FullName, "src");
        var consumers = Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories)
            .Where(path => XDocument.Load(path).Descendants("ProjectReference").Any(reference =>
                Path.GetFileNameWithoutExtension(((string?)reference.Attribute("Include"))?.Replace('\\', '/')) ==
                Name(Ledger)))
            .Select(Path.GetFileNameWithoutExtension);
        Assert.Equal(new[] { Name(Api), App, "Triway.Pay.Modules.Payments.Persistence" }.Order(), consumers.Order());
    }

    [Fact]
    public void CoreDoesNotReferenceTechnologyAssemblies()
    {
        Assert.Empty(Violations((_, target) =>
            TechnologyPrefixes.Any(prefix => target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))));
    }

    [Fact]
    public void WebhooksProjectUsesOnlySharedKernelAndTheDotNetBaseFramework()
    {
        Assert.DoesNotContain("System.Net.Http", References[Name(Webhooks)]);
        var project = ReadProject(Name(Webhooks));
        Assert.DoesNotContain(project.Descendants(), element => element.Name.LocalName is
            "PackageReference" or "Reference" or "FrameworkReference");
        var reference = Assert.Single(project.Descendants("ProjectReference"));
        var path = ((string?)reference.Attribute("Include"))?.Replace('\\', '/');
        Assert.Equal(Name(SharedKernel), Path.GetFileNameWithoutExtension(path));
    }

    [Theory]
    [InlineData(LocalPsp)]
    [InlineData(HttpPsp)]
    [InlineData(WebhooksHttp)]
    [InlineData(WebhooksVault)]
    public void HttpAndVaultAdaptersDependOnlyOnTheirCoreAndSharedKernelAndAreReservedForHost(string adapter)
    {
        var project = ReadProject(adapter);
        Assert.Equal("Microsoft.NET.Sdk", (string?)project.Root?.Attribute("Sdk"));
        Assert.DoesNotContain(project.Descendants(), element => element.Name.LocalName is
            "PackageReference" or "Reference" or "FrameworkReference");
        var core = adapter is LocalPsp or HttpPsp ? Name(Connect) : Name(Webhooks);
        Assert.Contains(core, ProjectNames(project));
        Assert.All(ProjectNames(project), name => Assert.Contains(name, new[] { core, Name(SharedKernel) }));

        var source = Path.Combine(FindSolutionDirectory().FullName, "src");
        foreach (var path in Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories))
            if (Path.GetFileNameWithoutExtension(path) != "Triway.Pay.Host")
                Assert.DoesNotContain(adapter, ProjectNames(XDocument.Load(path)), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void WebhooksAssemblyReferencesTheFixedTimeComparisonPrimitive() => AssertFixedTimeComparison(Webhooks);

    [Fact]
    public void ApiUsesFixedTimeComparisonAndIdentityRequiresOnlyTheBaseFramework()
    {
        Assert.DoesNotContain(ReadProject(Name(Identity)).Descendants(), element => element.Name.LocalName is
            "PackageReference" or "Reference" or "FrameworkReference" or "ProjectReference");
        AssertFixedTimeComparison(Api);
    }

    private static void AssertFixedTimeComparison(Assembly module)
    {
        using var assembly = File.OpenRead(module.Location);
        using var pe = new PEReader(assembly);
        var metadata = pe.GetMetadataReader();
        Assert.Contains(metadata.MemberReferences.Select(metadata.GetMemberReference), member =>
        {
            if (member.Parent.Kind != HandleKind.TypeReference ||
                !metadata.StringComparer.Equals(member.Name, nameof(CryptographicOperations.FixedTimeEquals)))
                return false;

            var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
            return metadata.StringComparer.Equals(type.Name, nameof(CryptographicOperations)) &&
                metadata.StringComparer.Equals(type.Namespace, typeof(CryptographicOperations).Namespace!);
        });
    }

    [Fact]
    public void ModulesReferenceOnlyAllowedTriwayAssemblies()
    {
        Assert.Empty(Violations((source, target) =>
            target.StartsWith("Triway.Pay.", StringComparison.OrdinalIgnoreCase) &&
            !AllowedModuleReferences[source].Contains(target, StringComparer.OrdinalIgnoreCase)));
    }

    [Fact]
    public void CoreDoesNotReferencePersistenceAdapters()
    {
        Assert.Empty(Violations((_, target) => target.EndsWith(".Persistence", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void OnlyHostAndIntegrationTestsReferenceThePersistenceAdapter()
    {
        var root = FindSolutionDirectory();
        var consumers = new[] { "src", "tests" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root.FullName, folder), "*.csproj",
                SearchOption.AllDirectories))
            .Where(path => XDocument.Load(path).Descendants("ProjectReference").Any(reference =>
                Path.GetFileNameWithoutExtension(((string?)reference.Attribute("Include"))?.Replace('\\', '/')) ==
                "Triway.Pay.Modules.Payments.Persistence"))
            .Select(path => Path.GetRelativePath(root.FullName, path).Replace('\\', '/'));

        Assert.Equal(new[]
        {
            "src/Triway.Pay.Host/Triway.Pay.Host.csproj",
            "tests/integration/Triway.Pay.EndToEnd.Tests/Triway.Pay.EndToEnd.Tests.csproj",
            "tests/integration/Triway.Pay.Modules.Payments.Persistence.Tests/Triway.Pay.Modules.Payments.Persistence.Tests.csproj"
        }, consumers.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AiAdapterHasNoDependenciesAndIsReservedForHost()
    {
        var project = ReadProject(AiOpenAi);
        Assert.Equal("Microsoft.NET.Sdk", (string?)project.Root?.Attribute("Sdk"));
        Assert.DoesNotContain(project.Descendants(), element => element.Name.LocalName is
            "PackageReference" or "Reference" or "FrameworkReference" or "ProjectReference");

        var source = Path.Combine(FindSolutionDirectory().FullName, "src");
        foreach (var path in Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories))
            if (Path.GetFileNameWithoutExtension(path) != "Triway.Pay.Host")
                Assert.DoesNotContain(AiOpenAi, ProjectNames(XDocument.Load(path)), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void LocalDevAdapterHasNoDependenciesAndIsReservedForHost()
    {
        var project = ReadProject(LocalDev);
        Assert.Equal("Microsoft.NET.Sdk", (string?)project.Root?.Attribute("Sdk"));
        Assert.DoesNotContain(project.Descendants(), element => element.Name.LocalName is
            "PackageReference" or "Reference" or "FrameworkReference" or "ProjectReference");

        var source = FindSolutionDirectory().FullName;
        foreach (var path in Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories))
            if (Path.GetFileNameWithoutExtension(path) != "Triway.Pay.Host")
                Assert.DoesNotContain(LocalDev, ProjectNames(XDocument.Load(path)), StringComparer.OrdinalIgnoreCase);
    }

    private const string App = "Triway.Pay.App";

    [Theory]
    [InlineData("new HttpClient()")]
    [InlineData("@inject IHttpClientFactory Clients")]
    [InlineData("using Npgsql;")]
    [InlineData("@using Microsoft.EntityFrameworkCore")]
    [InlineData("global using Db = System.Data.Common;")]
    [InlineData("using Microsoft.Data.SqlClient;")]
    [InlineData("var sql = \"SELECT id FROM payments\";")]
    public void AppGuardDetectsDirectAccess(string source) => Assert.True(UsesDirectAccess(source));

    [Fact]
    public void AppSourceHasNoHttpClientOrDatabaseAccess()
    {
        var root = Path.Combine(FindSolutionDirectory().FullName, "src", App);
        var sources = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path) is ".cs" or ".razor")
            .Where(path => !Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)
                .Any(segment => segment is "bin" or "obj")).ToArray();
        Assert.NotEmpty(sources);
        Assert.DoesNotContain(sources, path => UsesDirectAccess(File.ReadAllText(path)));
    }

    [Theory]
    [InlineData("@page \"/app/x\"\n<h1>x</h1>")]
    [InlineData("@page \"/app/x\"\n@attribute [AllowAnonymous]")]
    public void AppGuardDetectsPageWithoutAuthorization(string source) => Assert.True(PageLacksAuthorization(source));

    [Fact]
    public void EveryAppPageDeclaresAnAuthorizationPolicyExceptLogin()
    {
        var offenders = AppSources(".razor")
            .Where(path => Path.GetFileName(path) != "Login.razor" && PageLacksAuthorization(File.ReadAllText(path)))
            .Select(Path.GetFileName).ToArray();
        Assert.Empty(offenders);
    }

    [Theory]
    [InlineData("await admin.CreateAsync(tenant, url, events, ct);")]
    [InlineData("await admin.RotateAsync(tenant, id, ct)")]
    [InlineData("deliveries.RedeliverAsync(tenant, id, deliveryId, ct)")]
    [InlineData("admin.RetireAsync(tenant, id, keyId, mode, ct)")]
    [InlineData("admin.EnableAsync(tenant, id, ct)")]
    public void AppGuardDetectsWebhookWriteCalls(string source) => Assert.True(CallsWebhookWrite(source));

    [Fact]
    public void AppWebhookScreensStayReadOnly() =>
        Assert.DoesNotContain(AppSources(".cs", ".razor"), path => CallsWebhookWrite(File.ReadAllText(path)));

    [Fact]
    public void LedgerHttpAndAppCannotPostJournals()
    {
        var api = Path.Combine(FindSolutionDirectory().FullName, "src", Name(Api));
        var files = AppSources(".cs", ".razor").Concat(Directory.EnumerateFiles(api, "*.cs", SearchOption.AllDirectories));
        Assert.DoesNotContain(files, path => Regex.IsMatch(File.ReadAllText(path), @"\b(ILedgerPoster|TryPostAsync)\b"));
    }

    private static IEnumerable<string> AppSources(params string[] extensions)
    {
        var root = Path.Combine(FindSolutionDirectory().FullName, "src", App);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => extensions.Contains(Path.GetExtension(path)))
            .Where(path => !Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)
                .Any(segment => segment is "bin" or "obj")).ToArray();
    }

    private static bool PageLacksAuthorization(string source) =>
        Regex.IsMatch(source, @"^@page\b", RegexOptions.Multiline) &&
        !Regex.IsMatch(source, @"^@attribute\s+\[Authorize\(Policy\s*=", RegexOptions.Multiline);

    // The read-only screens must never call the write operations that the use-case interfaces also expose.
    private static bool CallsWebhookWrite(string source) =>
        Regex.IsMatch(source, @"\.(CreateAsync|RotateAsync|RetireAsync|EnableAsync|RedeliverAsync)\s*\(");

    private static bool UsesDirectAccess(string source) =>
        Regex.IsMatch(source, @"\b(HttpClient|IHttpClientFactory|Npgsql|EntityFrameworkCore|System\.Data|Microsoft\.Data\.SqlClient|SqlConnection|SqlCommand)\b") ||
        Regex.IsMatch(source, @"\b(SELECT\s+[^;<>]+?\s+FROM|INSERT\s+INTO|UPDATE\s+\S+\s+SET|DELETE\s+FROM|(?:CREATE|ALTER|DROP|TRUNCATE)\s+TABLE)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact]
    public void AppUsesOnlyReadModulesAndIsReservedForHost()
    {
        var project = ReadProject(App);
        Assert.Equal("Microsoft.NET.Sdk.Razor", (string?)project.Root?.Attribute("Sdk"));
        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Empty(project.Descendants("Reference"));
        Assert.Equal("Microsoft.AspNetCore.App", (string?)Assert.Single(project.Descendants("FrameworkReference")).Attribute("Include"));
        Assert.Equal(new[] { Name(Identity), Name(Ledger), Name(Payments), Name(Reconciliation), Name(Webhooks), Name(SharedKernel) }.Order(), ProjectNames(project).Order());

        var consumers = Directory.EnumerateFiles(FindSolutionDirectory().FullName, "*.csproj", SearchOption.AllDirectories)
            .Where(path => ProjectNames(XDocument.Load(path)).Contains(App, StringComparer.OrdinalIgnoreCase));
        Assert.Equal("Triway.Pay.Host", Path.GetFileNameWithoutExtension(Assert.Single(consumers)));
    }

    [Fact]
    public void HostIsAnExecutableCompositionRootWithoutConsumers()
    {
        const string host = "Triway.Pay.Host";
        const string persistence = "Triway.Pay.Modules.Payments.Persistence";
        var project = ReadProject(host);
        Assert.Equal("Microsoft.NET.Sdk.Web", (string?)project.Root?.Attribute("Sdk"));
        Assert.Equal(new[]
        {
            ("OpenTelemetry.Exporter.OpenTelemetryProtocol", "[1.22.0]"),
            ("OpenTelemetry.Extensions.Hosting", "[1.22.0]"),
            ("OpenTelemetry.Instrumentation.AspNetCore", "[1.21.0]"),
            ("QRCoder", "[1.8.0]")
        }, project.Descendants("PackageReference")
            .Select(p => (p.Attribute("Include")!.Value, p.Attribute("Version")!.Value)).Order());
        var allowed = References.Keys.Except([Name(Vaep), Name(Compiler), Name(Risk)]).Append(Name(Api)).Append(persistence)
            .Append(WebhooksHttp).Append(WebhooksVault).Append(LocalPsp).Append(HttpPsp).Append(AiOpenAi).Append(LocalDev).Append(App)
            .Append("Triway.Pay.Modules.Payments.Ingest.Nats")
            .Append("Triway.Pay.Modules.Payments.Ingest.Kafka").ToArray();
        var dependencies = ProjectNames(project).ToArray();
        Assert.Contains(Name(Api), dependencies);
        Assert.Contains(persistence, dependencies);
        Assert.Contains(Name(Webhooks), dependencies);
        Assert.Contains(WebhooksHttp, dependencies);
        Assert.Contains(LocalDev, dependencies);
        Assert.Contains(LocalPsp, dependencies);
        Assert.Contains(HttpPsp, dependencies);
        Assert.All(dependencies, name => Assert.Contains(name, allowed));

        var root = FindSolutionDirectory().FullName;
        foreach (var path in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories))
        {
            var other = XDocument.Load(path);
            Assert.DoesNotContain(host, ProjectNames(other), StringComparer.OrdinalIgnoreCase);
            if (Path.GetFileNameWithoutExtension(path) != host)
                Assert.DoesNotContain(other.Descendants("PackageReference"), p =>
                    p.Attribute("Include")?.Value.StartsWith("OpenTelemetry", StringComparison.OrdinalIgnoreCase) == true);
        }
    }

    private static IEnumerable<string> ProjectNames(XDocument document) =>
        document.Descendants("ProjectReference").Select(reference =>
            Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value.Replace('\\', '/')));

    [Fact]
    public void ApiReferencesOnlyTheAllowedProjectsAndWebFramework()
    {
        var allowed = new[] { Name(SharedKernel), Name(Audit), Name(Identity), Name(Ledger), Name(Payments), Name(Webhooks), Name(Reconciliation) };
        var project = ReadProject(Name(Api));

        Assert.Equal("Microsoft.NET.Sdk.Web", (string?)project.Root?.Attribute("Sdk"));
        Assert.Equal(allowed.Order(), project.Descendants("ProjectReference")
            .Select(reference => Path.GetFileNameWithoutExtension((string?)reference.Attribute("Include"))).Order());
        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Empty(project.Descendants("Reference"));
        Assert.All(project.Descendants("FrameworkReference"),
            reference => Assert.Equal("Microsoft.AspNetCore.App", (string?)reference.Attribute("Include")));

        Assert.All(Api.GetReferencedAssemblies().Select(reference => reference.Name!), dependency =>
        {
            if (dependency.StartsWith("Triway.Pay.", StringComparison.OrdinalIgnoreCase))
                Assert.Contains(dependency, allowed);

            Assert.DoesNotContain(TechnologyPrefixes, prefix => prefix != "Microsoft.AspNetCore" &&
                dependency.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            Assert.False(dependency.EndsWith(".Persistence", StringComparison.OrdinalIgnoreCase), dependency);
        });
    }

    [Fact]
    public void CoreProjectsDoNotImportTheAspNetFramework()
    {
        foreach (var name in References.Keys)
        {
            var project = ReadProject(name);
            Assert.Equal("Microsoft.NET.Sdk", (string?)project.Root?.Attribute("Sdk"));
            Assert.DoesNotContain(project.Descendants("FrameworkReference"),
                reference => ((string?)reference.Attribute("Include"))?.StartsWith(
                    "Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase) == true);
        }
    }

    [Fact]
    public void CoreModulesHaveNoDependencyCycles()
    {
        var path = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var module in References.Keys)
            Visit(module);

        void Visit(string module)
        {
            Assert.False(path.Contains(module, StringComparer.OrdinalIgnoreCase),
                string.Join(" -> ", path.Append(module)));
            if (!visited.Add(module))
                return;

            path.Add(module);
            foreach (var dependency in References[module].Where(References.ContainsKey))
                Visit(dependency);
            path.RemoveAt(path.Count - 1);
        }
    }

    private static IEnumerable<string> Violations(Func<string, string, bool> isForbidden) =>
        from module in References
        from dependency in module.Value
        where isForbidden(module.Key, dependency)
        select $"{module.Key} -> {dependency}";

    private static string Name(Assembly assembly) => assembly.GetName().Name!;

    private static XDocument ReadProject(string name) =>
        XDocument.Load(Directory.EnumerateFiles(Path.Combine(FindSolutionDirectory().FullName, "src"),
            name + ".csproj", SearchOption.AllDirectories).Single());

    private static DirectoryInfo FindSolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Triway.Pay.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return directory;
    }
}
