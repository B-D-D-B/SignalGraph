using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SignalGraph;
using SovereignTrust.Conductor.Packaging;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Utilities.Conduction;
using SovereignTrust.Foundation.Wrappers.Logging;


namespace SovereignTrust.Conductor.Native;

// This assembly and its canonical native dependencies live in a private load context.
// Only an opaque lifetime handle and BCL values cross the host boundary.
public sealed class NativeSession : IAsyncDisposable
{
    private EnvironmentRuntime? runtime;
    private readonly CancellationToken cancellation;
    private readonly object phase;
    private readonly string[] returnKeys;
    private bool executed;
    private bool disposed;
    private readonly SessionLogging logging;
    private readonly NativePackageCatalog catalog = new(Path.GetDirectoryName(typeof(NativeSession).Assembly.Location)!);

    private NativeSession(string roleJson, string phaseJson, string contentRoot,
        string[] returnKeys, CancellationToken cancellation, Func<string, string>? tokenProvider,
        SessionLogging logging)
    {
        this.logging = logging;
        this.cancellation = cancellation;
        this.returnKeys = returnKeys;
        phase = SignalGraph.ValueData.Parse(phaseJson);
        var role = SignalGraph.ValueData.Parse(roleJson);
        var environmentConfig = Paths.Read(role, "EnvironmentConfig") ?? SignalGraph.ValueData.Dictionary();
        var (lazyLoading, retryFailedResolution) = Loading(environmentConfig);
        Paths.Write(environmentConfig, "ContentRootPath", contentRoot);
        // Validate package selections before bootstrap can construct any selected adapter.
        var adapters = SignalGraph.ValueData.Items(Paths.Read(role, "Adapters")).Select(SelectAdapter).ToArray();
        var definition = SignalGraph.ValueData.Dictionary("Name", Paths.Read(role, "Name"),
            "Config", environmentConfig, "Steps", Array.Empty<object>());
        var bootstrapResult = EnvironmentInitializer.InitializeRuntime(definition, contentRoot,
            "SovereignTrust.Conductor.Native", ResolveType, InvokeAdapter, Hydrate,
            value => value as IDictionary ?? throw new ArgumentException("Native metadata requires a dictionary."),
            Bootstrap, Paths.Write, (value, path) => Paths.Read(value, path), null, Lifecycle,
            !adapters.Any(jacket =>
            {
                var parts = Convert.ToString(jacket["VirtualPath"])!.Split('.');
                return parts[2] == "Storage" && parts[4] == "Content";
            }));
        if (bootstrapResult.Failure() || bootstrapResult.Result is not EnvironmentRuntime selected)
            throw new InvalidOperationException("NativeBootstrapFailed: Native bootstrap failed. Inspect the private initialized Signal in the debugger for details.");
        runtime = selected;
        runtime.Conductor.ExecutionCancellation = cancellation;
        return;

        Signal Bootstrap(EnvironmentRuntime selectedRuntime)
        {
            runtime = selectedRuntime;
            selectedRuntime.Conductor.ExecutionCancellation = cancellation;
            if (tokenProvider is not null)
            {
                var resolvedRest = selectedRuntime.Conductor.GetFamily("Condenser").ResolveSlot("RestCondenser");
                if (resolvedRest.Failure()) return resolvedRest;
                var rest = resolvedRest.Result as RestCondenser
                    ?? throw new InvalidOperationException("Canonical REST condenser is unavailable.");
                rest.BearerTokenProvider = resource =>
                {
                    using var loggingScope = logging.Enter();
                    cancellation.ThrowIfCancellationRequested();
                    var acquired = Signal.Start("AcquireHostBearerToken", selectedRuntime.BootstrapSignal);
                    try
                    {
                        var token = tokenProvider(resource);
                        cancellation.ThrowIfCancellationRequested();
                        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException();
                        acquired.SetResult(token);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                    catch (Exception) { acquired.LogMessage("Critical", "Host credential token acquisition failed."); }
                    return acquired;
                };
            }
            foreach (var jacket in adapters)
            {
                var item = Signal.Start("NativeAdapterJacket", selectedRuntime.BootstrapSignal);
                item.SetJacket(jacket);
                var plan = SignalGraph.ValueData.Dictionary("Config", SignalGraph.ValueData.Dictionary(
                    "AdapterLoading", SignalGraph.ValueData.Dictionary("Mode", lazyLoading ? "Lazy" : "Eager",
                        "RetryFailedResolution", retryFailedResolution)));
                var registered = selectedRuntime.Conductor.InvokeFamily("Condenser", "Fab", "Invoke",
                    selectedRuntime.BootstrapSignal, plan, item);
                if (registered.Failure())
                    return registered;
            }
            return selectedRuntime.Conductor.InvokeFamily("Condenser", "Memory", "Generate",
                selectedRuntime.BootstrapSignal, selectedRuntime.Environment, selectedRuntime.EnvironmentSignal);
        }
    }

    private IDictionary SelectAdapter(object adapter)
    {
        if (adapter is not IDictionary jacket)
            throw new ArgumentException("Adapter configuration requires a dictionary.");
        var virtualPathParts = (Convert.ToString(jacket["VirtualPath"]) ?? "").Split('.');
        if (virtualPathParts.Length < 5)
            throw new ArgumentException("Adapter VirtualPath requires Kind, Adapter and Slot.");
        var alias = Convert.ToString(jacket["FullType"]);
        if (string.IsNullOrWhiteSpace(alias))
            alias = virtualPathParts[2] + "_" + virtualPathParts[3];
        var selection = alias == "Storage_EmbeddedFileSystem" ? null : catalog.Select(alias);
        if (selection is not null && (selection.Kind != virtualPathParts[2] || selection.Name != virtualPathParts[3]))
            throw new ArgumentException("Selected adapter identity does not match jacket Kind/Adapter.");
        return jacket;
    }
    public static object Create(string roleJson, string phaseJson, string contentRoot,
        string[] returnKeys, CancellationToken cancellation)
    {
        return Create(roleJson, phaseJson, contentRoot, returnKeys, cancellation, null!, null!, Path.Combine(AppContext.BaseDirectory, "logs"));
    }

    public static object Create(string roleJson, string phaseJson, string contentRoot,
        string[] returnKeys, CancellationToken cancellation, Func<string, string> tokenProvider)
    {
        return Create(roleJson, phaseJson, contentRoot, returnKeys, cancellation, tokenProvider, null!, Path.Combine(AppContext.BaseDirectory, "logs"));
    }

    public static object Create(string roleJson, string phaseJson, string contentRoot,
        string[] returnKeys, CancellationToken cancellation, Func<string, string>? tokenProvider,
        Func<int, string, bool>? console, string logRoot)
        => Create(roleJson, phaseJson, contentRoot, returnKeys, cancellation, tokenProvider, console, logRoot, []);

    public static object Create(string roleJson, string phaseJson, string contentRoot,
        string[] returnKeys, CancellationToken cancellation, Func<string, string>? tokenProvider,
        Func<int, string, bool>? console, string logRoot, string[] allowedLoggingAdapters)
    {
        SignalLogRouter.Install();
        var logging = new SessionLogging(console, logRoot, allowedLoggingAdapters);
        using var scope = logging.Enter();
        try
        {
            cancellation.ThrowIfCancellationRequested();
            var session = new NativeSession(roleJson, phaseJson, contentRoot, returnKeys, cancellation, tokenProvider, logging);
            logging.ResolveSink = name =>
            {
                var resolved = session.runtime!.Conductor.Resolve(name);
                return !resolved.Failure() && resolved.Result is ISignalLogSink sink ? sink : throw new ArgumentException("Unavailable logging sink capability.");
            };
            return session;
        }
        catch { logging.Close(); throw; }
    }

    private Type ResolveType(string name)
    {
        if (name == "Storage_EmbeddedFileSystem")
            return typeof(SovereignTrust.Foundation.Classes.Adapters.Storage.Storage_EmbeddedFileSystem);
        return SelectedType(catalog.Select(name));
    }

    private Type SelectedType(NativePackageCatalog.Adapter selected)
    {
        cancellation.ThrowIfCancellationRequested();
        var context = AssemblyLoadContext.GetLoadContext(typeof(NativeSession).Assembly)!;
        var assembly = context.LoadFromAssemblyName(new AssemblyName(selected.Assembly.FullName));
        var type = assembly.GetType(selected.ClrType, true)!;
        if (!typeof(SovereignTrust.Foundation.Wrappers.Adapters.IAdapterInvoker).IsAssignableFrom(type)
            && Invocation(type) is null)
            throw new InvalidOperationException("Selected adapter does not implement the canonical native interface.");
        return type;
    }

    private static MethodInfo? Invocation(Type type)
    {
        var method = type.GetMethod("Invoke", BindingFlags.Public | BindingFlags.Instance,
            [typeof(string), typeof(string), typeof(Signal), typeof(object), typeof(Signal)]);
        return method?.ReturnType == typeof(Signal) ? method : null;
    }

    private Signal InvokeAdapter(object instance, string slot, string activity, Signal conduction, object plan, Signal item)
    {
        cancellation.ThrowIfCancellationRequested();
        var selected = catalog.Select(instance.GetType().FullName!);
        if (instance.GetType() != SelectedType(selected))
            throw new NotSupportedException("Native invocation requires the exact package-selected canonical type.");
        var method = Invocation(instance.GetType())
            ?? throw new MissingMethodException("Selected native invocation ABI mismatch.");
        return method.CreateDelegate<Func<string, string, Signal, object, Signal, Signal>>(instance)
            (slot, activity, conduction, plan, item)
            ?? throw new InvalidOperationException("Selected adapter returned no canonical Signal.");
    }

    private static (bool Lazy, bool Retry) Loading(object environmentConfig)
    {
        if (environmentConfig is not IDictionary environment)
            throw new ArgumentException("EnvironmentConfig must be an object.");
        if (!environment.Contains("AdapterLoading"))
            return (true, false);
        var setting = Paths.Read(environmentConfig, "AdapterLoading");
        if (setting is not IDictionary loadingSettings)
            throw new ArgumentException("AdapterLoading must be an object.");
        var loadingMode = loadingSettings["Mode"];
        var retryFailedResolution = loadingSettings["RetryFailedResolution"];
        if (loadingSettings.Contains("Mode") && (loadingMode is not string text
            || !new[] { "Lazy", "Eager" }.Contains(text, StringComparer.OrdinalIgnoreCase))
            || loadingSettings.Contains("RetryFailedResolution") && retryFailedResolution is not bool)
            throw new ArgumentException("AdapterLoading requires Lazy/Eager Mode and boolean RetryFailedResolution.");
        return (!string.Equals(loadingMode as string, "Eager", StringComparison.OrdinalIgnoreCase), retryFailedResolution is true);
    }

    private Signal Hydrate(object configuration, object context)
    {
        if (runtime is null || context is not Signal signal)
            throw new ArgumentException("Native hydration requires a canonical context.");
        var request = Signal.Start("HydrateNativeConfiguration", signal);
        // Fab's merge uses List<object>; restore the JSON array carriers required by
        // native adapter Construct contracts. Configuration originates only from JSON;
        // the canonical Signal context is separate and is never cloned.
        request.SetJacketResult(SignalGraph.ValueData.Clone(configuration));
        var plan = SignalGraph.ValueData.Dictionary("Path", "%.@", "HydrationPlan", "@", "HydrationStyle", "Standard");
        // Source adapters normally receive a load-time standard pass before their deferred pass.
        var standard = runtime.Conductor.InvokeFamily("Condenser", "Hydration", "Invoke", signal, plan, request);
        if (standard.Failure()) return standard;
        request.SetJacketResult(standard.Result);
        Paths.Write(plan, "HydrationStyle", "Deferred");
        var deferred = runtime.Conductor.InvokeFamily("Condenser", "Hydration", "Invoke", signal, plan, request);
        deferred.MergeSignal(standard);
        return deferred;
    }

    private object? Lifecycle(string action, object request)
    {
        if (action == "Logging.EnterScope") return logging.Enter();
        if (action == "Logging.Configure") return logging.Configure(request);
        if (action == "Logging.GetConfiguration") return logging.Configuration("GetLoggingConfiguration");
        if (action == "PhaseIterationBegin" && Convert.ToInt64(Paths.Read(request, "Value", 0)) == 1
            && Convert.ToInt64(Paths.Read(Paths.Read(request, "Plan"), "RepeatCount", 0)) == -1)
            System.Console.Out.WriteLine("Ready: repeating phase entered.");
        if (action is "PhaseBegin" or "StepBegin")
        {
            cancellation.ThrowIfCancellationRequested();
            var activity = SignalGraph.ValueData.String(Paths.Read(request, "Plan"), "Activity");
            if (new[] { "InvokePhaseAsync", "AwaitPhase", "AwaitAllPhases", "GetPhaseStatus", "StopPhase" }
                .Contains(activity, StringComparer.OrdinalIgnoreCase)
                || Paths.Read(Paths.Read(request, "Plan"), "Config.Threading.Enabled") is true)
                throw new NotSupportedException("Native host plan lifecycle activity is not configured.");
        }
        return null;
    }

    public string Execute()
    {
        using var scope = logging.Enter();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (executed)
            throw new InvalidOperationException("Native session already executed.");
        executed = true;
        cancellation.ThrowIfCancellationRequested();
        var result = new PlanCondenser(runtime!.Conductor).InvokePhase(runtime.ConductionSignal,
            phase, runtime.EnvironmentSignal, returnKeys);
        cancellation.ThrowIfCancellationRequested();
        var successful = !result.Failure();
        return SignalGraph.ValueData.Json(SignalGraph.ValueData.Dictionary("Succeeded", successful,
            "HasResult", result.HasResult(), "Result", result.HasResult() ? result.Result : null,
            "FailureCode", successful ? null : "RuntimeFailed"));
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
            return;
        disposed = true;
        await logging.DrainAsync();
        using var scope = logging.Enter();
        try
        {
        if (runtime is not null)
        {
            if (runtime.Conductor.Tasks.Tasks.Count != 0 || runtime.Conductor.Tasks.Pools.Count != 0)
                throw new InvalidOperationException("Native task cleanup requires its configured host.");
            foreach (var slot in runtime.Conductor.Slots)
                if (runtime.Conductor.GetRegistration(slot)?.Instance is IDisposable disposable
                    && !logging.DeferDisposal(disposable)) disposable.Dispose();
            runtime = null;
        }
        return;
        }
        finally { runtime = null; logging.Close(); }
    }
}

// A single canonical logger owns no session registry. Immutable frames follow ExecutionContext.
internal sealed class SignalLogRouter : ISignalEntryLogger
{
    internal sealed record Frame(SessionLogging Session, int Depth);
    internal static readonly AsyncLocal<Frame?> Current = new();
    private static readonly object Ownership = new();
    private static readonly SignalLogRouter Instance = new();
    [ThreadStatic] private static bool emitting;
    internal static readonly AsyncLocal<bool> Suppressed = new();

    internal static void Install()
    {
        lock (Ownership)
        {
            if (Signal.Logger is null) Signal.Logger = Instance;
            else if (!ReferenceEquals(Signal.Logger, Instance)) throw new InvalidOperationException("NativeLoggerOwnershipConflict");
        }
    }

    internal static IDisposable Enter(SessionLogging session)
    {
        Install();
        var previous = Current.Value;
        var frame = new Frame(session, previous?.Session == session ? previous.Depth + 1 : 0);
        Current.Value = frame;
        return new Restore(previous, frame, true);
    }

    private sealed class Restore(Frame? previous, Frame frame, bool unconditional) : IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (unconditional || ReferenceEquals(Current.Value, frame)) Current.Value = previous;
        }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        var previous = Current.Value;
        if (previous is null) return null;
        var frame = previous with { Depth = previous.Depth + 1 };
        Current.Value = frame;
        return new Restore(previous, frame, false);
    }
    public bool IsEnabled(LogLevel level) => Current.Value?.Session.Enabled(level) == true;
    public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (Suppressed.Value || emitting || Current.Value is not { } frame) return;
        emitting = true;
        try { frame.Session.Emit(level, frame.Depth, () => formatter(state, exception), exception); }
        catch { /* Optional diagnostics never alter a business Signal. */ }
        finally { emitting = false; }
    }
    public void LogEntry(Signal signal, SignalEntry entry)
    {
        if (Suppressed.Value || emitting || Current.Value is not { } frame) return;
        emitting = true;
        try { frame.Session.Emit(entry.Level == "Critical" ? LogLevel.Critical : entry.Level == "Warning" ? LogLevel.Warning : LogLevel.Information,
            frame.Depth, () => entry.Message, entry.Exception, signal, entry); }
        catch { }
        finally { emitting = false; }
    }
}

internal sealed class SessionLogging
{
    private sealed record Policy(LogLevel Minimum = LogLevel.Warning, bool Console = true, bool File = false,
        string Name = "signal.log", string Format = "Text", string Message = "Omit", int Version = 1, string Metadata = "Omit");
    private readonly object sync = new();
    private readonly Func<int, string, bool>? console;
    private readonly string root;
    private readonly string sessionId = Guid.NewGuid().ToString("N");
    private Policy policy = new();
    private bool closed, draining, consoleAvailable, fileAvailable;
    private long failures;
    private readonly HashSet<string> allowedAdapters;
    private readonly Dictionary<ISignalLogSink, SinkLease> leases = new(ReferenceEqualityComparer.Instance);
    private Dictionary<string, SinkLease> active = new(StringComparer.Ordinal);
    internal Func<string, ISignalLogSink>? ResolveSink;
    private long generation;

    internal SessionLogging(Func<int, string, bool>? console, string root, string[] allowedAdapters)
    {
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("Native log root must be absolute.");
        this.root = Path.GetFullPath(root); this.console = console; consoleAvailable = console is not null;
        this.allowedAdapters = new(allowedAdapters, StringComparer.Ordinal);
    }
    internal IDisposable Enter() => SignalLogRouter.Enter(this);
    internal bool Enabled(LogLevel level)
    { lock (sync) return !closed && level >= LogLevel.Trace && level < LogLevel.None && level >= policy.Minimum; }
    internal void Close() { lock (sync) { closed = true; consoleAvailable = fileAvailable = false; } }
    private string FilePath(Policy selected) => Path.Combine(root, sessionId, selected.Name);

    private static void SafeComponents(string path)
    {
        for (var current = new DirectoryInfo(Path.GetDirectoryName(path)!); current is not null; current = current.Parent)
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Reparse log path.");
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Reparse log path.");
    }

    internal object Configure(object request)
    {
        if (request is not IDictionary config) throw new ArgumentException();
        if (config["Version"] is not (int or long) || Convert.ToInt64(config["Version"]) is not (1 or 2)) throw new ArgumentException();
        var version = Convert.ToInt32(config["Version"]);
        var keys = version == 1 ? new[] { "Version", "MinimumLevel", "ConsoleEnabled", "FileEnabled", "FileName", "Format", "MessageMode" }
            : new[] { "Version", "MinimumLevel", "Sinks", "FileName", "Format", "MessageMode", "MetadataMode" };
        foreach (var key in config.Keys) if (key is not string text || !keys.Contains(text, StringComparer.Ordinal)) throw new ArgumentException();
        string Text(string key, string fallback) => !config.Contains(key) ? fallback : config[key] as string ?? throw new ArgumentException();
        bool Bool(string key, bool fallback) => !config.Contains(key) ? fallback : config[key] is bool value ? value : throw new ArgumentException();
        var minimum = Text("MinimumLevel", "Warning");
        if (!Enum.GetNames<LogLevel>().Contains(minimum, StringComparer.Ordinal)) throw new ArgumentException();
        var name = Text("FileName", "signal.log");
        var stem = name.Split('.')[0];
        if (name.Length is < 1 or > 64 || name.StartsWith('.') || name.Contains("..")
            || !Regex.IsMatch(name, @"\A[A-Za-z0-9_-][A-Za-z0-9_.-]*\.log\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))
            || Regex.IsMatch(stem, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))) throw new ArgumentException();
        var format = Text("Format", "Text"); var message = Text("MessageMode", "Omit");
        if (format is not ("Text" or "JsonLines") || message is not ("Omit" or "Redacted")) throw new ArgumentException();
        var metadata = version == 2 ? Text("MetadataMode", "Omit") : "Omit";
        if (metadata is not ("Omit" or "Redacted")) throw new ArgumentException();
        string[] sinkNames = [];
        if (version == 2)
        {
            if (config["Sinks"] is not Array names || names.Length is < 1 or > 8) throw new ArgumentException();
            sinkNames = names.Cast<object>().Select(value => value is string id && id.Length is > 0 and <= 128 ? id : throw new ArgumentException()).ToArray();
            if (sinkNames.Distinct(StringComparer.Ordinal).Count() != sinkNames.Length) throw new ArgumentException();
        }
        var selected = new Policy(Enum.Parse<LogLevel>(minimum), version == 1 ? Bool("ConsoleEnabled", true) : sinkNames.Contains("Console"),
            version == 1 ? Bool("FileEnabled", false) : sinkNames.Contains("File"), name, format, message, version, metadata);
        var path = Path.GetFullPath(FilePath(selected));
        if (!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException();
        if (selected.File) SafeComponents(path); // Invalid/reparse policy fails before any mutation or filesystem effect.
        var candidates = new Dictionary<string, ISignalLogSink>(StringComparer.Ordinal);
        foreach (var id in sinkNames.Where(id => id is not ("Console" or "File")))
        {
            if (!allowedAdapters.Contains(id)) throw new ArgumentException();
            var sink = ResolveSink?.Invoke(id) ?? throw new ArgumentException();
            if (!sink.PrepareLogging()) throw new ArgumentException();
            if (candidates.Values.Any(value => ReferenceEquals(value, sink))) throw new ArgumentException();
            candidates.Add(id, sink);
        }
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closed || draining, this);
            if (leases.Count + candidates.Values.Count(sink => !leases.ContainsKey(sink)) > allowedAdapters.Count) throw new ArgumentException();
            policy = selected; consoleAvailable = selected.Console && console is not null; fileAvailable = selected.File;
            generation++;
            foreach (var lease in leases.Values) lease.Replace(generation, false);
            active = new(StringComparer.Ordinal);
            foreach (var (id, sink) in candidates)
            {
                if (!leases.TryGetValue(sink, out var lease))
                {
                    lease = new SinkLease(sync, sink, () => failures++); leases.Add(sink, lease);
                }
                lease.Replace(generation, true); active.Add(id, lease);
            }
            if (fileAvailable)
            {
                try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); SafeComponents(path); using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read); }
                catch { fileAvailable = false; failures++; }
            }
            return Configuration("ConfigureLogging");
        }
    }

    internal object Configuration(string activity)
    {
        lock (sync)
            return SignalGraph.ValueData.Dictionary("Activity", activity, "Applied", activity == "ConfigureLogging", "Version", policy.Version,
                "MinimumLevel", policy.Minimum.ToString(), "ConsoleEnabled", policy.Console, "FileEnabled", policy.File,
                "FileName", policy.Name, "Format", policy.Format, "MessageMode", policy.Message,
                "ConsoleAvailable", consoleAvailable, "FileAvailable", fileAvailable, "SinkFailureCount", failures,
                "MetadataMode", policy.Metadata, "Sinks", active.Select(pair => SignalGraph.ValueData.Dictionary("Name", pair.Key,
                    "Available", pair.Value.Available, "PendingCount", pair.Value.Pending, "DroppedCount", pair.Value.Dropped,
                    "PriorBatchInFlight", pair.Value.PriorBatchInFlight)).ToArray());
    }

    private static string? Redact(Func<string> message)
    {
        try
        {
            var raw = message(); raw = raw[..Math.Min(raw.Length, 4096)];
            raw = new string(raw.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            raw = Regex.Replace(raw, @"\b(?:authorization\s*[:=]\s*(?:bearer\s+)?|bearer\s+)[^\s,;]+", "Authorization=[REDACTED]", options, TimeSpan.FromMilliseconds(50));
            raw = Regex.Replace(raw, @"\b(password|secret|token)\s*[:=]\s*(?:""[^""]*""|'[^']*'|[^\s,;]+)", "$1=[REDACTED]", options, TimeSpan.FromMilliseconds(50));
            raw = Regex.Replace(raw, @"https?://[^\s<>""']+", match =>
            {
                if (!Uri.TryCreate(match.Value, UriKind.Absolute, out var uri)) return "[REDACTED_URI]";
                return uri.GetLeftPart(UriPartial.Authority).Replace(uri.UserInfo + "@", "", StringComparison.Ordinal) + uri.AbsolutePath
                    + (uri.Query.Length > 0 ? "?[REDACTED]" : "") + (uri.Fragment.Length > 0 ? "#[REDACTED]" : "");
            }, options, TimeSpan.FromMilliseconds(50));
            return raw[..Math.Min(raw.Length, 4096)];
        }
        catch { return null; }
    }

    internal void Emit(LogLevel level, int depth, Func<string> message, Exception? exception, Signal? signal = null, SignalEntry? entry = null)
    {
        lock (sync)
        {
            if (!Enabled(level)) return;
            var timestamp = entry?.CreatedDate.ToUniversalTime() ?? DateTime.UtcNow;
            var fields = new Dictionary<string, object> { ["timestamp"] = timestamp.ToString("O"), ["levelNumber"] = (int)level,
                ["level"] = level.ToString(), ["sessionId"] = sessionId, ["scopeDepth"] = depth };
            if (policy.Message == "Redacted" && Redact(message) is { } text) fields["message"] = text;
            if (exception is not null) fields["exceptionType"] = exception.GetType().Name[..Math.Min(exception.GetType().Name.Length, 128)];
            if (signal is not null && Guid.TryParse(signal.Id, out var id)) fields["signalId"] = id.ToString();
            if (policy.Metadata == "Redacted" && signal is not null)
            {
                if (Redact(() => signal.Name ?? "") is { } signalName) fields["signalName"] = signalName[..Math.Min(signalName.Length, 128)];
                fields["tags"] = Array.AsReadOnly((entry?.Tags ?? []).Take(8).Select(tag => Redact(() => tag ?? "") ?? "").Select(tag => tag[..Math.Min(tag.Length, 64)]).ToArray());
            }
            string Render() => policy.Format == "JsonLines" ? JsonSerializer.Serialize(fields)
                : string.Join(" ", fields.Select(pair => pair.Key + "=" + JsonSerializer.Serialize(pair.Value)));
            var line = Render();
            if (line.Length > 8192) { fields.Remove("message"); fields.Remove("signalName"); fields.Remove("tags"); line = Render(); }
            var record = new SignalLogRecord(timestamp, (int)level, level.ToString(), sessionId, depth,
                fields.GetValueOrDefault("message") as string, fields.GetValueOrDefault("exceptionType") as string,
                fields.GetValueOrDefault("signalId") as string, fields.GetValueOrDefault("signalName") as string,
                fields.GetValueOrDefault("tags") as IReadOnlyList<string>);
            if (consoleAvailable)
            {
                bool accepted; try { accepted = console!((int)level, line); } catch { accepted = false; }
                if (!accepted) { consoleAvailable = false; failures++; }
            }
            if (fileAvailable)
            {
                try { var path = FilePath(policy); SafeComponents(path); File.AppendAllText(path, line + Environment.NewLine); }
                catch { fileAvailable = false; failures++; }
            }
            foreach (var lease in active.Values) lease.Enqueue(record);
        }
    }

    internal async Task DrainAsync()
    {
        SinkLease[] all;
        lock (sync) { draining = true; all = leases.Values.ToArray(); foreach (var lease in all) lease.StopAdmission(); }
        var completion = Task.WhenAll(all.Select(lease => lease.Completion));
        try { await completion.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException)
        {
            lock (sync) foreach (var lease in all) lease.CancelClose();
            try { await completion.WaitAsync(TimeSpan.FromMilliseconds(100)); } catch (TimeoutException) { }
        }
    }
    internal bool DeferDisposal(IDisposable adapter)
    {
        lock (sync)
        {
            if (adapter is not ISignalLogSink sink || !leases.TryGetValue(sink, out var lease) || lease.Completion.IsCompleted) return false;
            _ = lease.Completion.ContinueWith(_ => { try { adapter.Dispose(); } catch { } }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return true;
        }
    }
}

// One bounded worker per adapter instance across all policy generations.
internal sealed class SinkLease
{
    private readonly object sync;
    private readonly ISignalLogSink sink;
    private readonly Action failure;
    private readonly Queue<SignalLogRecord> queue = new();
    private readonly SemaphoreSlim ready = new(0, 1);
    private CancellationTokenSource? sending;
    private long generation, sendingGeneration;
    private bool available, closing, inFlight;
    internal long Dropped { get; private set; }
    internal int Pending => queue.Count;
    internal bool Available => available && !closing;
    internal bool PriorBatchInFlight => inFlight && sendingGeneration != generation;
    internal Task Completion { get; }
    internal SinkLease(object sync, ISignalLogSink sink, Action failure)
    {
        this.sync = sync; this.sink = sink; this.failure = failure;
        if (ExecutionContext.IsFlowSuppressed()) Completion = Task.Run(Work);
        else { using (ExecutionContext.SuppressFlow()) Completion = Task.Run(Work); }
    }
    private void Wake() { if (ready.CurrentCount == 0) ready.Release(); }
    internal void Replace(long next, bool enabled)
    {
        Dropped += queue.Count; queue.Clear(); generation = next; available = enabled;
        CancelSending(); Wake();
    }
    internal void Enqueue(SignalLogRecord record)
    {
        if (!Available) return;
        if (queue.Count >= 128) { Dropped++; return; }
        queue.Enqueue(record); Wake();
    }
    internal void StopAdmission() { closing = true; Wake(); }
    internal void CancelClose() { Dropped += queue.Count; queue.Clear(); CancelSending(); Wake(); }
    private void CancelSending()
    {
        if (sending is not null) _ = sending.CancelAsync().ContinueWith(task => { _ = task.Exception; }, TaskScheduler.Default);
    }
    private async Task Work()
    {
        while (true)
        {
            await ready.WaitAsync();
            SignalLogRecord[] batch; long selected; CancellationTokenSource cancellation;
            lock (sync)
            {
                if (queue.Count == 0) { if (closing) return; continue; }
                selected = generation; batch = new SignalLogRecord[Math.Min(16, queue.Count)];
                for (var i = 0; i < batch.Length; i++) batch[i] = queue.Dequeue();
                sending = cancellation = new(); sendingGeneration = selected; inFlight = true;
            }
            bool accepted = false; bool counted = false; Task<bool>? operation = null;
            try
            {
                SignalLogRouter.Suppressed.Value = true;
                operation = sink.EmitBatchAsync(Array.AsReadOnly(batch), cancellation.Token).AsTask();
                accepted = await operation.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch
            {
                lock (sync) { Fail(selected); counted = true; }
                lock (sync) CancelSending();
                // Observe the one existing operation before any successor send/disposal.
                if (operation is not null) try { await operation; } catch { }
            }
            finally { SignalLogRouter.Suppressed.Value = false; }
            lock (sync)
            {
                if (!accepted && !counted) Fail(selected);
                sending = null; inFlight = false; cancellation.Dispose();
                if (queue.Count > 0 || closing) Wake();
            }
        }
    }
    private void Fail(long selected)
    {
        failure();
        if (generation == selected) { available = false; Dropped += queue.Count; queue.Clear(); }
    }
}
