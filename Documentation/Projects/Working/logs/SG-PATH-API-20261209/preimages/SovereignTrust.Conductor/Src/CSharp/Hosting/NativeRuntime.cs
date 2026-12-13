using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using System.Text.Json;
using Azure.Core;
using SovereignTrust.Conductor.Packaging;

namespace SovereignTrust.Conductor.Hosting;

public sealed class NativeRuntimeFactory : IApplicationRuntimeFactory
{
    private readonly Func<int, string, bool>? console;
    private readonly string logRoot;
    private readonly string[] allowedLoggingAdapters;
    public NativeRuntimeFactory(Func<int, string, bool>? console = null, string? logRoot = null,
        IReadOnlyCollection<string>? allowedLoggingAdapters = null)
    {
        this.console = console;
        this.logRoot = logRoot ?? Path.Combine(AppContext.BaseDirectory, "logs");
        if (!Path.IsPathFullyQualified(this.logRoot)) throw new ArgumentException("Native log root must be absolute.");
        this.allowedLoggingAdapters = allowedLoggingAdapters?.ToArray() ?? [];
        if (this.allowedLoggingAdapters.Any(id => id.Length is < 1 or > 128 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
            || this.allowedLoggingAdapters.Distinct(StringComparer.Ordinal).Count() != this.allowedLoggingAdapters.Length)
            throw new ArgumentException("Invalid allowed logging adapter slots.");
    }
    private static readonly string NativeDirectory = Path.Combine(AppContext.BaseDirectory, "native");
    private static readonly Lazy<Type> SessionType = new(() =>
    {
        var context = new NativeLoadContext(NativeDirectory);
        return context.LoadFromAssemblyPath(Path.Combine(NativeDirectory, "SovereignTrust.Conductor.Native.dll"))
            .GetType("SovereignTrust.Conductor.Native.NativeSession", true)!;
    });

    public bool IsAvailable => File.Exists(Path.Combine(NativeDirectory, "SovereignTrust.Conductor.Native.dll"));

    public ValueTask<IApplicationRuntime> CreateAsync(AppSelection selection, TokenCredential credential,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsAvailable)
            throw new HostException("NativeRuntimeUnavailable", "Native consumer is not installed.");
        var plan = selection.Plan;
        JsonElement phase;
        if (plan.TryGetProperty("Steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
            phase = plan;
        else if (plan.TryGetProperty("Phases", out var phases) && phases.ValueKind == JsonValueKind.Array
            && phases.GetArrayLength() == 1) phase = phases[0];
        else throw new HostException("NativePlanUnsupported", "Native serial host requires one declared phase or direct steps.");
        var selectedReturnKeys = plan.TryGetProperty("ReturnKeys", out var returnKeys)
            && returnKeys.ValueKind == JsonValueKind.Array
            ? returnKeys.EnumerateArray().Select(x => x.GetString()
                ?? throw new HostException("InvalidReturnKeys", "Return keys must be strings.")).ToArray()
            : Array.Empty<string>();
        // The supplied credential stays in the host; only its bearer string crosses the private boundary.
        string AcquireToken(string resource)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Uri.TryCreate(resource, UriKind.Absolute, out var audience) || audience.Scheme != Uri.UriSchemeHttps
                || !string.IsNullOrEmpty(audience.UserInfo) || !string.IsNullOrEmpty(audience.Query) || !string.IsNullOrEmpty(audience.Fragment))
                throw new ArgumentException("Native bearer resource requires an absolute HTTPS audience.");
            var scope = resource.TrimEnd('/') + "/.default";
            var access = credential.GetToken(new TokenRequestContext([scope]), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(access.Token)) throw new InvalidOperationException("Host credential returned no bearer token.");
            return access.Token;
        }
        var create = SessionType.Value.GetMethod("Create", [typeof(string), typeof(string), typeof(string),
            typeof(string[]), typeof(CancellationToken), typeof(Func<string, string>), typeof(Func<int, string, bool>), typeof(string), typeof(string[])])!;
        var session = Invoke(create, null,
            [selection.Role.GetRawText(), phase.GetRawText(), selection.ContentRoot, selectedReturnKeys, cancellationToken,
                (Func<string, string>)AcquireToken, console, logRoot, allowedLoggingAdapters])!;
        return ValueTask.FromResult<IApplicationRuntime>(new NativeRuntime(session));
    }

    private sealed class NativeRuntime(object session) : IApplicationRuntime
    {
        public async Task<RuntimeResult> ExecuteAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Native phase dispatch is synchronous; retain ownership until it completes.
            var resultJson = (string)(await Task.Run(() => Invoke(session.GetType().GetMethod("Execute")!, session, [])))!;
            using var result = JsonDocument.Parse(resultJson);
            var root = result.RootElement;
            var hasResult = root.GetProperty("HasResult").GetBoolean();
            return new(root.GetProperty("Succeeded").GetBoolean(), hasResult,
                hasResult ? root.GetProperty("Result").Clone() : null,
                root.GetProperty("FailureCode").GetString());
        }

        public ValueTask DisposeAsync() => ((IAsyncDisposable)session).DisposeAsync();
    }

    private static object? Invoke(MethodInfo method, object? target, object?[] arguments)
    {
        try
        {
            return method.Invoke(target, arguments);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }

    private sealed class NativeLoadContext : AssemblyLoadContext
    {
        private readonly NativePackageCatalog catalog;
        private readonly Dictionary<string, Assembly> loaded = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> framework = new(StringComparer.OrdinalIgnoreCase);
        private readonly object loadSync = new();

        internal NativeLoadContext(string directory) : base("Conductor.Native", false)
        {
            catalog = new(directory);
            foreach (var asset in catalog.Shared.Values) catalog.Verify(asset);
            // TPA includes application assemblies. Only the selected core runtime directory is trusted here.
            var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
            foreach (var path in ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), runtimeDirectory, StringComparison.OrdinalIgnoreCase))
                    framework.TryAdd(Path.GetFileNameWithoutExtension(path), path);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            lock (loadSync)
            {
                var asset = catalog.Managed(assemblyName);
                if (asset is not null)
                {
                    if (loaded.TryGetValue(asset.FullName, out var loadedAssembly))
                        return loadedAssembly;
                    var selectedAssembly = LoadFromAssemblyPath(catalog.Verify(asset));
                    loaded.Add(asset.FullName, selectedAssembly);
                    return selectedAssembly;
                }
                if (assemblyName.Name is not null && framework.TryGetValue(assemblyName.Name, out var path))
                {
                    var frameworkIdentity = AssemblyName.GetAssemblyName(path);
                    var requestedToken = assemblyName.GetPublicKeyToken() ?? [];
                    if ((assemblyName.Version is null || assemblyName.Version <= frameworkIdentity.Version)
                        && requestedToken.SequenceEqual(frameworkIdentity.GetPublicKeyToken() ?? [])
                        && (string.IsNullOrEmpty(assemblyName.CultureName) || assemblyName.CultureName == frameworkIdentity.CultureName))
                        return Default.LoadFromAssemblyPath(path);
                }
                throw new FileNotFoundException("Assembly is not declared in the selected native package/runtime: " + assemblyName.Name);
            }
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName)
        {
            var asset = catalog.Native(unmanagedDllName)
                ?? throw new DllNotFoundException("Native import is not declared in the selected package: " + unmanagedDllName);
            return LoadUnmanagedDllFromPath(catalog.Verify(asset, false));
        }
    }
}
