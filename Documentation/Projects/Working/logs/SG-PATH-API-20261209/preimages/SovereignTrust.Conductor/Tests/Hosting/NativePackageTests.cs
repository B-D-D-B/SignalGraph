using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SovereignTrust.Conductor.Packaging;
using Xunit;

namespace Conductor.Tests;

public sealed class NativePackageTests
{
    [Fact]
    public void DeclaredPackageAdmitsAdditionalAliasesAndArbitraryAdapterIdentities()
    {
        using var fixture = new CatalogFixture();
        fixture.Document = SdaDocument();
        fixture.Document["Adapters"]![13]!["Aliases"]!.AsArray().Add("DeclaredToken"); fixture.Save();
        var package = new NativePackageCatalog(fixture.Root);
        Assert.Equal(14, package.Adapters.Count);
        var token = package.Select("Token_SDA");
        Assert.Same(token, package.Select("SDAFusion.Adapters.Token.TokenSdaAdapter"));
        Assert.Same(token, package.Select("DeclaredToken"));
        Assert.Equal("SDAFusion.Adapters", token.Assembly.Name);
        Assert.Throws<NotSupportedException>(() => package.Select("SDAFusion.Adapters.Axiom.AxiomArtistsAdapter"));
        Assert.Throws<NotSupportedException>(() => package.Select("SDAFusion.Adapters.Media.MediaAdapter"));
        Assert.ThrowsAny<IOException>(() => package.Verify(token.Assembly));
    }

    [Theory]
    [InlineData("ForeignAssembly")]
    [InlineData("ForeignAlias")]
    [InlineData("DuplicateCore")]
    public void DeclaredPackageRejectsMismatchedPathsAliasesAndCanonicalDuplicates(string change)
    {
        using var fixture = new CatalogFixture(); fixture.Document = SdaDocument();
        var token = fixture.Document["Adapters"]![13]!;
        switch (change)
        {
            case "ForeignAssembly": token["AssemblyName"] = "Foreign"; break;
            case "ForeignAlias": token["Aliases"]![0] = "Axiom_SDA"; break;
            case "DuplicateCore": token["ManagedAssets"]!.AsArray().Add(CatalogFixture.Asset("SovereignTrust.Foundation", "adapters/Token/SDA/SovereignTrust.Foundation.dll")); break;
        }
        fixture.Save(); Assert.Throws<InvalidDataException>(() => new NativePackageCatalog(fixture.Root));
    }

    [Theory]
    [InlineData("SovereignTrust.AdapterPackage/1")]
    [InlineData("SovereignTrust.AdapterPackage/2")]
    public void ManifestOwnsAdapterInventoryRatherThanCompiledNames(string schema)
    {
        using var fixture = new CatalogFixture();
        fixture.Document["Schema"] = schema;
        var row = fixture.Document["Adapters"]![0]!.DeepClone();
        var folder = "adapters/Session/Discovered/";
        row["Kind"] = "Session"; row["Adapter"] = "Discovered";
        row["RelativePath"] = folder + row["AssemblyName"]!.GetValue<string>() + ".dll";
        row["DepsJsonRelativePath"] = folder + row["AssemblyName"]!.GetValue<string>() + ".deps.json";
        row["Aliases"] = new JsonArray("Session_Discovered", row["ClrType"]!.GetValue<string>(), "AnyDeclaredAlias");
        fixture.Document["Adapters"] = new JsonArray(row); fixture.Save();
        var catalog = new NativePackageCatalog(fixture.Root);
        Assert.Same(Assert.Single(catalog.Adapters), catalog.Select("AnyDeclaredAlias"));
        Assert.Equal("Discovered", catalog.Select("Session_Discovered").Name);
    }

    private static JsonObject SdaDocument()
    {
        var document = CatalogFixture.Create(); document["Schema"] = "SovereignTrust.AdapterPackage/2";
        var token = CatalogFixture.Asset("SDAFusion.Adapters", "adapters/Token/SDA/SDAFusion.Adapters.dll");
        token.Remove("Name"); token["AssemblyName"] = "SDAFusion.Adapters"; token["Kind"] = "Token"; token["Adapter"] = "SDA";
        token["ClrType"] = "SDAFusion.Adapters.Token.TokenSdaAdapter";
        token["Aliases"] = new JsonArray("Token_SDA", "SDAFusion.Adapters.Token.TokenSdaAdapter");
        token["DepsJsonRelativePath"] = "adapters/Token/SDA/SDAFusion.Adapters.deps.json";
        token["ManagedAssets"] = new JsonArray(); token["NativeAssets"] = new JsonArray();
        document["Adapters"]!.AsArray().Add(token); return document;
    }

    [Theory]
    [InlineData("Valid")]
    [InlineData("AssemblyHash")]
    [InlineData("Deps")]
    [InlineData("Closure")]
    public void MultipleExportsRequireOneIdenticalPhysicalClosure(string change)
    {
        using var fixture = new CatalogFixture();
        var second = fixture.Document["Adapters"]![0]!.DeepClone();
        second["Kind"] = "Utility"; second["Adapter"] = "Additional"; second["ClrType"] = "Example.AdditionalAdapter";
        second["Aliases"] = new JsonArray("Utility_Additional", "Example.AdditionalAdapter");
        if (change == "AssemblyHash") second["Sha256"] = new string('B', 64);
        if (change == "Deps") second["DepsJsonRelativePath"] = "adapters/Utility/Additional/Other.deps.json";
        if (change == "Closure") second["ManagedAssets"]!.AsArray().Add(CatalogFixture.Asset("Extra", "adapters/Storage/LocalFileSystem/Extra.dll"));
        fixture.Document["Adapters"]!.AsArray().Add(second); fixture.Save();
        if (change != "Valid") { Assert.Throws<InvalidDataException>(() => new NativePackageCatalog(fixture.Root)); return; }
        var catalog = new NativePackageCatalog(fixture.Root);
        Assert.Equal(catalog.Select("Storage_LocalFileSystem").Assembly, catalog.Select("Utility_Additional").Assembly);
        Assert.Equal(14, catalog.Adapters.Count);
    }

    [Fact]
    public void GenericAdapterCannotReplaceCanonicalSharedIdentity()
    {
        using var fixture = new CatalogFixture();
        var row = fixture.Document["Adapters"]![0]!;
        row["AssemblyName"] = "SovereignTrust.Foundation";
        row["FullName"] = "SovereignTrust.Foundation, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
        row["RelativePath"] = "adapters/Storage/LocalFileSystem/SovereignTrust.Foundation.dll";
        row["DepsJsonRelativePath"] = "adapters/Storage/LocalFileSystem/SovereignTrust.Foundation.deps.json";
        fixture.Save();
        Assert.Throws<InvalidDataException>(() => new NativePackageCatalog(fixture.Root));
    }

    [Fact]
    public void MetadataDoesNotTouchAbsentUnusedAdapterFiles()
    {
        using var fixture = new CatalogFixture();
        var package = new NativePackageCatalog(fixture.Root);
        Assert.Equal(13, package.Adapters.Count);
        var selected = package.Select("Conduction_ST");
        Assert.Same(selected, package.Select("SovereignTrust.Adapters.Lifecycle.ConductionSTAdapter"));
        Assert.ThrowsAny<IOException>(() => package.Verify(selected.Assembly));
        Assert.Throws<NotSupportedException>(() => package.Select("../provider"));
    }

    [Theory]
    [InlineData("../escape.dll")]
    [InlineData("/root.dll")]
    [InlineData("C:/outside.dll")]
    [InlineData("adapters/Conduction/ST/../escape.dll")]
    [InlineData("adapters\\Conduction\\ST\\escape.dll")]
    public void RejectsNoncanonicalMetadataWithoutLoadingTypes(string path)
    {
        using var fixture = new CatalogFixture();
        fixture.Document["Adapters"]![0]!["RelativePath"] = path;
        fixture.Save();
        Assert.Throws<InvalidDataException>(() => new NativePackageCatalog(fixture.Root));
    }

    [Fact]
    public void RejectsAmbiguousAliasesAndConflictingProviderIdentity()
    {
        using var fixture = new CatalogFixture();
        fixture.Document["Adapters"]![1]!["Aliases"]![0] = "Storage_LocalFileSystem";
        fixture.Save();
        Assert.Throws<InvalidDataException>(() => new NativePackageCatalog(fixture.Root));
        fixture.Document = CatalogFixture.Create();
        var one = CatalogFixture.Asset("Provider", "adapters/Storage/LocalFileSystem/Provider.dll");
        var two = CatalogFixture.Asset("Provider", "adapters/Storage/AzureKeyVault/Provider.dll");
        two["Sha256"] = new string('B', 64);
        fixture.Document["Adapters"]![0]!["ManagedAssets"]!.AsArray().Add(one);
        fixture.Document["Adapters"]![1]!["ManagedAssets"]!.AsArray().Add(two);
        fixture.Save();
        Assert.Throws<InvalidDataException>(() => new NativePackageCatalog(fixture.Root));
    }

    [Fact]
    public void SelectedBytesAndAssemblyIdentityBothMatter()
    {
        using var fixture = new CatalogFixture();
        var package = new NativePackageCatalog(fixture.Root);
        var assembly = typeof(object).Assembly;
        var bytes = File.ReadAllBytes(assembly.Location);
        File.WriteAllBytes(Path.Combine(fixture.Root, "runtime.dll"), bytes);
        var asset = new NativePackageCatalog.Asset(assembly.GetName().Name!, assembly.FullName!, "runtime.dll",
            Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
        Assert.Equal(Path.Combine(fixture.Root, "runtime.dll"), package.Verify(asset));
        Assert.Throws<InvalidDataException>(() => package.Verify(asset with { Sha256 = new string('0', 64) }));
        Assert.Throws<FileLoadException>(() => package.Verify(asset with { FullName = "Wrong, Version=1.0.0.0" }));
        Assert.Throws<FileLoadException>(() => package.Managed(new AssemblyName("SovereignTrust.Foundation, Version=99.0.0.0")));
    }

    [Fact]
    public void CulturesResolveOnlyTheirDeclaredIdentityAndCannotSpoofCanonicalShared()
    {
        using var fixture = new CatalogFixture();
        var assets = fixture.Document["Adapters"]![0]!["ManagedAssets"]!.AsArray();
        foreach (var culture in new[] { "de", "fr" })
        {
            var row = CatalogFixture.Asset("Provider.resources", "adapters/Storage/LocalFileSystem/" + culture + "/Provider.resources.dll");
            row["FullName"] = "Provider.resources, Version=1.0.0.0, Culture=" + culture + ", PublicKeyToken=null";
            assets.Add(row);
        }
        fixture.Save();
        var package = new NativePackageCatalog(fixture.Root);
        Assert.EndsWith("/de/Provider.resources.dll", package.Managed(new("Provider.resources, Version=1.0.0.0, Culture=de"))!.RelativePath);
        Assert.Null(package.Managed(new("Provider.resources")));
        Assert.Null(package.Managed(new("Provider.resources, Culture=es")));
        Assert.Throws<FileLoadException>(() => package.Managed(new("SignalGraph, Culture=de")));
        var spoof = CatalogFixture.Asset("SignalGraph", "adapters/Storage/LocalFileSystem/de/SignalGraph.dll");
        spoof["FullName"] = "SignalGraph, Version=1.0.0.0, Culture=de, PublicKeyToken=null";
        assets.Add(spoof); fixture.Save();
        Assert.Throws<InvalidDataException>(() => new NativePackageCatalog(fixture.Root));
    }

    [Fact]
    public void SelectedReparseEscapeIsRejected()
    {
        using var fixture = new CatalogFixture();
        var outside = Path.Combine(fixture.Root, "outside.dll");
        File.WriteAllBytes(outside, [1]);
        var link = Path.Combine(fixture.Root, "linked.dll");
        // Creating a link may require Developer Mode on Windows; do not silently report PASS if unavailable.
        File.CreateSymbolicLink(link, outside);
        Assert.Throws<InvalidDataException>(() => new NativePackageCatalog(fixture.Root).SelectedPath("linked.dll"));
    }

    private sealed class CatalogFixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(AppContext.BaseDirectory, "package-fixtures", Guid.NewGuid().ToString("N"));
        internal JsonObject Document { get; set; } = Create();
        internal CatalogFixture() { Directory.CreateDirectory(Root); Save(); }
        internal void Save() => File.WriteAllText(Path.Combine(Root, "adapter-package.json"), Document.ToJsonString());
        internal static JsonObject Asset(string name, string path, int major = 1) => new()
        {
            ["Name"] = name, ["FullName"] = name + ", Version=" + major + ".0.0.0, Culture=neutral, PublicKeyToken=null",
            ["RelativePath"] = path, ["Sha256"] = new string('A', 64), ["Length"] = 1
        };
        internal static JsonObject Create()
        {
            // Synthetic metadata only; never a candidate, build input or production stage.
            var shared = new JsonArray();
            foreach (var name in new[] { "SovereignTrust.Foundation", "SignalGraph", "SovereignTrust.Adapters.Shared",
                "Newtonsoft.Json", "Microsoft.Extensions.Logging.Abstractions" })
                shared.Add(Asset(name, name + ".dll", name == "Microsoft.Extensions.Logging.Abstractions" ? 9 : 1));
            var adapters = new JsonArray();
            foreach (var tuple in new[] {
                ("Storage", "LocalFileSystem", "Storage.LocalFileSystemAdapter"),
                ("Storage", "AzureKeyVault", "Storage.AzureKeyVaultAdapter"),
                ("Storage", "AzureStorageAccount", "Storage.AzureStorageAccountAdapter"),
                ("Data", "AzureDataExplorer", "Data.AzureDataExplorerAdapter"), ("Data", "AzureSql", "Data.AzureSqlAdapter"),
                ("Network", "DiscordBot", "Transport.DiscordBotAdapter"), ("Queue", "AzureStorageQueue", "Transport.StorageQueueAdapter"),
                ("Satellite", "AzureApplicationInsights", "Transport.ApplicationInsightsAdapter"),
                ("Intelligence", "OpenAI", "Intelligence.OpenAIAdapter"), ("Intelligence", "AzureFoundry", "Intelligence.AzureFoundryAdapter"),
                ("Intelligence", "CodexCLI", "Intelligence.CodexCLIAdapter"), ("Conduction", "ST", "Lifecycle.ConductionSTAdapter"),
                ("Session", "ST", "Lifecycle.SessionSTAdapter") })
            {
                var name = "SovereignTrust.Adapters." + tuple.Item1 + "." + tuple.Item2;
                var folder = "adapters/" + tuple.Item1 + "/" + tuple.Item2 + "/";
                var row = Asset(name, folder + name + ".dll");
                row.Remove("Name"); row["AssemblyName"] = name;
                row["Kind"] = tuple.Item1; row["Adapter"] = tuple.Item2;
                row["ClrType"] = "SovereignTrust.Adapters." + tuple.Item3;
                row["Aliases"] = new JsonArray(tuple.Item1 + "_" + tuple.Item2, "SovereignTrust.Adapters." + tuple.Item3);
                row["DepsJsonRelativePath"] = folder + name + ".deps.json";
                row["ManagedAssets"] = new JsonArray(); row["NativeAssets"] = new JsonArray(); adapters.Add(row);
            }
            return new() { ["Schema"] = "SovereignTrust.AdapterPackage/1", ["Shared"] = shared,
                ["Adapters"] = adapters, ["Inputs"] = new JsonObject { ["TestOnly"] = true } };
        }
        public void Dispose() { /* Retain finite test evidence for aggregate review. */ }
    }
}
