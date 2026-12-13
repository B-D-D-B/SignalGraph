using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using SovereignTrust.Conductor.Hosting;
using SovereignTrust.Conductor.Packaging;
using Xunit;

namespace Conductor.Tests;

public sealed class NativeDynamicFabTests
{
    [Theory]
    [InlineData("Lazy")]
    [InlineData("Eager")]
    public async Task ManifestSelectedIdentityUsesFabAndNativeConstructorServices(string mode)
    {
        var stage = Path.Combine(Environment.GetEnvironmentVariable("CONDUCTOR_TEST_ARTIFACT_ROOT")!, "dynamic-fab", mode, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(AppContext.BaseDirectory, file);
            // Only the executable test closure and its package/fixtures are needed.
            if (relative.StartsWith("loader-", StringComparison.Ordinal) || relative.StartsWith("package-fixtures", StringComparison.Ordinal)) continue;
            var target = Path.Combine(stage, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
        }
        var packageRoot = Path.Combine(stage, "native");
        var manifestPath = Path.Combine(packageRoot, "adapter-package.json");
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
        var session = manifest["Adapters"]!.AsArray().Single(row => row!["Kind"]!.GetValue<string>() == "Session")!;
        const string oldFolder = "adapters/Session/ST/", newFolder = "adapters/Session/Discovered/";
        foreach (var file in Directory.GetFiles(Path.Combine(packageRoot, oldFolder), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(packageRoot, newFolder, Path.GetRelativePath(Path.Combine(packageRoot, oldFolder), file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
        }
        session["Adapter"] = "Discovered";
        session["RelativePath"] = session["RelativePath"]!.GetValue<string>().Replace(oldFolder, newFolder);
        session["DepsJsonRelativePath"] = session["DepsJsonRelativePath"]!.GetValue<string>().Replace(oldFolder, newFolder);
        foreach (var asset in session["ManagedAssets"]!.AsArray().Concat(session["NativeAssets"]!.AsArray()))
            asset!["RelativePath"] = asset["RelativePath"]!.GetValue<string>().Replace(oldFolder, newFolder);
        session["Aliases"] = new JsonArray("Session_Discovered", session["ClrType"]!.GetValue<string>(), "ExtraDeclaredAlias");
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(Path.Combine(stage, Path.GetFileName(typeof(NativeDynamicFabTests).Assembly.Location)));
        start.ArgumentList.Add("--native-dynamic-fab"); start.ArgumentList.Add(mode);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); await process.WaitForExitAsync(); throw; }
        var stdout = await output; var stderr = await error;
        var logs = Path.Combine(Environment.GetEnvironmentVariable("CONDUCTOR_TEST_LOG_ROOT")!, "dynamic-fab", mode);
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "stdout.json"), stdout); File.WriteAllText(Path.Combine(logs, "stderr.txt"), stderr);
        Assert.True(process.ExitCode == 0, stdout + stderr);
    }

    internal static async Task Probe(string mode)
    {
        var content = Path.Combine(AppContext.BaseDirectory, "content-dynamic");
        Directory.CreateDirectory(content); Directory.CreateDirectory(Path.Combine(content, "modules"));
        var app = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Native", "adapter-loading.app.json")))!;
        var role = app["Agents"]![0]!["Roles"]![0]!;
        role["EnvironmentConfig"]!["AdapterLoading"]!["Mode"] = mode;
        var adapters = role["Adapters"]!.AsArray();
        adapters[0]!["Routes"]![0]!["Address"] = content;
        adapters[0]!["Routes"]![1]!["Address"] = Path.Combine(content, "modules");
        adapters[1]!["VirtualPath"] = "SovereignTrust.Adapters.Session.Discovered.ManifestSlot.Persistent.Run";
        adapters[1]!["FullType"] = "ExtraDeclaredAlias";
        adapters[1]!["Addresses"] = new JsonArray(content, Path.Combine(content, "modules"));
        var path = Path.Combine(content, "dynamic.app.json"); File.WriteAllText(path, app.ToJsonString());
        var selection = await new AppLoader().LoadAsync(new(path), default);
        await using var runtime = await new NativeRuntimeFactory().CreateAsync(selection, HostCredentials.Developer(), default);
        var session = runtime.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Single(field => field.FieldType == typeof(object)).GetValue(runtime)!;
        var native = session.GetType().GetField("runtime", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(session)!;
        var conductor = Property(native, "Conductor");
        var context = Assert.Single(AssemblyLoadContext.All, value => value.Name == "Conductor.Native");
        var catalog = new NativePackageCatalog(Path.Combine(AppContext.BaseDirectory, "native"));
        var selected = catalog.Select("ExtraDeclaredAlias");
        var registration = Call(conductor, "GetRegistration", "Session.ManifestSlot");
        Assert.Equal(mode == "Lazy" ? "Registered" : "Resolved", Property(registration, "State").ToString());
        if (mode == "Lazy") Assert.DoesNotContain(context.Assemblies, assembly => assembly.GetName().Name == selected.Assembly.Name);
        var resolved = Call(conductor, "Resolve", "Session.ManifestSlot", null);
        Assert.False((bool)Call(resolved, "Failure")); var instance = Property(resolved, "Result");
        Assert.Equal(selected.ClrType, instance.GetType().FullName);
        Assert.Equal(catalog.Verify(selected.Assembly), instance.GetType().Assembly.Location);
        Assert.Same(context, AssemblyLoadContext.GetLoadContext(instance.GetType().Assembly));
        Assert.Same(Call(conductor, "GetFamily", "Session"), Property(instance, "MappedAdapter"));
        Assert.Same(instance, Property(Call(conductor, "Resolve", "Session.ManifestSlot", null), "Result"));
        Assert.Equal(1, Property(registration, "Attempts"));
        var observation = Call(Property(conductor, "Fab"), "Observe", "Session", "ManifestSlot", "AbsentDynamic", Property(native, "BootstrapSignal"));
        Assert.False((bool)Call(observation, "Failure"));
        ConstructorChecks(conductor, context);
        System.Console.WriteLine(JsonSerializer.Serialize(new { Succeeded = true, Mode = mode, selected.ClrType, selected.Assembly.RelativePath,
            Cases = "Manifest discovery, normal Fab, constructor services/defaults/ambiguity/failure/cancel cleanup" }));
    }

    private static void ConstructorChecks(object conductor, AssemblyLoadContext context)
    {
        using var reflection = context.EnterContextualReflection();
        var module = AssemblyBuilder.DefineDynamicAssembly(new("FabConstructorFixtures"), AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("Fixtures");
        var conductorType = conductor.GetType();
        var activate = conductorType.GetMethod("ActivateLeaf", BindingFlags.NonPublic | BindingFlags.Instance)!;
        object Activate(Type type) => activate.Invoke(conductor, [type])!;
        Type Fixture(string name, params Type[][] signatures)
        {
            var builder = module.DefineType(name, TypeAttributes.Public);
            foreach (var signature in signatures)
            {
                var ctor = builder.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, signature);
                var il = ctor.GetILGenerator(); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!); il.Emit(OpCodes.Ret);
            }
            return builder.CreateType()!;
        }
        var missing = Fixture("MissingService", [typeof(int)]);
        Assert.IsType<MissingMethodException>(Assert.Throws<TargetInvocationException>(() => Activate(missing)).InnerException);
        Type RoutingDelegate(string name, Type result, string role)
        {
            var builder = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Sealed, typeof(MulticastDelegate));
            builder.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(object), typeof(nint)])
                .SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
            var signal = conductorType.Assembly.GetType("SignalGraph.Signal")
                ?? context.Assemblies.Single(assembly => assembly.GetName().Name == "SignalGraph").GetType("SignalGraph.Signal", true)!;
            var invoke = builder.DefineMethod("Invoke", MethodAttributes.Public | MethodAttributes.Virtual, result,
                [typeof(string), typeof(string), signal, typeof(object), signal]);
            invoke.DefineParameter(1, ParameterAttributes.None, role);
            invoke.SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
            return builder.CreateType()!;
        }
        var canonicalSignal = context.Assemblies.Single(assembly => assembly.GetName().Name == "SignalGraph").GetType("SignalGraph.Signal", true)!;
        foreach (var contract in new[] { RoutingDelegate("UnknownRole", canonicalSignal, "unknown"), RoutingDelegate("WrongSignal", typeof(object), "adapter") })
            Assert.IsType<MissingMethodException>(Assert.Throws<TargetInvocationException>(() => Activate(Fixture("Needs" + contract.Name, [contract]))).InnerException);
        var familyType = Call(conductor, "GetFamily", "Session").GetType();
        var ambiguous = Fixture("AmbiguousServices", [conductorType], [familyType]);
        Assert.IsType<AmbiguousMatchException>(Assert.Throws<TargetInvocationException>(() => Activate(ambiguous)).InnerException);
        var optional = module.DefineType("OptionalService", TypeAttributes.Public);
        var field = optional.DefineField("Value", typeof(int), FieldAttributes.Public);
        var optionalCtor = optional.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(int)]);
        optionalCtor.DefineParameter(1, ParameterAttributes.Optional | ParameterAttributes.HasDefault, "value").SetConstant(42);
        var code = optionalCtor.GetILGenerator(); code.Emit(OpCodes.Ldarg_0); code.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
        code.Emit(OpCodes.Ldarg_0); code.Emit(OpCodes.Ldarg_1); code.Emit(OpCodes.Stfld, field); code.Emit(OpCodes.Ret);
        var optionalType = optional.CreateType()!;
        Assert.Equal(42, optionalType.GetField("Value")!.GetValue(Activate(optionalType)));
        var throwing = module.DefineType("NoConstructorRetry", TypeAttributes.Public);
        var fallback = throwing.DefineField("FallbackCalls", typeof(int), FieldAttributes.Public | FieldAttributes.Static);
        var defaultCtor = throwing.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes);
        code = defaultCtor.GetILGenerator(); code.Emit(OpCodes.Ldarg_0); code.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
        code.Emit(OpCodes.Ldc_I4_1); code.Emit(OpCodes.Stsfld, fallback); code.Emit(OpCodes.Ret);
        var throwingCtor = throwing.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [conductorType]);
        code = throwingCtor.GetILGenerator(); code.Emit(OpCodes.Ldarg_0); code.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
        code.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor(Type.EmptyTypes)!); code.Emit(OpCodes.Throw);
        var throwingType = throwing.CreateType()!;
        var thrown = Assert.Throws<TargetInvocationException>(() => Activate(throwingType));
        Assert.IsType<InvalidOperationException>(Assert.IsType<TargetInvocationException>(thrown.InnerException).InnerException);
        Assert.Equal(0, throwingType.GetField("FallbackCalls")!.GetValue(null));
        var cleanup = module.DefineType("CancelDuringConstruction", TypeAttributes.Public, typeof(object), [typeof(IDisposable)]);
        var cancel = cleanup.DefineField("Cancel", typeof(Action), FieldAttributes.Public | FieldAttributes.Static);
        var disposed = cleanup.DefineField("Disposed", typeof(int), FieldAttributes.Public | FieldAttributes.Static);
        var constructor = cleanup.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes);
        code = constructor.GetILGenerator(); code.Emit(OpCodes.Ldarg_0); code.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
        code.Emit(OpCodes.Ldsfld, cancel); code.Emit(OpCodes.Callvirt, typeof(Action).GetMethod("Invoke")!); code.Emit(OpCodes.Ret);
        var dispose = cleanup.DefineMethod("Dispose", MethodAttributes.Public | MethodAttributes.Virtual, typeof(void), Type.EmptyTypes);
        code = dispose.GetILGenerator(); code.Emit(OpCodes.Ldsfld, disposed); code.Emit(OpCodes.Ldc_I4_1); code.Emit(OpCodes.Add); code.Emit(OpCodes.Stsfld, disposed); code.Emit(OpCodes.Ret);
        cleanup.DefineMethodOverride(dispose, typeof(IDisposable).GetMethod("Dispose")!);
        var cleanupType = cleanup.CreateType()!;
        using var cancellation = new CancellationTokenSource();
        cleanupType.GetField("Cancel")!.SetValue(null, (Action)cancellation.Cancel);
        conductorType.GetProperty("ExecutionCancellation")!.SetValue(conductor, cancellation.Token);
        Assert.IsAssignableFrom<OperationCanceledException>(Assert.Throws<TargetInvocationException>(() => Activate(cleanupType)).InnerException);
        Assert.Equal(1, cleanupType.GetField("Disposed")!.GetValue(null));
        conductorType.GetProperty("ExecutionCancellation")!.SetValue(conductor, default(CancellationToken));
    }

    private static object Property(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target)!;
    private static object Call(object target, string name, params object?[] arguments) => target.GetType().GetMethods()
        .Single(method => method.Name == name && method.GetParameters().Length == arguments.Length).Invoke(target, arguments)!;
}
