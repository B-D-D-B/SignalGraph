using System.Collections;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using SovereignTrust.Conductor.Hosting;
using SovereignTrust.Conductor.Packaging;
using Xunit;
using Xunit.Abstractions;

namespace Conductor.Tests;

// An executable test fixture gives each lazy/eager assertion a genuinely fresh ALC/process.
// It is never packaged or referenced by production.
public sealed class NativeAdapterLoadingTests(ITestOutputHelper evidence)
{
    [Theory]
    [InlineData("MissingDependency")]
    [InlineData("MissingType")]
    [InlineData("WrongIdentity")]
    public async Task SelectedLoaderNegatives(string fixture) => await NegativeChild(fixture);

    [Theory]
    [InlineData("Lazy")]
    [InlineData("Eager")]
    public async Task FreshProcessUsesPreRegistrationFactoryAndCanonicalCache(string mode) =>
        await Child(mode, false);

    [Fact]
    public async Task MissingUnusedProviderDirectoryDoesNotPreventStartupOrLifecycleDemand() =>
        await Child("Lazy", true);

    [Fact]
    public async Task MissingSelectedAssemblyProducesCachedFailureWithoutPartialInstance() =>
        await Child("Lazy", false, true);

    private async Task Child(string mode, bool omitUnused, bool omitSelected = false)
    {
        var directory = AppContext.BaseDirectory;
        if (omitUnused || omitSelected)
        {
            directory = Path.Combine(AppContext.BaseDirectory, "loader-stages", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            foreach (var file in Directory.GetFiles(AppContext.BaseDirectory))
                File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
            var source = Path.Combine(AppContext.BaseDirectory, "native");
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                if (relative.Replace('\\', '/').StartsWith("adapters/Intelligence/", StringComparison.Ordinal)) continue;
                if (omitSelected && relative.Replace('\\', '/') == "adapters/Session/ST/SovereignTrust.Adapters.Session.ST.dll") continue;
                var target = Path.Combine(directory, "native", relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
            }
            var fixture = Path.Combine(directory, "Fixtures", "Native");
            Directory.CreateDirectory(fixture);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Native", "adapter-loading.app.json"),
                Path.Combine(fixture, "adapter-loading.app.json"));
        }
        var start = new ProcessStartInfo("dotnet")
        { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(Path.Combine(directory, Path.GetFileName(typeof(NativeAdapterLoadingTests).Assembly.Location)));
        start.ArgumentList.Add("--native-adapter-fixture"); start.ArgumentList.Add(mode);
        start.ArgumentList.Add(omitSelected ? "missing-selected" : "complete");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); await process.WaitForExitAsync(); throw; }
        var stdout = await output; var stderr = await error;
        evidence.WriteLine(stdout);
        if (!string.IsNullOrEmpty(stderr)) evidence.WriteLine(stderr);
        Assert.True(process.ExitCode == 0, stdout + stderr);
        using var result = JsonDocument.Parse(stdout);
        Assert.True(result.RootElement.GetProperty("Succeeded").GetBoolean());
    }

    public static async Task<int> Main(string[] arguments)
    {
        if (arguments.Length == 2 && arguments[0] == "--native-media-diagnose")
        {
            await NativeMediaStartupTests.Diagnose(arguments[1]); return 0;
        }
        if (arguments.Length == 2 && arguments[0] == "--native-media-startup")
        {
            try { await NativeMediaStartupTests.Probe(arguments[1]); return 0; }
            catch (Exception error) { System.Console.Error.WriteLine(error); return 1; }
        }
        if (arguments.Length == 2 && arguments[0] == "--native-dynamic-fab")
        {
            try { await NativeDynamicFabTests.Probe(arguments[1]); return 0; }
            catch (Exception error) { System.Console.Error.WriteLine(error); return 1; }
        }
        if (arguments.Length == 2 && arguments[0] == "--native-sda-token-fixture")
        {
            try { await NativeSdaTokenTests.Probe(arguments[1]); return 0; }
            catch (Exception error) { System.Console.Error.WriteLine(error); return 1; }
        }
        if (arguments.Length == 2 && arguments[0] == "--native-provider-fixture")
        {
            try { await NativeProviderCompositionTests.Probe(arguments[1]); return 0; }
            catch (Exception error) { System.Console.Error.WriteLine(error); return 1; }
        }
        if (arguments.Length == 3 && arguments[0] == "--native-adapter-negative")
        {
            try { await Probe("Lazy", false, arguments[2]); return 0; }
            catch (Exception error) { System.Console.Error.WriteLine(error); return 1; }
        }
        if (arguments.Length != 3 || arguments[0] != "--native-adapter-fixture") return 2;
        try { await Probe(arguments[1], arguments[2] == "missing-selected"); return 0; }
        catch (Exception error) { System.Console.Error.WriteLine(error); return 1; }
    }

    private static async Task Probe(string mode, bool missingSelected, string? negative = null)
    {
        Assert.DoesNotContain(AssemblyLoadContext.All, x => x.Name == "Conductor.Native");
        var content = Path.Combine(AppContext.BaseDirectory, "loader-content", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(content);
        var modules = Path.Combine(content, "modules"); Directory.CreateDirectory(modules);
        var app = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "Fixtures", "Native", "adapter-loading.app.json")))!;
        var role = app["Agents"]![0]!["Roles"]![0]!;
        role["EnvironmentConfig"]!["AdapterLoading"]!["Mode"] = mode;
        role["Adapters"]![0]!["Routes"]![0]!["Address"] = content;
        role["Adapters"]![0]!["Routes"]![1]!["Address"] = modules;
        role["Adapters"]![1]!["Addresses"]![0] = content;
        role["Adapters"]![1]!["Addresses"]![1] = modules;
        var path = Path.Combine(content, "loader.app.json"); File.WriteAllText(path, app.ToJsonString());
        var selection = await new AppLoader().LoadAsync(new(path), default);
        var factory = new NativeRuntimeFactory();
        await using var runtime = await factory.CreateAsync(selection, HostCredentials.Developer(), default);
        var context = Assert.Single(AssemblyLoadContext.All, x => x.Name == "Conductor.Native");
        var package = new NativePackageCatalog(Path.Combine(AppContext.BaseDirectory, "native"));
        var registered = Snapshot(context);
        var native = NativeEnvironment(runtime);
        var conductor = Property(native, "Conductor");
        var bootstrap = Property(native, "BootstrapSignal");
        foreach (var kind in new[] { "Conduction", "Session" })
        {
            var registration = Invoke(conductor, "GetRegistration", kind + ".ST");
            Assert.Equal(mode == "Lazy" ? "Registered" : "Resolved", Property(registration, "State").ToString());
            Assert.Equal(mode == "Lazy" ? 0 : 1, Property(registration, "Attempts"));
            if (mode == "Lazy") Assert.DoesNotContain(registered, x => x.Name == package.Select(kind + "_ST").Assembly.Name);
        }
        if (negative is not null)
        {
            CheckSelectedLoaderNegative(negative, conductor, context, package, registered);
            return;
        }
        if (mode == "Lazy")
            foreach (var provider in package.Adapters.SelectMany(x => x.ManagedAssets))
                Assert.DoesNotContain(registered, x => x.Name == provider.Name);
        var first = Result(Invoke(conductor, "Resolve", "Conduction.ST", null));
        Assert.Equal("SovereignTrust.Adapters.Lifecycle.ConductionSTAdapter", first.GetType().FullName);
        var demanded = Snapshot(context);
        Assert.Single(demanded, x => x.Name == package.Select("Conduction_ST").Assembly.Name);
        if (mode == "Lazy") Assert.DoesNotContain(demanded, x => x.Name == package.Select("Session_ST").Assembly.Name);
        var repeats = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            Result(Invoke(conductor, "Resolve", "Conduction.ST", null)))));
        Assert.All(repeats, x => Assert.Same(first, x));
        Assert.Equal(1, Property(Invoke(conductor, "GetRegistration", "Conduction.ST"), "Attempts"));
        var observed = Invoke(Property(conductor, "Fab"), "Observe", "Conduction", "ST", "AbsentLoaderFixture", bootstrap);
        Assert.False(Failed(observed));
        Assert.Equal(context, AssemblyLoadContext.GetLoadContext(first.GetType().Assembly));
        Assert.Equal(package.Verify(package.Select("Conduction_ST").Assembly), first.GetType().Assembly.Location);
        var sql = package.Select("Data_AzureSql");
        var privateAzure = Assert.Single(sql.ManagedAssets, x => x.Name == "Azure.Core");
        var azure = context.LoadFromAssemblyName(new(privateAzure.FullName));
        Assert.Equal(context, AssemblyLoadContext.GetLoadContext(azure));
        Assert.Equal(package.Verify(privateAzure), azure.Location);
        Assert.NotSame(typeof(Azure.Core.TokenCredential).Assembly, azure);
        Assert.ThrowsAny<Exception>(() => context.LoadFromAssemblyName(new("SovereignTrust.Conductor.Hosting")));
        Assert.ThrowsAny<Exception>(() => context.LoadFromAssemblyName(new("Microsoft.Extensions.Logging.Abstractions, Version=10.0.0.0")));
        Assert.Equal(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(context.LoadFromAssemblyName(typeof(object).Assembly.GetName())));
        Assert.NotNull(context.LoadFromAssemblyName(new(sql.Assembly.FullName)).GetType(sql.ClrType, true));
        var nativeLoad = context.GetType().GetMethod("LoadUnmanagedDll", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var import in new[] { "Microsoft.Data.SqlClient.SNI", "msalruntime" })
            Assert.NotEqual(nint.Zero, (nint)nativeLoad.Invoke(context, [import])!);
        if (missingSelected)
        {
            var failure = Invoke(conductor, "Resolve", "Session.ST", null);
            Assert.True(Failed(failure));
            Assert.Equal("Failed", Property(Invoke(conductor, "GetRegistration", "Session.ST"), "State").ToString());
            Assert.Null(Invoke(conductor, "GetRegistration", "Session.ST").GetType().GetProperty("Instance")!
                .GetValue(Invoke(conductor, "GetRegistration", "Session.ST")));
            Assert.Same(failure, Invoke(conductor, "Resolve", "Session.ST", null));
        }

        CheckResolutionBoundaries(conductor, bootstrap);
        // This new Core guard must be observed in the actual selected private context.
        var execution = conductor.GetType().Assembly.GetType(
            "SovereignTrust.Foundation.Classes.Adapters.Condenser.ExecutionCondenser", true)!;
        var localPlan = new Hashtable { ["Method"] = "GET", ["Uri"] = "https://example.invalid/not-invoked", ["Body"] = null };
        foreach (var owner in new object?[] { null, conductor })
        {
            Assert.False((bool)execution.GetMethod("IsDelegatedRest")!.Invoke(null, [owner])!);
            Assert.False((bool)execution.GetMethod("IsRestAttempt")!.Invoke(null, [owner])!);
            object? returned = null;
            var rejected = Assert.Throws<TargetInvocationException>(() =>
                returned = execution.GetMethod("InvokeDelegatedRest")!.Invoke(null, [owner, localPlan, bootstrap]));
            var cause = Assert.IsType<InvalidOperationException>(rejected.InnerException);
            Assert.Equal("No trusted REST execution owner.", cause.Message);
            Assert.Null(returned);
        }
        // Failed Signal alone stays Failed; only actual caller-token OCE reaches Cancelled.
        var failed = new BoundaryRuntimeFactory(false);
        var result = await new ApplicationHost(new FixedLoader(selection), failed)
            .RunAsync(new(path), HostCredentials.Developer(), default);
        Assert.Equal("Failed", result.Status); Assert.Equal("RuntimeFailed", result.ErrorCode); Assert.True(failed.Disposed);
        using var caller = new CancellationTokenSource();
        var cancelled = new BoundaryRuntimeFactory(true, caller);
        result = await new ApplicationHost(new FixedLoader(selection), cancelled)
            .RunAsync(new(path), HostCredentials.Developer(), caller.Token);
        Assert.Equal("Cancelled", result.Status); Assert.Equal("CancellationRequested", result.ErrorCode); Assert.True(cancelled.Disposed);
        var uncancelled = new BoundaryRuntimeFactory(true);
        result = await new ApplicationHost(new FixedLoader(selection), uncancelled)
            .RunAsync(new(path), HostCredentials.Developer(), default);
        Assert.Equal("Failed", result.Status); Assert.True(uncancelled.Disposed);
        System.Console.WriteLine(JsonSerializer.Serialize(new { Succeeded = true, Mode = mode,
            Registered = registered, Demanded = demanded, Repeated = Snapshot(context) }));
    }

    private async Task NegativeChild(string fixture)
    {
        var shortName = fixture switch { "MissingDependency" => "md", "MissingType" => "mt", "WrongIdentity" => "wi", _ => throw new ArgumentException("Unknown fixture.") };
        var root = Environment.GetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT") ?? throw new InvalidOperationException("Owned correction run root required.");
        var tuplePath = Environment.GetEnvironmentVariable("CONDUCTOR_LOADER_FIXTURE_TUPLES") ?? throw new InvalidOperationException("Pinned fixture tuples required.");
        var tuples = JsonNode.Parse(File.ReadAllText(tuplePath))!.AsArray();
        var directory = Path.Combine(root, "n", Guid.NewGuid().ToString("N"), shortName);
        if (Directory.Exists(directory)) throw new InvalidOperationException("Fresh negative stage already exists.");
        Directory.CreateDirectory(directory);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory)) CopyExact(file, Path.Combine(directory, Path.GetFileName(file)));
        var nativeSource = Path.Combine(AppContext.BaseDirectory, "native");
        var expectedPackage = Environment.GetEnvironmentVariable("CONDUCTOR_TEST_PACKAGE_SHA256")
            ?? "2E30C7153448A2DD41C07C65FDD381040CD491DB81D50B70408CC9ED9793CDCB";
        Assert.Matches("^[A-F0-9]{64}$", expectedPackage);
        Assert.Equal(expectedPackage, Hash(Path.Combine(nativeSource, "adapter-package.json")));
        foreach (var file in Directory.GetFiles(nativeSource, "*", SearchOption.AllDirectories))
            CopyExact(file, Path.Combine(directory, "native", Path.GetRelativePath(nativeSource, file)));
        var input = Path.Combine(directory, "Fixtures", "Native"); Directory.CreateDirectory(input);
        CopyExact(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Native", "adapter-loading.app.json"), Path.Combine(input, "adapter-loading.app.json"));
        var manifestPath = Path.Combine(directory, "native", "adapter-package.json");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
        var session = manifest["Adapters"]!.AsArray().Single(x => x!["Kind"]!.GetValue<string>() == "Session")!;
        var original = session.DeepClone();
        var selected = tuples.Single(x => x!["Fixture"]!.GetValue<string>() == fixture && x["Kind"]!.GetValue<string>() == "Assembly")!;
        var deps = tuples.Single(x => x!["Fixture"]!.GetValue<string>() == fixture && x["Kind"]!.GetValue<string>() == "Deps")!;
        var selectedPath = Path.Combine(directory, "native", session["RelativePath"]!.GetValue<string>());
        var depsPath = Path.Combine(directory, "native", session["DepsJsonRelativePath"]!.GetValue<string>());
        var poison = Path.Combine(directory, "poison"); Directory.CreateDirectory(poison);
        CopyExact(selectedPath, Path.Combine(poison, "SovereignTrust.Adapters.Session.ST.dll"));
        ReplacePinned(selectedPath, session["Sha256"]!.GetValue<string>(), selected);
        ReplacePinned(depsPath, Hash(depsPath), deps);
        session["FullName"] = selected["FullName"]!.GetValue<string>();
        session["Sha256"] = selected["Sha256"]!.GetValue<string>(); session["Length"] = selected["Length"]!.GetValue<long>();
        if (fixture != "MissingType")
        {
            var foreign = tuples.Single(x => x!["Fixture"]!.GetValue<string>() == "ForeignContract" && x["Kind"]!.GetValue<string>() == "Assembly")!;
            var asset = new JsonObject { ["Name"] = "SovereignTrust.Conductor.Tests.ForeignContract", ["FullName"] = foreign["FullName"]!.GetValue<string>(),
                ["RelativePath"] = "adapters/Session/ST/SovereignTrust.Conductor.Tests.ForeignContract.dll", ["Sha256"] = foreign["Sha256"]!.GetValue<string>(), ["Length"] = foreign["Length"]!.GetValue<long>() };
            session["ManagedAssets"]!.AsArray().Add(asset);
            CopyExact(foreign["Path"]!.GetValue<string>(), Path.Combine(poison, "SovereignTrust.Conductor.Tests.ForeignContract.dll"));
            if (fixture == "WrongIdentity") CopyExact(foreign["Path"]!.GetValue<string>(), Path.Combine(directory, "native", asset["RelativePath"]!.GetValue<string>()));
        }
        manifest["Inputs"]!["HostNegativeFixture"] = fixture;
        Assert.Equal(expectedPackage, Hash(manifestPath));
        File.SetAttributes(manifestPath, FileAttributes.Normal); File.WriteAllText(manifestPath, manifest.ToJsonString());
        var catalog = new NativePackageCatalog(Path.Combine(directory, "native"));
        catalog.Verify(catalog.Select("Session_ST").Assembly); // Valid fork; runtime must reach SelectedType.
        var receipts = Path.Combine(Environment.GetEnvironmentVariable("CONDUCTOR_TEST_LOG_ROOT")!, shortName); Directory.CreateDirectory(receipts);
        File.WriteAllText(Path.Combine(receipts, "fork.json"), JsonSerializer.Serialize(new { Fixture = fixture, Original = original,
            ManifestSha256 = Hash(manifestPath), Selected = session, Stage = directory }));
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(Path.Combine(directory, Path.GetFileName(typeof(NativeAdapterLoadingTests).Assembly.Location)));
        start.ArgumentList.Add("--native-adapter-negative"); start.ArgumentList.Add("Lazy"); start.ArgumentList.Add(fixture);
        File.WriteAllText(Path.Combine(receipts, "command.json"), JsonSerializer.Serialize(new { Executable = start.FileName, Arguments = start.ArgumentList.ToArray() }));
        using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); } catch { process.Kill(true); await process.WaitForExitAsync(); throw; }
        var stdout = await output; var stderr = await error;
        File.WriteAllText(Path.Combine(receipts, "stdout.json"), stdout); File.WriteAllText(Path.Combine(receipts, "stderr.txt"), stderr);
        File.WriteAllText(Path.Combine(receipts, "exit.json"), JsonSerializer.Serialize(new { Exit = process.ExitCode }));
        evidence.WriteLine(stdout); if (stderr.Length != 0) evidence.WriteLine(stderr);
        Assert.True(process.ExitCode == 0, stdout + stderr);
        using var result = JsonDocument.Parse(stdout); Assert.True(result.RootElement.GetProperty("Succeeded").GetBoolean());
    }

    private static void CheckSelectedLoaderNegative(string fixture, object conductor, AssemblyLoadContext context,
        NativePackageCatalog package, AssemblySnapshot[] registered)
    {
        const string expectedType = "SovereignTrust.Adapters.Lifecycle.SessionSTAdapter";
        var session = package.Select("Session_ST");
        Assert.DoesNotContain(registered, x => x.Name == session.Assembly.Name);
        var root = AppContext.BaseDirectory;
        var poisonPath = Path.Combine(root, "poison", fixture == "MissingDependency"
            ? "SovereignTrust.Conductor.Tests.ForeignContract.dll" : "SovereignTrust.Adapters.Session.ST.dll");
        var poison = AssemblyLoadContext.Default.LoadFromAssemblyPath(poisonPath);
        Assert.Equal(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(poison));
        Assert.DoesNotContain(AssemblyLoadContext.Default.Assemblies, x => x.GetName().Name == "SovereignTrust.Foundation");
        var first = Invoke(conductor, "Resolve", "Session.ST", null);
        var registration = Invoke(conductor, "GetRegistration", "Session.ST");
        void FailedState(object failure, int attempts)
        {
            Assert.True(Failed(failure)); Assert.Equal("Critical", Property(failure, "Level").ToString());
            Assert.Equal("Failed", Property(registration, "State").ToString()); Assert.Equal(attempts, Property(registration, "Attempts"));
            Assert.Null(registration.GetType().GetProperty("Instance")!.GetValue(registration));
            Assert.Null(failure.GetType().GetProperty("Result")!.GetValue(failure));
        }
        FailedState(first, 1);
        var exceptions = ((IEnumerable)Property(first, "Entries")).Cast<object>()
            .Select(x => x.GetType().GetProperty("Exception")!.GetValue(x)).OfType<Exception>().ToArray();
        Assert.NotEmpty(exceptions);
        var cause = exceptions.First(x => x.StackTrace?.Contains("NativeSession.SelectedType", StringComparison.Ordinal) == true);
        var assembly = Assert.Single(context.Assemblies, x => x.GetName().Name == session.Assembly.Name);
        Assert.Equal(package.Verify(session.Assembly), assembly.Location); Assert.NotSame(poison, assembly);
        int? constructors = null, disposals = null;
        if (fixture == "MissingDependency")
        {
            Assert.True(cause is FileNotFoundException or FileLoadException or TypeLoadException, cause.ToString());
            Assert.Contains("SovereignTrust.Conductor.Tests.ForeignContract", cause.ToString());
            Assert.DoesNotContain(context.Assemblies, x => x.GetName().Name == "SovereignTrust.Conductor.Tests.ForeignContract");
        }
        else if (fixture == "MissingType")
        {
            Assert.IsType<TypeLoadException>(cause); Assert.Contains(expectedType, cause.Message);
            var marker = assembly.GetType("SovereignTrust.Conductor.Tests.Fixtures.NotTheSelectedSessionAdapter", true)!;
            constructors = (int)marker.GetField("ConstructorCount")!.GetValue(null)!; disposals = (int)marker.GetField("DisposalCount")!.GetValue(null)!;
        }
        else
        {
            Assert.IsType<InvalidOperationException>(cause); Assert.Equal("Selected adapter does not implement the canonical native interface.", cause.Message);
            var actual = assembly.GetType(expectedType, true)!;
            var canonical = conductor.GetType().Assembly.GetType("SovereignTrust.Foundation.Wrappers.Adapters.IAdapterInvoker", true)!;
            var foreign = Assert.Single(actual.GetInterfaces(), x => x.FullName == canonical.FullName);
            Assert.NotEqual(canonical.Assembly, foreign.Assembly); Assert.NotSame(canonical, foreign); Assert.False(canonical.IsAssignableFrom(actual));
            Assert.Equal(context, AssemblyLoadContext.GetLoadContext(foreign.Assembly));
            constructors = (int)actual.GetField("ConstructorCount")!.GetValue(null)!; disposals = (int)actual.GetField("DisposalCount")!.GetValue(null)!;
        }
        if (constructors.HasValue) { Assert.Equal(0, constructors.Value); Assert.Equal(0, disposals); }
        Assert.Same(first, Invoke(conductor, "Resolve", "Session.ST", null)); FailedState(first, 1);
        Set(Property(registration, "Definition"), "RetryFailedResolution", true);
        var retry = Invoke(conductor, "Resolve", "Session.ST", null); FailedState(retry, 2); Assert.NotSame(first, retry);
        var retryExceptions = ((IEnumerable)Property(retry, "Entries")).Cast<object>()
            .Select(x => x.GetType().GetProperty("Exception")!.GetValue(x)).OfType<Exception>().ToArray();
        Assert.Contains(retryExceptions, x => x.GetType() == cause.GetType() && x.Message == cause.Message);
        System.Console.WriteLine(JsonSerializer.Serialize(new { Succeeded = true, Fixture = fixture, ExpectedSoftwareState = "Failed",
            Cause = new { Type = cause.GetType().FullName, cause.Message, cause.StackTrace }, Attempts = 2, CachedFailure = true,
            Instance = (object?)null, Constructors = constructors, Disposals = disposals, Poison = poison.Location,
            Registered = registered, After = Snapshot(context), PackageSha256 = Hash(Path.Combine(package.Root, "adapter-package.json")) }));
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void CopyExact(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(source, destination);
        Assert.Equal(Hash(source), Hash(destination));
    }
    private static void ReplacePinned(string destination, string expected, JsonNode tuple)
    {
        Assert.Equal(expected, Hash(destination));
        var source = tuple["Path"]!.GetValue<string>(); Assert.Equal(tuple["Sha256"]!.GetValue<string>(), Hash(source));
        File.SetAttributes(destination, FileAttributes.Normal); File.Copy(source, destination, true);
        Assert.Equal(tuple["Sha256"]!.GetValue<string>(), Hash(destination));
    }

    private static void CheckResolutionBoundaries(object conductor, object signal)
    {
        var definitionType = conductor.GetType().Assembly.GetType("SovereignTrust.Foundation.Classes.Conduction.AdapterDefinition", true)!;
        object Definition(Func<object> factory, bool retry = false, Func<object>? hydrate = null)
        {
            var definition = Activator.CreateInstance(definitionType)!;
            Set(definition, "Factory", factory); Set(definition, "Lazy", true); Set(definition, "RetryFailedResolution", retry);
            Set(definition, "Context", signal);
            if (hydrate is not null)
            {
                var property = definitionType.GetProperty("Hydrate")!;
                var parameters = property.PropertyType.GetGenericArguments().Take(2).Select(Expression.Parameter).ToArray();
                var body = Expression.Convert(Expression.Invoke(Expression.Constant(hydrate)), signal.GetType());
                property.SetValue(definition, Expression.Lambda(property.PropertyType, body, parameters).Compile());
            }
            return definition;
        }
        object Register(string slot, object definition)
        {
            var registered = Invoke(conductor, "Register", slot, definition, false); Assert.False(Failed(registered));
            return Invoke(conductor, "GetRegistration", slot);
        }
        var attempts = 0; var probe = new ResolutionProbe(signal);
        var cached = Register("Session.HostCacheProbe", Definition(() => { Interlocked.Increment(ref attempts); return probe; }));
        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() => Result(Invoke(conductor, "Resolve", "Session.HostCacheProbe", null)))).ToArray();
        Task.WaitAll(tasks); Assert.All(tasks, x => Assert.Same(probe, x.Result));
        Assert.Equal(1, attempts); Assert.Equal(1, probe.Constructs); Assert.Equal("Resolved", Property(cached, "State").ToString());
        Assert.True(Failed(Invoke(conductor, "Register", "Session.HostCacheProbe", Definition(() => throw new Exception("must not run")), false)));
        Assert.Same(probe, Property(cached, "Instance"));

        using var cancel = new CancellationTokenSource();
        Set(conductor, "ExecutionCancellation", cancel.Token); cancel.Cancel();
        var never = 0;
        Register("Session.PreCancelled", Definition(() => { never++; return new ResolutionProbe(signal); }));
        Assert.True(Failed(Invoke(conductor, "Resolve", "Session.PreCancelled", null))); Assert.Equal(0, never);
        // An already accepted cache survives later cancellation.
        Assert.Same(probe, Result(Invoke(conductor, "Resolve", "Session.HostCacheProbe", null)));
        Set(conductor, "ExecutionCancellation", CancellationToken.None);

        foreach (var boundary in new[] { "Hydration", "Construct" })
        {
            using var during = new CancellationTokenSource();
            Set(conductor, "ExecutionCancellation", during.Token);
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            var unpublished = new ResolutionProbe(signal, boundary == "Construct" ? () => { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(5))); } : null);
            var definition = Definition(() => unpublished, hydrate: boundary == "Hydration" ? () =>
            { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(5))); return signal; } : null);
            var registration = Register("Session.Cancel" + boundary, definition);
            var pending = Task.Run(() => Invoke(conductor, "Resolve", "Session.Cancel" + boundary, null));
            try { Assert.True(entered.Wait(TimeSpan.FromSeconds(5))); during.Cancel(); }
            finally { release.Set(); }
            Assert.True(pending.Wait(TimeSpan.FromSeconds(5))); Assert.True(Failed(pending.Result));
            Assert.Equal("Failed", Property(registration, "State").ToString());
            Assert.Null(registration.GetType().GetProperty("Instance")!.GetValue(registration));
            Assert.Equal(1, unpublished.Disposals);
            Assert.Equal(boundary == "Hydration" ? 0 : 1, unpublished.Constructs);
            Assert.Same(pending.Result, Invoke(conductor, "Resolve", "Session.Cancel" + boundary, null));
        }
        Set(conductor, "ExecutionCancellation", CancellationToken.None);
        var retryCount = 0;
        var retryDefinition = Definition(() => ++retryCount == 1 ? throw new InvalidOperationException("test factory failure") : new ResolutionProbe(signal));
        Register("Session.RetryProbe", retryDefinition);
        var failure = Invoke(conductor, "Resolve", "Session.RetryProbe", null); Assert.True(Failed(failure));
        Assert.Same(failure, Invoke(conductor, "Resolve", "Session.RetryProbe", null)); Assert.Equal(1, retryCount);
        Set(retryDefinition, "RetryFailedResolution", true);
        Assert.False(Failed(Invoke(conductor, "Resolve", "Session.RetryProbe", null))); Assert.Equal(2, retryCount);
    }

    public sealed class ResolutionProbe(object signal, Action? duringConstruct = null) : IDisposable
    {
        public int Constructs; public int Disposals;
        public object Construct(object configuration) { Interlocked.Increment(ref Constructs); duringConstruct?.Invoke(); return signal; }
        public void Dispose() => Interlocked.Increment(ref Disposals);
    }

    private sealed class FixedLoader(AppSelection selection) : IAppLoader
    {
        public Task<AppSelection> LoadAsync(AppRequest request, CancellationToken cancellationToken) => Task.FromResult(selection);
        public Task<AppSelection> LoadForCompositionAsync(AppRequest request, CancellationToken cancellationToken) => Task.FromResult(selection);
    }

    private sealed class BoundaryRuntimeFactory(bool throwCancellation, CancellationTokenSource? caller = null) : IApplicationRuntimeFactory
    {
        public bool Disposed; public bool IsAvailable => true;
        public ValueTask<IApplicationRuntime> CreateAsync(AppSelection selection, Azure.Core.TokenCredential credential, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IApplicationRuntime>(new BoundaryRuntime(this, throwCancellation, caller));
        private sealed class BoundaryRuntime(BoundaryRuntimeFactory owner, bool throwCancellation, CancellationTokenSource? caller) : IApplicationRuntime
        {
            public Task<RuntimeResult> ExecuteAsync(CancellationToken cancellationToken)
            {
                if (!throwCancellation) return Task.FromResult(new RuntimeResult(false, FailureCode: "RuntimeFailed"));
                caller?.Cancel(); throw new OperationCanceledException(cancellationToken);
            }
            public ValueTask DisposeAsync() { owner.Disposed = true; return ValueTask.CompletedTask; }
        }
    }

    private static object NativeEnvironment(IApplicationRuntime runtime)
    {
        var session = runtime.GetType().GetField("session", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(runtime)
            ?? runtime.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Single(x => x.FieldType == typeof(object)).GetValue(runtime)!;
        return session.GetType().GetField("runtime", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
    }
    private static object Property(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target)!;
    private static void Set(object target, string name, object value) => target.GetType().GetProperty(name)!.SetValue(target, value);
    private static object Invoke(object target, string name, params object?[] args) => target.GetType().GetMethods()
        .Single(x => x.Name == name && x.GetParameters().Length == args.Length).Invoke(target, args)!;
    private static bool Failed(object signal) => (bool)signal.GetType().GetMethod("Failure")!.Invoke(signal, [])!;
    private static object Result(object signal) { Assert.False(Failed(signal)); return Property(signal, "Result"); }
    private static AssemblySnapshot[] Snapshot(AssemblyLoadContext context) => context.Assemblies.OrderBy(x => x.FullName)
        .Select(x => new AssemblySnapshot(x.GetName().Name!, x.FullName!, x.Location)).ToArray();
    private sealed record AssemblySnapshot(string Name, string FullName, string Path);
}
