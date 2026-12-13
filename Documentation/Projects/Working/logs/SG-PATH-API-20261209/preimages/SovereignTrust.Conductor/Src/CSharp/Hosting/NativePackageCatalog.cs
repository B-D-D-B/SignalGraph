using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Conductor.Tests")]

namespace SovereignTrust.Conductor.Packaging;

// Linked into Native as well as Hosting. Metadata and integrity only; Hosting owns loading.
internal sealed class NativePackageCatalog
{
    internal sealed record Asset(string Name, string FullName, string RelativePath, string Sha256, long Length);
    internal sealed record Adapter(string Kind, string Name, string ClrType, string[] Aliases,
        Asset Assembly, string DepsJsonRelativePath, Asset[] ManagedAssets, Asset[] NativeAssets);

    private static readonly string[] SharedNames = ["SovereignTrust.Foundation", "SignalGraph",
        "SovereignTrust.Adapters.Shared", "Newtonsoft.Json", "Microsoft.Extensions.Logging.Abstractions"];
    internal string Root { get; }
    internal IReadOnlyDictionary<string, Asset> Shared => shared;
    internal IReadOnlyList<Adapter> Adapters => adapters;
    private readonly Dictionary<string, Asset> shared = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Asset> managed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Adapter> aliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Asset> native = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Adapter> adapters = [];
    private readonly HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);

    internal NativePackageCatalog(string root)
    {
        Root = Path.GetFullPath(root);
        using var document = JsonDocument.Parse(File.ReadAllBytes(SelectedPath("adapter-package.json")));
        var manifest = document.RootElement;
        var schema = Text(manifest, "Schema");
        if (schema != "SovereignTrust.AdapterPackage/1" && schema != "SovereignTrust.AdapterPackage/2")
            throw new InvalidDataException("Unsupported native adapter package schema.");
        var sharedRows = manifest.GetProperty("Shared");
        var adapterRows = manifest.GetProperty("Adapters");
        if (sharedRows.GetArrayLength() != 5
            || manifest.GetProperty("Inputs").ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Native package inventory is incomplete.");
        foreach (var row in sharedRows.EnumerateArray())
        {
            var asset = ReadAsset(row, true);
            if (!SharedNames.Contains(asset.Name, StringComparer.Ordinal)
                || asset.RelativePath != asset.Name + ".dll" || !string.IsNullOrEmpty(new AssemblyName(asset.FullName).CultureName)
                || !shared.TryAdd(asset.Name, asset))
                throw new InvalidDataException("Invalid canonical native shared assembly.");
            if (asset.Name == "Microsoft.Extensions.Logging.Abstractions"
                && new AssemblyName(asset.FullName).Version?.Major != 9)
                throw new InvalidDataException("Native logging requires the selected version 9 identity.");
            AddManaged(asset);
        }
        foreach (var row in adapterRows.EnumerateArray())
        {
            var kind = Text(row, "Kind");
            var name = Text(row, "Adapter");
            if (!Identifier(kind) || !Identifier(name) || adapters.Any(x => x.Kind == kind && x.Name == name))
                throw new InvalidDataException("Invalid or duplicate native adapter identity.");
            var assemblyName = Text(row, "AssemblyName");
            var folder = "adapters/" + kind + "/" + name + "/";
            var owner = adapters.FirstOrDefault(value => value.Assembly.RelativePath == Relative(Text(row, "RelativePath")));
            if (owner is not null) folder = Path.GetDirectoryName(owner.Assembly.RelativePath)!.Replace('\\', '/') + "/";
            var assembly = ReadAsset(row, true, "AssemblyName", owner?.Assembly);
            var clrType = Text(row, "ClrType");
            var depsJsonPath = Relative(Text(row, "DepsJsonRelativePath"));
            if (SharedNames.Contains(assembly.Name, StringComparer.OrdinalIgnoreCase)
                || assembly.Name != assemblyName || assembly.RelativePath != folder + assemblyName + ".dll"
                || depsJsonPath != folder + assemblyName + ".deps.json"
                || (owner is null ? !paths.Add(depsJsonPath) : depsJsonPath != owner.DepsJsonRelativePath))
                throw new InvalidDataException("Native adapter identity/path does not match its declared package.");
            Asset[] ReadClosure(string property, bool isManaged, Asset[]? expected)
            {
                var values = row.GetProperty(property);
                if (expected is not null && values.GetArrayLength() != expected.Length)
                    throw new InvalidDataException("Exports of one assembly must share an identical dependency closure.");
                return values.EnumerateArray().Select((value, index) =>
                    ReadAsset(value, isManaged, "Name", expected?[index])).ToArray();
            }
            var managedAssets = ReadClosure("ManagedAssets", true, owner?.ManagedAssets);
            var nativeAssets = ReadClosure("NativeAssets", false, owner?.NativeAssets);
            foreach (var asset in managedAssets.Concat(nativeAssets))
                if (!asset.RelativePath.StartsWith(folder, StringComparison.Ordinal))
                    throw new InvalidDataException("Provider asset is outside its selected adapter package.");
            foreach (var asset in managedAssets)
            {
                if (SharedNames.Contains(asset.Name, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("Provider package duplicates a canonical shared identity.");
                AddManaged(asset);
            }
            AddManaged(assembly);
            var acceptedAliases = row.GetProperty("Aliases").EnumerateArray()
                .Select(x => x.GetString() ?? throw new InvalidDataException("Invalid adapter alias.")).ToArray();
            if (acceptedAliases.Length < 2 || acceptedAliases.Any(string.IsNullOrWhiteSpace)
                || acceptedAliases.Distinct(StringComparer.Ordinal).Count() != acceptedAliases.Length
                || !acceptedAliases.Contains(kind + "_" + name)
                || !acceptedAliases.Contains(clrType))
                throw new InvalidDataException("Adapter aliases must include the conventional alias and exact CLR name without duplicates.");
            var adapter = new Adapter(kind, name, clrType, acceptedAliases, assembly, depsJsonPath, managedAssets, nativeAssets);
            foreach (var alias in acceptedAliases)
                if (!aliases.TryAdd(alias, adapter))
                    throw new InvalidDataException("Ambiguous adapter alias.");
            foreach (var asset in nativeAssets)
            {
                var filename = Path.GetFileName(asset.RelativePath);
                foreach (var import in NativeSpellings(filename))
                {
                    if (native.TryGetValue(import, out var previous) && !SameBytes(previous, asset))
                        throw new InvalidDataException("Ambiguous native import identity.");
                    native.TryAdd(import, asset);
                }
            }
            adapters.Add(adapter);
        }
        // Do not inspect adapter/provider files here: unused packages may be absent.
    }

    internal Adapter Select(string alias) => aliases.TryGetValue(alias, out var entry) ? entry
        : throw new NotSupportedException("Native adapter selection is not supported: " + alias);

    internal Asset? Managed(AssemblyName request)
    {
        if (request.Name is null)
            return null;
        if (shared.ContainsKey(request.Name) && !string.IsNullOrEmpty(request.CultureName))
            throw new FileLoadException("Canonical native shared identities cannot be culture-qualified: " + request.Name);
        if (!managed.TryGetValue(ManagedKey(request), out var asset))
            return null;
        var selected = new AssemblyName(asset.FullName);
        if (!IdentityMatches(request, selected))
            throw new FileLoadException("Native assembly identity mismatch: " + request.Name);
        return asset;
    }

    internal Asset? Native(string name) => name.IndexOfAny(['/', '\\', ':']) < 0
        && native.TryGetValue(name, out var asset) ? asset : null;

    internal string Verify(Asset asset, bool managedAssembly = true)
    {
        var path = SelectedPath(asset.RelativePath);
        using var stream = File.OpenRead(path);
        if (stream.Length != asset.Length || Convert.ToHexString(SHA256.HashData(stream)) != asset.Sha256)
            throw new InvalidDataException("Native package asset integrity mismatch: " + asset.RelativePath);
        if (managedAssembly && !string.Equals(AssemblyName.GetAssemblyName(path).FullName, asset.FullName, StringComparison.Ordinal))
            throw new FileLoadException("Native package assembly metadata mismatch: " + asset.RelativePath);
        return path;
    }

    internal string SelectedPath(string relative)
    {
        var canonical = Relative(relative);
        var path = Path.GetFullPath(Path.Combine(Root, canonical.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Native package path escapes its root.");
        for (var item = new FileInfo(path) as FileSystemInfo; item is not null;
             item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
        {
            if (!item.Exists)
                throw new FileNotFoundException("Selected native package asset is absent: " + canonical, path);
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Native package selected path contains a reparse point.");
        }
        return path;
    }

    internal static bool IdentityMatches(AssemblyName requested, AssemblyName selected)
    {
        var token = requested.GetPublicKeyToken();
        return string.Equals(requested.Name, selected.Name, StringComparison.OrdinalIgnoreCase)
            && (requested.Version is null || requested.Version == selected.Version)
            && (string.IsNullOrEmpty(requested.CultureName) || requested.CultureName == selected.CultureName)
            && (token is not { Length: > 0 } || token.SequenceEqual(selected.GetPublicKeyToken() ?? []));
    }

    private Asset ReadAsset(JsonElement row, bool isManaged, string nameProperty = "Name", Asset? repeated = null)
    {
        var path = Relative(Text(row, "RelativePath"));
        var hash = Text(row, "Sha256").ToUpperInvariant();
        var length = row.GetProperty("Length").GetInt64();
        if (hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)) || length <= 0)
            throw new InvalidDataException("Invalid/duplicate native package asset metadata.");
        var name = isManaged ? Text(row, nameProperty) : Path.GetFileName(path);
        var fullName = isManaged ? Text(row, "FullName") : "";
        if (isManaged && (new AssemblyName(fullName).Name != name || name == "SovereignTrust.Adapters"
            || Path.GetFileName(path) != name + ".dll"))
            throw new InvalidDataException("Invalid native managed assembly identity.");
        var asset = new Asset(name, fullName, path, hash, length);
        if (repeated is null ? !paths.Add(path) : asset != repeated)
            throw new InvalidDataException("Duplicate package paths must describe the identical physical export closure.");
        return asset;
    }

    private void AddManaged(Asset asset)
    {
        var key = ManagedKey(new AssemblyName(asset.FullName));
        if (managed.TryGetValue(key, out var previous) && !SameBytes(previous, asset))
            throw new InvalidDataException("Conflicting native managed name/culture: " + key);
        managed.TryAdd(key, asset);
    }

    private static string ManagedKey(AssemblyName identity) => identity.Name + "|" + (identity.CultureName ?? "");

    private static bool SameBytes(Asset left, Asset right) => left.FullName == right.FullName
        && left.Sha256 == right.Sha256 && left.Length == right.Length;

    private static bool Identifier(string value) => value.Length != 0 && value.All(c =>
        c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-');

    private static string Text(JsonElement row, string name) => row.GetProperty(name).GetString() is { Length: > 0 } text
        ? text : throw new InvalidDataException("Missing native package field: " + name);

    private static string Relative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains('\\') || path.Contains(':')
            || path.Split('/').Any(x => x is "" or "." or ".." || x.EndsWith('.') || x.EndsWith(' ')))
            throw new InvalidDataException("Native package paths must be canonical relative paths.");
        return path;
    }

    private static IEnumerable<string> NativeSpellings(string filename)
    {
        yield return filename;
        if (OperatingSystem.IsWindows() && filename.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            yield return filename[..^4];
        if (!OperatingSystem.IsWindows())
        {
            var suffix = OperatingSystem.IsMacOS() ? ".dylib" : ".so";
            if (filename.EndsWith(suffix, StringComparison.Ordinal))
            {
                var stem = filename[..^suffix.Length];
                yield return stem;
                if (stem.StartsWith("lib", StringComparison.Ordinal))
                    yield return stem[3..];
            }
        }
    }
}
