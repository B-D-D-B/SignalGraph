param([string]$PackageDirectory="$PSScriptRoot/../../Src/CSharp/bin/Release",[ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')][string]$PackageVersion='3.0.1-idict.1',[string]$WorkRoot,[string]$DependencyFeed,[switch]$PrepareOnly)
$ErrorActionPreference='Stop';$packageDirectory=(Resolve-Path -LiteralPath $PackageDirectory).Path
$temporary=if($WorkRoot){[IO.Path]::GetFullPath($WorkRoot)}else{Join-Path ([IO.Path]::GetTempPath()) ('signalgraph-smoke-'+[guid]::NewGuid().ToString('N'))}
if(Test-Path -LiteralPath $temporary){throw 'Package consumer work root must be new/absent'};[void][IO.Directory]::CreateDirectory($temporary)
$version=[Security.SecurityElement]::Escape($PackageVersion)
[IO.File]::WriteAllText("$temporary/Smoke.csproj",("<Project Sdk='Microsoft.NET.Sdk'><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><PackageReference Include='SovereignTrust.SignalGraph' Version='$version'/></ItemGroup></Project>"))
@'
using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using SignalGraph;
using Newtonsoft.Json.Linq;
using Microsoft.Extensions.Logging;

static class Probe
{
    static void Need(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void Good(Signal signal) => Need(!signal.Failure(), string.Join(" | ", signal.Entries.Select(e => e.Exception?.GetType().FullName + ":" + e.Message)));
    static string TypeName(Type t) => t.IsGenericParameter ? "!" + t.GenericParameterPosition : t.IsByRef ? TypeName(t.GetElementType()!) + "&" : t.IsArray ? TypeName(t.GetElementType()!) + "[" + new string(',', t.GetArrayRank() - 1) + "]" : t.IsGenericType ? t.GetGenericTypeDefinition().FullName + "<" + string.Join(",", t.GetGenericArguments().Select(TypeName)) + ">" : t.FullName ?? t.Name;
    static string Parameters(MethodBase method) => string.Join(",", method.GetParameters().Select(p => TypeName(p.ParameterType) + ":" + p.Attributes + ":" + (p.HasDefaultValue ? Convert.ToString(p.RawDefaultValue, System.Globalization.CultureInfo.InvariantCulture) ?? "<null>" : "<none>")));
    static string[] Surface(Assembly assembly)
    {
        var rows = new List<string>(); const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var t in assembly.GetExportedTypes())
        {
            rows.Add("T:" + TypeName(t) + ":" + t.Attributes + ":" + (t.BaseType == null ? "" : TypeName(t.BaseType)) + ":" + string.Join(",", t.GetInterfaces().Select(TypeName).OrderBy(x => x, StringComparer.Ordinal)));
            foreach (var c in t.GetConstructors(flags)) rows.Add("C:" + TypeName(t) + ":" + c.Attributes + ":" + Parameters(c));
            foreach (var m in t.GetMethods(flags)) rows.Add("M:" + TypeName(t) + ":" + m.Name + ":" + m.Attributes + ":" + TypeName(m.ReturnType) + ":" + Parameters(m) + ":" + string.Join(";", m.GetGenericArguments().Select(g => g.GenericParameterAttributes + "=" + string.Join(",", g.GetGenericParameterConstraints().Select(TypeName).OrderBy(x => x, StringComparer.Ordinal)))));
            foreach (var f in t.GetFields(flags)) rows.Add("F:" + TypeName(t) + ":" + f.Name + ":" + f.Attributes + ":" + TypeName(f.FieldType));
            foreach (var p in t.GetProperties(flags)) rows.Add("P:" + TypeName(t) + ":" + p.Name + ":" + TypeName(p.PropertyType) + ":" + p.CanRead + ":" + p.CanWrite + ":" + string.Join(",", p.GetIndexParameters().Select(i => TypeName(i.ParameterType))));
            foreach (var e in t.GetEvents(flags)) rows.Add("E:" + TypeName(t) + ":" + e.Name + ":" + TypeName(e.EventHandlerType!));
        }
        return rows.OrderBy(x => x, StringComparer.Ordinal).ToArray();
    }
    sealed class InspectContext : AssemblyLoadContext
    {
        readonly Dictionary<string, string> dependencies;
        public InspectContext(string name, Dictionary<string, string> dependencies) : base(name, true) { this.dependencies = dependencies; }
        protected override Assembly? Load(AssemblyName name) => name.Name != null && dependencies.TryGetValue(name.Name, out var path) ? LoadFromAssemblyPath(path) : null;
    }
    static object Identity(Assembly assembly) => new { assembly.FullName, Path = assembly.Location, Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly.Location))), ALC = AssemblyLoadContext.GetLoadContext(assembly)?.Name };
    public static int Main(string[] args)
    {
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal); for (int i = 0; i < args.Length; i += 2) inputs.Add(args[i], args[i + 1]);
        var checks = new List<object>();
        try
        {
            var sg = typeof(Signal).Assembly;
            if (inputs.TryGetValue("--expected-new-hash", out var expected)) Need(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sg.Location))) == expected, "Actual NuGet-resolved replacement hash");
            Need(sg.GetName().Version?.ToString() == "3.0.0.0", "One ABI family");
            var canonical = Signal.Start("canonical"); Need(ReferenceEquals(canonical, canonical.LogInformation("works", null)), "logger identity");
            var root = Signal.Start("root"); Good(Mutations.AddPathToDictionary(root, "*.#.child.@.value", 42)); Need(Equals(SignalPath.Resolve(source: root, path: "*.#.child.@.value").Signal.Result, 42), "path");
            Need(Signal.FromJson(root.ToGraphJson()).Pointer is Graph, "original graph roundtrip"); checks.Add(new { Id = "OriginalPackageSmoke", Pass = true });
            var filter = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["Name"] = "Owned" }; var session = Signal.Start("session"); session.CreateGraph(); session.SetResult(new Dictionary<string, object> { ["Id"] = "owned" });
            var sent = Signal.Start("sent"); sent.SetJacketResult(filter); Good(Mutations.AddPathToDictionary(sent, "*.#.Data", filter)); Good(Mutations.AddPathToDictionary(session, "*.#.Data", filter)); Good(Mutations.AddPathToDictionary(sent, "*.#.Session", session));
            var graph = (Graph)sent.GetPointer(); Need(ReferenceEquals(graph.Grid["Session"], session) && ReferenceEquals(((Signal)graph.Grid["Data"]).GetResult(), filter) && ReferenceEquals(((Signal)((Graph)session.GetPointer()).Grid["Data"]).GetResult(), filter), "generic W4 reference route"); checks.Add(new { Id = "GenericLiveReferences", Pass = true });
            IDictionary quoted = new Dictionary<string, object>(); Good(Mutations.AddPathToDictionary(quoted, "\"Parent.Key\".\"Child.Key\"", false)); Need(Equals(SignalPath.Resolve(source: quoted, path: "\"Parent.Key\".\"Child.Key\"").Signal.Result, false), "inherited quoted false"); checks.Add(new { Id = "InheritedQuotedWrite", Pass = true });
            int abiRows = 0;
            if (inputs.TryGetValue("--historical85339", out var baseline))
            {
                var dependencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [typeof(JObject).Assembly.GetName().Name!] = typeof(JObject).Assembly.Location, [typeof(ILogger).Assembly.GetName().Name!] = typeof(ILogger).Assembly.Location };
                var oldContext = new InspectContext("historical-metadata-only", dependencies); var newContext = new InspectContext("replacement-metadata-only", dependencies);
                try { var old = oldContext.LoadFromAssemblyPath(Path.GetFullPath(baseline)); var current = newContext.LoadFromAssemblyPath(sg.Location); var before = Surface(old); var after = Surface(current); abiRows = before.Length; Need(before.SequenceEqual(after, StringComparer.Ordinal), "Public ABI mismatch: " + string.Join(" | ", before.Except(after).Select(x => "REMOVED:" + x).Concat(after.Except(before).Select(x => "ADDED:" + x)))); }
                finally { oldContext.Unload(); newContext.Unload(); }
                checks.Add(new { Id = "HistoricalPublicABIReflectionOnly", Pass = true });
            }
            var result = new { Pass = checks.Count, Fail = 0, Total = checks.Count, Checks = checks, AbiRows = abiRows, Assemblies = new[] { Identity(sg), Identity(typeof(JObject).Assembly), Identity(typeof(ILogger).Assembly) }, InformationalVersion = sg.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion, ProviderCalls = 0, HistoricalAssemblyExecuted = false };
            if (inputs.TryGetValue("--output", out var output)) File.WriteAllText(output, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("Package consumer " + checks.Count + "/0/" + checks.Count + "; ABI rows=" + abiRows); return 0;
        }
        catch (Exception e)
        {
            if (inputs.TryGetValue("--output", out var output)) File.WriteAllText(output, JsonSerializer.Serialize(new { Pass = checks.Count, Fail = 1, Total = checks.Count + 1, Checks = checks, Error = e.ToString(), ProviderCalls = 0 }, new JsonSerializerOptions { WriteIndented = true }));
            Console.Error.WriteLine(e); return 1;
        }
    }
}
'@ | Set-Content -LiteralPath "$temporary/Program.cs" -Encoding utf8
$packageSource=[Security.SecurityElement]::Escape($packageDirectory)
$secondary=if($DependencyFeed){"<add key='owned-dependencies' value='$([Security.SecurityElement]::Escape([IO.Path]::GetFullPath($DependencyFeed)))'/>"}else{"<add key='nuget.org' value='https://api.nuget.org/v3/index.json'/>"}
[IO.File]::WriteAllText("$temporary/NuGet.Config","<configuration><packageSources><clear/><add key='selected-package' value='$packageSource'/>$secondary</packageSources></configuration>")
@{WorkRoot=$temporary;PackageVersion=$PackageVersion;PackageDirectory=$packageDirectory;Offline=[bool]$DependencyFeed;PrepareOnly=[bool]$PrepareOnly}|ConvertTo-Json|Set-Content -LiteralPath "$temporary/prepared.json"
if($PrepareOnly){Write-Output "Prepared package consumer at $temporary";return}
& dotnet restore "$temporary/Smoke.csproj" --configfile "$temporary/NuGet.Config" --packages "$temporary/packages" -p:NuGetAudit=false
if($LASTEXITCODE-ne0){throw 'Smoke restore failed'}
& dotnet run --project "$temporary/Smoke.csproj" -c Release --no-restore -p:UseSharedCompilation=false
if($LASTEXITCODE-ne0){throw 'Smoke run failed'}
Write-Output "Isolated consumer retained at $temporary"
