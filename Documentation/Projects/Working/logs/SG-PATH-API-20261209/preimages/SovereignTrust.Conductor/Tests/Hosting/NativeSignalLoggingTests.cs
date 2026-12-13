using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net;
using Microsoft.Extensions.Logging;
using SovereignTrust.Conductor.ConsoleHost;
using SovereignTrust.Conductor.Hosting;
using SovereignTrust.Conductor.ServiceHost;
using Xunit;

namespace Conductor.Tests;

[Collection("Native logging ownership")]
public sealed class NativeSignalLoggingTests
{
    [Theory]
    [InlineData("Lazy")]
    [InlineData("Eager")]
    public async Task PublicFactoryExecutesStartupFixtureAndPreservesRetainedSignals(string mode)
    {
        await using var probe = await Probe.Open(mode, example: true);
        Assert.NotEmpty(probe.BootstrapLines);
        Assert.All(probe.BootstrapLines, line => Assert.DoesNotContain("message=", line));
        Assert.False(Directory.Exists(probe.LogRoot));
        var result = await probe.Runtime.ExecuteAsync(default);
        Assert.True(result.Succeeded);
        Assert.Contains(probe.Lines, line => line.Contains("Logging example started", StringComparison.Ordinal));
        var policy = probe.Get();
        Assert.Equal("Information", policy["MinimumLevel"]);
        Assert.Equal("Redacted", policy["MessageMode"]);
        probe.Configure("{\"Version\":1,\"MinimumLevel\":\"None\",\"ConsoleEnabled\":false}");
        var signal = probe.NewSignal();
        using (probe.Enter())
            foreach (var level in new[] { "Information", "Warning", "Critical" }) probe.Log(signal, level, "retained");
        Assert.Equal(3, ((IList)Property(signal, "Entries")).Count);
        Assert.True((bool)Call(signal, "Failure"));
        var positive = probe.Invoke("Assert", "{\"ValuePath\":\"Name\",\"Predicate\":\"IsString\",\"Message\":\"required\"}", probe.NewSignal());
        Assert.False((bool)Call(positive, "Failure")); Assert.True((bool)Call(positive, "HasResult"));
        var negative = probe.Invoke("Assert", "{\"ValuePath\":\"Name\",\"Predicate\":\"EqualsString\",\"Expected\":\"other\",\"Message\":\"required\"}", probe.NewSignal());
        Assert.True((bool)Call(negative, "Failure")); Assert.False((bool)Call(negative, "HasResult"));
    }

    [Theory]
    [InlineData("{\"Version\":2}")]
    [InlineData("{\"Version\":1.0}")]
    [InlineData("{\"Version\":\"1\"}")]
    [InlineData("{\"Version\":true}")]
    [InlineData("{\"Version\":1,\"unknown\":true}")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"Version\":1,\"MinimumLevel\":\"warning\"}")]
    [InlineData("{\"Version\":1,\"MinimumLevel\":\"2\"}")]
    [InlineData("{\"Version\":1,\"ConsoleEnabled\":1}")]
    [InlineData("{\"Version\":1,\"FileEnabled\":\"true\"}")]
    [InlineData("{\"Version\":1,\"MessageMode\":\"Raw\"}")]
    [InlineData("{\"Version\":1,\"Format\":\"XML\"}")]
    [InlineData("{\"Version\":1,\"FileName\":\"../escape.log\"}")]
    [InlineData("{\"Version\":1,\"FileName\":\"C:/escape.log\"}")]
    [InlineData("{\"Version\":1,\"FileName\":\"CON.log\"}")]
    [InlineData("{\"Version\":1,\"FileName\":\"COM1.log\"}")]
    [InlineData("{\"Version\":1,\"FileName\":\".hidden.log\"}")]
    [InlineData("{\"Version\":1,\"FileName\":\"a..log\"}")]
    public async Task InvalidPolicyLeavesSettingsAndFilesystemUnchanged(string config)
    {
        await using var probe = await Probe.Open();
        var before = JsonSerializer.Serialize(probe.Get().Cast<DictionaryEntry>().ToDictionary(x => x.Key.ToString()!, x => x.Value));
        var signal = probe.Invoke("ConfigureLogging", config);
        Assert.True((bool)Call(signal, "Failure")); Assert.False((bool)Call(signal, "HasResult"));
        Assert.Equal(before, JsonSerializer.Serialize(probe.Get().Cast<DictionaryEntry>().ToDictionary(x => x.Key.ToString()!, x => x.Value)));
        Assert.False(Directory.Exists(probe.LogRoot));
    }

    [Fact]
    public async Task DefaultsOmitAndRedactionFormatsBoundSensitiveContent()
    {
        await using var probe = await Probe.Open();
        var signal = probe.NewSignal();
        using (probe.Enter()) probe.Log(signal, "Warning", "SECRET_DEFAULT");
        Assert.DoesNotContain("SECRET_DEFAULT", Assert.Single(probe.Lines));
        probe.Lines.Clear();
        probe.Configure("{\"Version\":1,\"FileEnabled\":true,\"Format\":\"JsonLines\",\"MessageMode\":\"Redacted\"}");
        using (probe.Enter())
        {
            probe.Log(signal, "Warning", "Authorization: Bearer AUTH_SENTINEL password=PASS_SENTINEL secret='SECRET_SENTINEL' token=TOKEN_SENTINEL https://user:CRED_SENTINEL@example.com/a?q=QUERY_SENTINEL\nline", new Exception("EXCEPTION_SENTINEL"));
            probe.Log(signal, "Critical", new string('x', 4095) + "\nTRAIL_SENTINEL");
        }
        foreach (var line in probe.Lines)
        {
            Assert.True(line.Length <= 8192); Assert.DoesNotContain('\n', line);
            foreach (var secret in new[] { "AUTH_SENTINEL", "PASS_SENTINEL", "SECRET_SENTINEL", "TOKEN_SENTINEL", "CRED_SENTINEL", "QUERY_SENTINEL", "EXCEPTION_SENTINEL", "TRAIL_SENTINEL" }) Assert.DoesNotContain(secret, line);
            using var json = JsonDocument.Parse(line); Assert.Equal("Warning", probe.Get()["MinimumLevel"]);
            Assert.True(json.RootElement.GetProperty("scopeDepth").GetInt32() >= 0);
            Assert.Equal(32, json.RootElement.GetProperty("sessionId").GetString()!.Length);
        }
        var file = Assert.Single(Directory.GetFiles(probe.LogRoot, "*.log", SearchOption.AllDirectories));
        Assert.Equal(probe.Lines.ToArray(), File.ReadAllLines(file));
        Assert.Equal("Exception", JsonDocument.Parse(probe.Lines.First()).RootElement.GetProperty("exceptionType").GetString());
        probe.Configure("{\"Version\":1,\"FileEnabled\":true,\"FileName\":\"text.log\",\"ConsoleEnabled\":false}");
        using (probe.Enter()) probe.Log(signal, "Warning", "OMITTED");
        var text = File.ReadAllText(Assert.Single(Directory.GetFiles(probe.LogRoot, "text.log", SearchOption.AllDirectories)));
        Assert.StartsWith("timestamp=", text); Assert.Contains("levelNumber=3", text); Assert.DoesNotContain("OMITTED", text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealHostBridgesDisableFailedSinkOnceUntilReconfiguration(bool service)
    {
        var writer = new ThrowWriter(); var logger = new ThrowLogger();
        var callback = service ? ServiceApplication.DiagnosticLogger(logger) : ConsoleApplication.DiagnosticWriter(writer);
        await using var probe = await Probe.Open(callback: callback);
        var signal = probe.NewSignal();
        using (probe.Enter()) { probe.Log(signal, "Warning", "first"); probe.Log(signal, "Critical", "second"); }
        Assert.Equal(1L, probe.Get()["SinkFailureCount"]); Assert.False((bool)probe.Get()["ConsoleAvailable"]!);
        Assert.Equal(1, service ? logger.Calls : writer.Calls);
        probe.Configure("{\"Version\":1}");
        using (probe.Enter()) probe.Log(signal, "Warning", "third");
        Assert.Equal(2L, probe.Get()["SinkFailureCount"]); Assert.Equal(2, service ? logger.Calls : writer.Calls);
        Assert.Equal(3, ((IList)Property(signal, "Entries")).Count); Assert.True((bool)Call(signal, "Failure"));
        Assert.False(writer.Disposed); Assert.False(logger.Disposed);
    }

    [Fact]
    public async Task AbsentAndFilteredHostSinksAreNotDeliveryFailures()
    {
        await using var probe = await Probe.Open(callback: ServiceApplication.DiagnosticLogger(new FilteredLogger()));
        using (probe.Enter()) probe.Log(probe.NewSignal(), "Warning", "filtered");
        Assert.Equal(0L, probe.Get()["SinkFailureCount"]); Assert.True((bool)probe.Get()["ConsoleAvailable"]!);
        await using var absent = await Probe.Open(absent: true);
        using (absent.Enter()) absent.Log(absent.NewSignal(), "Warning", "absent");
        Assert.Equal(0L, absent.Get()["SinkFailureCount"]); Assert.False((bool)absent.Get()["ConsoleAvailable"]!);
    }

    [Fact]
    public async Task UnwritableFileFailsOnceWithoutBusinessFailureOrRecursion()
    {
        await using var probe = await Probe.Open();
        Directory.CreateDirectory(Path.GetDirectoryName(probe.LogRoot)!); File.WriteAllText(probe.LogRoot, "occupied");
        probe.Configure("{\"Version\":1,\"FileEnabled\":true}");
        Assert.False((bool)probe.Get()["FileAvailable"]!); Assert.Equal(1L, probe.Get()["SinkFailureCount"]);
        using (probe.Enter()) probe.Log(probe.NewSignal(), "Warning", "business");
        Assert.Equal(1L, probe.Get()["SinkFailureCount"]); Assert.Single(probe.Lines);
        probe.Configure("{\"Version\":1,\"FileEnabled\":true}"); Assert.Equal(2L, probe.Get()["SinkFailureCount"]);
        Assert.True((await probe.Runtime.ExecuteAsync(default)).Succeeded);
    }

    [Fact]
    public async Task ReparseRootIsRejectedWithoutMutatingPolicy()
    {
        await using var probe = await Probe.Open();
        var target = probe.LogRoot + "-target"; Directory.CreateDirectory(target);
        // Junctions do not need symbolic-link privilege on Windows.
        var process = new System.Diagnostics.ProcessStartInfo("cmd.exe") { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        process.ArgumentList.Add("/c"); process.ArgumentList.Add("mklink"); process.ArgumentList.Add("/J"); process.ArgumentList.Add(probe.LogRoot); process.ArgumentList.Add(target);
        using var child = System.Diagnostics.Process.Start(process)!; await child.WaitForExitAsync(); Assert.Equal(0, child.ExitCode);
        var signal = probe.Invoke("ConfigureLogging", "{\"Version\":1,\"FileEnabled\":true}");
        Assert.True((bool)Call(signal, "Failure")); Assert.False((bool)probe.Get()["FileEnabled"]!); Assert.Empty(Directory.GetFiles(target));
    }

    [Fact]
    public async Task ConcurrentSessionsRestoreNestedScopesAndCapturedCallbacksWithoutFlow()
    {
        await using var first = await Probe.Open(); await using var second = await Probe.Open();
        foreach (var probe in new[] { first, second }) probe.Configure("{\"Version\":1,\"FileEnabled\":true,\"Format\":\"JsonLines\",\"MessageMode\":\"Redacted\"}");
        await Task.WhenAll(Task.Run(() => { using (first.Enter()) for (var i = 0; i < 10; i++) first.Log(first.NewSignal(), "Warning", "FIRST_ONLY"); }),
            Task.Run(() => { using (second.Enter()) for (var i = 0; i < 10; i++) second.Log(second.NewSignal(), "Warning", "SECOND_ONLY"); }));
        using (first.Enter())
        {
            try { using (second.Enter()) { second.Log(second.NewSignal(), "Warning", "NESTED_SECOND"); throw new InvalidOperationException(); } }
            catch (InvalidOperationException) { }
            first.Log(first.NewSignal(), "Warning", "RESTORED_FIRST");
            Task dropped; using (ExecutionContext.SuppressFlow()) dropped = Task.Run(() => first.Log(first.NewSignal(), "Warning", "UNATTRIBUTED")); await dropped;
            foreach (var mapped in new[] { true, false })
            {
                var callback = first.Callback(mapped);
                Task captured; using (ExecutionContext.SuppressFlow()) captured = Task.Run(() => callback.DynamicInvoke(mapped ? "Condenser.Signal" : "Signal", "Log", first.Signal,
                    first.Parse("{\"Config\":{\"Level\":\"Warning\",\"Message\":\"CAPTURED_FIRST\"}}"), first.Signal)); await captured;
            }
        }
        Assert.Equal(2, first.Lines.Count(line => line.Contains("CAPTURED_FIRST")));
        Assert.DoesNotContain(first.Lines, line => line.Contains("SECOND") || line.Contains("UNATTRIBUTED"));
        Assert.DoesNotContain(second.Lines, line => line.Contains("FIRST"));
        var firstId = JsonDocument.Parse(first.Lines.First()).RootElement.GetProperty("sessionId").GetString();
        var secondId = JsonDocument.Parse(second.Lines.First()).RootElement.GetProperty("sessionId").GetString(); Assert.NotEqual(firstId, secondId);
        Assert.Single(Directory.GetDirectories(first.LogRoot)); Assert.Single(Directory.GetDirectories(second.LogRoot));
        var late = first.Callback(false); var count = first.Lines.Count; await first.Runtime.DisposeAsync();
        late.DynamicInvoke("Signal", "Log", first.Signal, first.Parse("{\"Config\":{\"Level\":\"Warning\",\"Message\":\"LATE\"}}"), first.Signal);
        Assert.Equal(count, first.Lines.Count);
    }

    [Fact]
    public async Task FailedBootstrapClosesStateAndDisposedSessionsHaveNoStaticRetention()
    {
        await using var probe = await Probe.Open();
        var assembly = probe.Session.GetType().Assembly;
        var current = assembly.GetType("SovereignTrust.Conductor.Native.SignalLogRouter")!.GetField("Current", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        object? failedState = null;
        Func<int, string, bool> console = (_, _) =>
        {
            var frame = Property(current, "Value"); failedState = Property(frame, "Session"); return true;
        };
        var create = probe.Session.GetType().GetMethods().Single(method => method.Name == "Create" && method.GetParameters().Length == 9);
        const string role = "{\"Name\":\"Failure\",\"EnvironmentConfig\":{\"AdapterLoading\":{\"Mode\":\"Eager\"}},\"Adapters\":[{\"IsMapped\":true,\"VirtualPath\":\"SovereignTrust.Adapters.Satellite.AzureApplicationInsights.Bad.Persistent.Run\",\"SchemaVersion\":2,\"Routes\":[],\"Resource\":[]}]}";
        Assert.Throws<TargetInvocationException>(() => create.Invoke(null, [role, "{\"Steps\":[]}", Path.GetDirectoryName(probe.LogRoot), Array.Empty<string>(), default(CancellationToken), null, console, probe.LogRoot, Array.Empty<string>()]));
        Assert.NotNull(failedState); Assert.True((bool)failedState.GetType().GetField("closed", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(failedState)!);
        Assert.Null(current.GetType().GetProperty("Value")!.GetValue(current));
        var weak = ClosedSession(); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); Assert.False(weak.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference ClosedSession()
    {
        var probe = Probe.Open().GetAwaiter().GetResult(); var weak = new WeakReference(probe.Session);
        probe.Runtime.DisposeAsync().GetAwaiter().GetResult();
        probe.Session = probe.Conductor = probe.Signal = null!; probe.Runtime = null!;
        return weak;
    }

    [Fact]
    public async Task RouterDoesNotEvaluateOmittedFormatterOrScopesAndRejectsForeignOwner()
    {
        await using var probe = await Probe.Open(); var logger = probe.Signal.GetType().GetProperty("Logger")!;
        var router = logger.GetValue(null)!;
        var context = AssemblyLoadContext.GetLoadContext(router.GetType().Assembly)!;
        var levelType = context.Assemblies.Single(a => a.GetName().Name == "Microsoft.Extensions.Logging.Abstractions").GetType("Microsoft.Extensions.Logging.LogLevel")!;
        using (probe.Enter())
        {
            var begin = router.GetType().GetMethod("BeginScope")!.MakeGenericMethod(typeof(object));
            using var scope = (IDisposable)begin.Invoke(router, [new BadString()])!;
            probe.Log(probe.NewSignal(), "Warning", "omitted");
        }
        Assert.Single(probe.Lines);
        // The Signal itself implements the canonical ILogger, so no foreign type crosses the boundary.
        var legacy = probe.NewSignal(); logger.SetValue(null, legacy);
        try
        {
            var source = probe.NewSignal(); probe.Log(source, "Warning", "legacy");
            Assert.Single(((IList)Property(source, "Entries")).Cast<object>()); Assert.Single(((IList)Property(legacy, "Entries")).Cast<object>());
            var error = Assert.Throws<TargetInvocationException>(() => probe.Enter()); Assert.Contains("NativeLoggerOwnershipConflict", error.InnerException!.Message);
        }
        finally { logger.SetValue(null, router); }
        probe.Configure("{\"Version\":1,\"Format\":\"JsonLines\"}"); probe.Lines.Clear();
        var evaluated = 0;
        Func<object, Exception?, string> formatter = (_, _) => { evaluated++; throw new Exception("FORMAT_SECRET"); };
        var log = router.GetType().GetMethod("Log")!.MakeGenericMethod(typeof(object));
        var eventType = context.Assemblies.Single(a => a.GetName().Name == "Microsoft.Extensions.Logging.Abstractions").GetType("Microsoft.Extensions.Logging.EventId")!;
        using (probe.Enter()) log.Invoke(router, [Enum.Parse(levelType, "Warning"), Activator.CreateInstance(eventType), new BadString(), null, formatter]);
        Assert.Equal(0, evaluated); Assert.DoesNotContain("signalId", Assert.Single(probe.Lines));
    }

    [Theory]
    [InlineData("{\"Version\":2,\"Sinks\":[]}")]
    [InlineData("{\"Version\":2,\"Sinks\":\"Console\"}")]
    [InlineData("{\"Version\":2,\"Sinks\":[\"Console\",\"Console\"]}")]
    [InlineData("{\"Version\":2,\"Sinks\":[\"console\"]}")]
    [InlineData("{\"Version\":2,\"Sinks\":[\"Satellite.Unauthorized\"]}")]
    [InlineData("{\"Version\":2,\"Sinks\":[\"Console\"],\"ConsoleEnabled\":true}")]
    [InlineData("{\"Version\":2,\"Sinks\":[\"File\"],\"FileEnabled\":true}")]
    [InlineData("{\"Version\":2,\"Sinks\":[\"Console\"],\"MetadataMode\":\"Raw\"}")]
    [InlineData("{\"Version\":1,\"Sinks\":[\"Console\"]}")]
    public async Task Version2RejectsInvalidSelectorsWithoutPolicyMutation(string config)
    {
        await using var probe = await Probe.Open();
        Assert.True((bool)Call(probe.Invoke("ConfigureLogging", config), "Failure"));
        Assert.Equal(1, probe.Get()["Version"]); Assert.False(Directory.Exists(probe.LogRoot));
    }

    [Theory]
    [InlineData("http://fixture.invalid/v2/track", "fixture-key")]
    [InlineData("https://user:secret@fixture.invalid/v2/track", "fixture-key")]
    [InlineData("https://fixture.invalid/v2/track?secret=value", "fixture-key")]
    [InlineData("https://fixture.invalid/v2/track#secret", "fixture-key")]
    public async Task RealAdapterPreparationRejectsUnsafeResourcesWithoutSending(string endpoint, string key)
    {
        await using var probe = await Probe.Open(ai: 1, endpoint: endpoint, key: key);
        using var transport = new RecordingHttp(); var sink = probe.Sink();
        sink.GetType().GetProperty("LoggingTransport")!.SetValue(sink, new HttpMessageInvoker(transport, false));
        Assert.True((bool)Call(probe.Invoke("ConfigureLogging", "{\"Version\":2,\"Sinks\":[\"File\",\"Satellite.Telemetry0\"]}"), "Failure"));
        Assert.Equal(1, probe.Get()["Version"]); Assert.Empty(transport.Bodies); Assert.False(Directory.Exists(probe.LogRoot));
    }

    [Fact]
    public async Task HostAllowlistAndCapabilityAreRequiredBeforeActivationAsSink()
    {
        await using var probe = await Probe.Open(ai: 1, authorized: false);
        Assert.True((bool)Call(probe.Invoke("ConfigureLogging", "{\"Version\":2,\"Sinks\":[\"Satellite.Telemetry0\"]}"), "Failure"));
        Assert.Equal(1, probe.Get()["Version"]);
        await using var nonSink = await Probe.Open(nonSink: true);
        Assert.Equal("SovereignTrust.Adapters.Lifecycle.SessionSTAdapter", Property(Call(nonSink.Conductor, "Resolve", "Session.NotSink", null), "Result").GetType().FullName);
        Assert.True((bool)Call(nonSink.Invoke("ConfigureLogging", "{\"Version\":2,\"Sinks\":[\"Session.NotSink\"]}"), "Failure"));
        Assert.Equal(1, nonSink.Get()["Version"]); Assert.False(Directory.Exists(nonSink.LogRoot));
    }

    [Fact]
    public async Task LaterCandidateFailurePreservesHealthyPolicyAfterEarlierSinkPrepared()
    {
        await using var probe = await Probe.Open(ai: 3);
        using var current = new RecordingHttp(); using var prepared = new RecordingHttp(); using var rejected = new RecordingHttp();
        var sinks = new[] { probe.Sink(0), probe.Sink(1), probe.Sink(2) }; var handlers = new[] { current, prepared, rejected };
        for (var index = 0; index < sinks.Length; index++) sinks[index].GetType().GetProperty("LoggingTransport")!.SetValue(sinks[index], new HttpMessageInvoker(handlers[index], false));
        sinks[2].GetType().GetField("jacket", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(sinks[2], probe.Parse("{\"Addresses\":[\"https://fixture.invalid/v2/track\"],\"Resource\":\"\"}"));
        probe.Configure("{\"Version\":2,\"Sinks\":[\"Console\",\"Satellite.Telemetry0\"],\"Format\":\"JsonLines\",\"MessageMode\":\"Redacted\"}");
        using (probe.Enter()) probe.Log(probe.NewSignal(), "Warning", "HEALTHY_BEFORE");
        await Until(() => current.Bodies.Count == 1);
        var failed = probe.Invoke("ConfigureLogging", "{\"Version\":2,\"Sinks\":[\"File\",\"Satellite.Telemetry1\",\"Satellite.Telemetry2\"],\"MinimumLevel\":\"Critical\",\"MessageMode\":\"Omit\"}");
        Assert.True((bool)Call(failed, "Failure"));
        Assert.True((bool)sinks[1].GetType().GetField("loggingPrepared", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(sinks[1])!);
        Assert.Empty(prepared.Bodies); Assert.Empty(rejected.Bodies); Assert.False(Directory.Exists(probe.LogRoot));
        Assert.Equal("Warning", probe.Get()["MinimumLevel"]); Assert.Equal("Redacted", probe.Get()["MessageMode"]);
        Assert.Equal("Satellite.Telemetry0", probe.SinkHealth()["Name"]); Assert.True((bool)probe.SinkHealth()["Available"]!);
        using (probe.Enter()) probe.Log(probe.NewSignal(), "Warning", "HEALTHY_AFTER");
        await Until(() => current.Bodies.Any(body => body.Contains("HEALTHY_AFTER", StringComparison.Ordinal)));
        Assert.Contains(probe.Lines, line => line.Contains("HEALTHY_AFTER", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CancelledCapturedCallbackRestoresEnclosingSessionRoute()
    {
        await using var first = await Probe.Open(); await using var second = await Probe.Open();
        foreach (var probe in new[] { first, second }) probe.Configure("{\"Version\":1,\"MessageMode\":\"Redacted\"}");
        var callback = second.Callback(false); using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        using (first.Enter())
        {
            second.Conductor.GetType().GetProperty("ExecutionCancellation")!.SetValue(second.Conductor, cancelled.Token);
            try
            {
                var error = Assert.Throws<TargetInvocationException>(() => callback.DynamicInvoke("Signal", "Log", second.Signal,
                    second.Parse("{\"Config\":{\"Level\":\"Warning\",\"Message\":\"CANCELLED_SECOND\"}}"), second.Signal));
                Assert.IsAssignableFrom<OperationCanceledException>(error.InnerException);
            }
            finally { second.Conductor.GetType().GetProperty("ExecutionCancellation")!.SetValue(second.Conductor, default(CancellationToken)); }
            first.Log(first.NewSignal(), "Warning", "RESTORED_AFTER_CANCEL");
        }
        Assert.Contains("RESTORED_AFTER_CANCEL", Assert.Single(first.Lines)); Assert.Empty(second.Lines);
    }

    [Fact]
    public async Task EmittedMetadataExcludesArbitraryIdsAndDefaultTagsAndEnforcesOptInBounds()
    {
        await using var probe = await Probe.Open(); var signal = probe.NewSignal();
        signal.GetType().GetProperty("Id")!.SetValue(signal, "ARBITRARY_ID_SECRET"); signal.GetType().GetProperty("Name")!.SetValue(signal, "NAME_DEFAULT_SECRET");
        probe.Configure("{\"Version\":2,\"Sinks\":[\"Console\"],\"Format\":\"JsonLines\"}");
        using (probe.Enter()) Call(signal, "LogMessage", "Warning", "MESSAGE_DEFAULT_SECRET", new[] { "TAG_DEFAULT_SECRET" }, null);
        var line = Assert.Single(probe.Lines); using (var json = JsonDocument.Parse(line))
        {
            foreach (var key in new[] { "signalId", "signalName", "tags", "message" }) Assert.False(json.RootElement.TryGetProperty(key, out _));
            foreach (var secret in new[] { "ARBITRARY_ID_SECRET", "NAME_DEFAULT_SECRET", "TAG_DEFAULT_SECRET", "MESSAGE_DEFAULT_SECRET" }) Assert.DoesNotContain(secret, line);
        }
        probe.Configure("{\"Version\":2,\"Sinks\":[\"Console\"],\"Format\":\"JsonLines\",\"MetadataMode\":\"Redacted\"}"); probe.Lines.Clear();
        signal.GetType().GetProperty("Name")!.SetValue(signal, new string('n', 200));
        var tags = Enumerable.Range(0, 12).Select(index => index.ToString() + new string('t', 90)).ToArray();
        using (probe.Enter()) Call(signal, "LogMessage", "Warning", "MESSAGE_DEFAULT_SECRET", tags, null);
        using var record = JsonDocument.Parse(Assert.Single(probe.Lines));
        Assert.Equal(128, record.RootElement.GetProperty("signalName").GetString()!.Length);
        var exported = record.RootElement.GetProperty("tags").EnumerateArray().ToArray(); Assert.Equal(8, exported.Length);
        Assert.All(exported, tag => Assert.Equal(64, tag.GetString()!.Length)); Assert.False(record.RootElement.TryGetProperty("signalId", out _));
    }

    [Fact]
    public async Task EmptyInstrumentationKeyFailsPreparationBeforePolicySwap()
    {
        await using var probe = await Probe.Open(ai: 1); using var handler = new RecordingHttp(); var sink = probe.Sink();
        sink.GetType().GetProperty("LoggingTransport")!.SetValue(sink, new HttpMessageInvoker(handler, false));
        sink.GetType().GetField("jacket", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(sink,
            probe.Parse("{\"Addresses\":[\"https://fixture.invalid/v2/track\"],\"Resource\":\"\"}"));
        Assert.True((bool)Call(probe.Invoke("ConfigureLogging", "{\"Version\":2,\"Sinks\":[\"Satellite.Telemetry0\"]}"), "Failure"));
        Assert.Equal(1, probe.Get()["Version"]); Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task StructuredFanoutPreservesIdentityAndTimestampWithExplicitMetadataOptIn()
    {
        await using var probe = await Probe.Open(ai: 1); using var handler = new RecordingHttp();
        var sink = probe.Sink(); sink.GetType().GetProperty("LoggingTransport")!.SetValue(sink, new HttpMessageInvoker(handler, false));
        Assert.True((bool)Call(sink, "PrepareLogging")); Assert.True((bool)Call(sink, "PrepareLogging")); Assert.Empty(handler.Bodies);
        using (ExecutionContext.SuppressFlow()) probe.Configure("{\"Version\":2,\"Sinks\":[\"Console\",\"File\",\"Satellite.Telemetry0\"],\"Format\":\"JsonLines\",\"MessageMode\":\"Redacted\",\"MetadataMode\":\"Redacted\"}");
        var signal = probe.NewSignal(); signal.GetType().GetProperty("Name")!.SetValue(signal, "name token=NAME_SECRET");
        using (probe.Enter()) Call(signal, "LogMessage", "Warning", "message password=MESSAGE_SECRET", new[] { "token=TAG_SECRET" }, null);
        await Until(() => handler.Bodies.Count == 1 && (int)probe.SinkHealth()["PendingCount"]! == 0);
        var line = Assert.Single(probe.Lines); using var json = JsonDocument.Parse(line);
        Assert.Equal(Property(signal, "Id"), json.RootElement.GetProperty("signalId").GetString());
        var entry = ((IList)Property(signal, "Entries"))[0]!;
        Assert.Equal(((DateTime)Property(entry, "CreatedDate")).ToUniversalTime().ToString("O"), json.RootElement.GetProperty("timestamp").GetString());
        Assert.DoesNotContain("NAME_SECRET", line); Assert.DoesNotContain("MESSAGE_SECRET", line);
        var body = Assert.Single(handler.Bodies); using var envelope = JsonDocument.Parse(body);
        var eventBody = envelope.RootElement[0]; Assert.Equal("fixture-key", eventBody.GetProperty("iKey").GetString());
        Assert.Equal("MessageData", eventBody.GetProperty("data").GetProperty("baseType").GetString());
        Assert.Equal(2, eventBody.GetProperty("data").GetProperty("baseData").GetProperty("severityLevel").GetInt32());
        Assert.DoesNotContain("NAME_SECRET", body); Assert.DoesNotContain("MESSAGE_SECRET", body); Assert.DoesNotContain("TAG_SECRET", body);
        Assert.Equal(line, File.ReadAllLines(Assert.Single(Directory.GetFiles(probe.LogRoot, "*.log", SearchOption.AllDirectories)))[0]);
        probe.Configure("{\"Version\":2,\"Sinks\":[\"Console\"],\"Format\":\"JsonLines\"}"); probe.Lines.Clear();
        using (probe.Enter()) probe.Log(signal, "Warning", "OMIT_SECRET");
        Assert.DoesNotContain("signalName", Assert.Single(probe.Lines)); Assert.DoesNotContain("OMIT_SECRET", Assert.Single(probe.Lines));
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("malformed")]
    [InlineData("http")]
    [InlineData("throw")]
    [InlineData("oversized")]
    public async Task RealAdapterReceiptAndTransportFailuresDisableOnlyThatSink(string failure)
    {
        await using var probe = await Probe.Open(ai: 1); using var handler = new RecordingHttp { Failure = failure };
        probe.Sink().GetType().GetProperty("LoggingTransport")!.SetValue(probe.Sink(), new HttpMessageInvoker(handler, false));
        probe.Configure("{\"Version\":2,\"Sinks\":[\"Console\",\"Satellite.Telemetry0\"],\"MessageMode\":\"Redacted\"}");
        using (probe.Enter()) probe.Log(probe.NewSignal(), "Warning", "first");
        await Until(() => (long)probe.Get()["SinkFailureCount"]! == 1);
        Assert.False((bool)probe.SinkHealth()["Available"]!);
        using (probe.Enter()) probe.Log(probe.NewSignal(), "Warning", "second");
        Assert.Equal(2, probe.Lines.Count); Assert.Single(handler.Bodies); Assert.Equal(1L, probe.Get()["SinkFailureCount"]);
    }

    [Fact]
    public async Task QueueOverflowAndRepeatedReconfigurationKeepOneSerializedWorker()
    {
        await using var probe = await Probe.Open(ai: 1); using var handler = new RecordingHttp { Hold = true, IgnoreCancellation = true, FailFirst = true };
        probe.Sink().GetType().GetProperty("LoggingTransport")!.SetValue(probe.Sink(), new HttpMessageInvoker(handler, false));
        const string config = "{\"Version\":2,\"Sinks\":[\"Console\",\"Satellite.Telemetry0\"]}";
        probe.Configure(config); using (probe.Enter()) probe.Log(probe.NewSignal(), "Warning", "enter");
        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using (probe.Enter()) for (var i = 0; i < 140; i++) probe.Log(probe.NewSignal(), "Warning", "queued");
        Assert.Equal(128, probe.SinkHealth()["PendingCount"]); Assert.Equal(12L, probe.SinkHealth()["DroppedCount"]);
        for (var i = 0; i < 3; i++) probe.Configure(config);
        Assert.Single(handler.Bodies); Assert.True((bool)probe.SinkHealth()["PriorBatchInFlight"]!); Assert.Equal(140L, probe.SinkHealth()["DroppedCount"]);
        using (probe.Enter()) probe.Log(probe.NewSignal(), "Warning", "successor");
        handler.Release.TrySetResult();
        await Until(() => handler.Bodies.Count == 2);
        Assert.Equal(1, handler.MaximumConcurrent); Assert.True((bool)probe.SinkHealth()["Available"]!); Assert.Equal(1L, probe.Get()["SinkFailureCount"]);
        Assert.All(handler.Bodies, body => Assert.InRange(JsonDocument.Parse(body).RootElement.GetArrayLength(), 1, 16));
    }

    [Fact]
    public async Task SinkRecursiveSignalIsRetainedButNotForwardedAndCooperativeDrainCompletes()
    {
        await using var probe = await Probe.Open(ai: 1); using var handler = new RecordingHttp { Hold = true };
        var sink = probe.Sink(); var recursive = probe.NewSignal();
        handler.OnSend = () => { using (probe.Enter()) probe.Log(recursive, "Warning", "RECURSION_SECRET"); };
        sink.GetType().GetProperty("LoggingTransport")!.SetValue(sink, new HttpMessageInvoker(handler, false));
        probe.Configure("{\"Version\":2,\"Sinks\":[\"Console\",\"Satellite.Telemetry0\"],\"MessageMode\":\"Redacted\"}");
        using (probe.Enter()) probe.Log(probe.NewSignal(), "Warning", "original");
        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(((IList)Property(recursive, "Entries")).Cast<object>()); Assert.Single(probe.Lines); Assert.DoesNotContain("RECURSION_SECRET", Assert.Single(probe.Lines));
        var draining = probe.Runtime.DisposeAsync().AsTask(); Assert.False(draining.IsCompleted);
        handler.Release.TrySetResult(); await draining.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True((bool)sink.GetType().GetField("loggingDisposed", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(sink)!);
        Assert.Single(handler.Bodies); Assert.False(handler.Disposed);
    }

    [Fact]
    public async Task AggregateDrainDefersOnlyInFlightAdapterDisposalAndHonorsExternalTransportOwnership()
    {
        await using var probe = await Probe.Open(ai: 2);
        using var first = new RecordingHttp { Hold = true, IgnoreCancellation = true };
        using var second = new RecordingHttp { Hold = true, IgnoreCancellation = true };
        var sinks = new[] { probe.Sink(0), probe.Sink(1) };
        sinks[0].GetType().GetProperty("LoggingTransport")!.SetValue(sinks[0], new HttpMessageInvoker(first, false));
        sinks[1].GetType().GetProperty("LoggingTransport")!.SetValue(sinks[1], new HttpMessageInvoker(second, false));
        probe.Configure("{\"Version\":2,\"Sinks\":[\"Satellite.Telemetry0\",\"Satellite.Telemetry1\"]}");
        using (probe.Enter()) probe.Log(probe.NewSignal(), "Warning", "drain");
        await Task.WhenAll(first.Entered.Task, second.Entered.Task).WaitAsync(TimeSpan.FromSeconds(5));
        var watch = System.Diagnostics.Stopwatch.StartNew(); await probe.Runtime.DisposeAsync(); Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3));
        Assert.All(sinks, sink => Assert.False((bool)sink.GetType().GetField("loggingDisposed", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(sink)!));
        first.Release.TrySetResult(); second.Release.TrySetResult();
        await Until(() => sinks.All(sink => (bool)sink.GetType().GetField("loggingDisposed", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(sink)!));
        Assert.False(first.Disposed); Assert.False(second.Disposed);
    }

    private static async Task Until(Func<bool> assertion)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!assertion()) await Task.Delay(10, timeout.Token);
    }
    private sealed class RecordingHttp : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<string> Bodies = new();
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Hold, IgnoreCancellation, Disposed, FailFirst;
        internal Action? OnSend;
        internal string Failure = "";
        private int concurrent;
        internal int MaximumConcurrent;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var current = Interlocked.Increment(ref concurrent); MaximumConcurrent = Math.Max(MaximumConcurrent, current);
            try
            {
                Assert.Equal("https://fixture.invalid/v2/track", request.RequestUri!.AbsoluteUri);
                var body = await request.Content!.ReadAsStringAsync(token); Bodies.Enqueue(body); OnSend?.Invoke(); Entered.TrySetResult();
                if (Hold) { if (IgnoreCancellation) await Release.Task; else await Release.Task.WaitAsync(token); }
                if (Failure == "throw" || FailFirst && Bodies.Count == 1) throw new IOException("TRANSPORT_SECRET");
                var count = JsonDocument.Parse(body).RootElement.GetArrayLength();
                return new HttpResponseMessage(Failure == "http" ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
                { Content = new StringContent(Failure == "malformed" ? "invalid" : Failure == "oversized" ? new string('x', 16385) : $"{{\"itemsReceived\":{count},\"itemsAccepted\":{(Failure == "partial" ? 0 : count)},\"errors\":[]}}") };
            }
            finally { Interlocked.Decrement(ref concurrent); }
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    private sealed class BadString { public override string ToString() => throw new Exception("SCOPE_SECRET"); }
    private sealed class ThrowWriter : StringWriter { public int Calls; public bool Disposed; public override void WriteLine(string? line) { Calls++; throw new IOException("WRITER_SECRET"); } protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); } }
    private sealed class ThrowLogger : ILogger, IDisposable { public int Calls; public bool Disposed; public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null; public bool IsEnabled(LogLevel level) => true; public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) { Calls++; throw new IOException("PROVIDER_SECRET"); } public void Dispose() => Disposed = true; }
    private sealed class FilteredLogger : ILogger { public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null; public bool IsEnabled(LogLevel level) => false; public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) { } }

    private static object Property(object target, string name) => target.GetType().GetProperty(name)!.GetValue(target)!;
    private static object Call(object target, string name, params object?[] args) => target.GetType().GetMethods().Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(target, args)!;

    private sealed class Probe : IAsyncDisposable
    {
        internal required IApplicationRuntime Runtime;
        internal required object Session, Conductor, Signal;
        internal required string LogRoot;
        internal ConcurrentQueue<string> Lines = new();
        internal string[] BootstrapLines = [];
        internal static async Task<Probe> Open(string mode = "Lazy", bool example = false, Func<int, string, bool>? callback = null, bool absent = false,
            int ai = 0, bool authorized = true, string endpoint = "https://fixture.invalid/v2/track", string key = "fixture-key", bool nonSink = false)
        {
            using var fixture = new NativeRuntimeTests.NativeFixture();
            var app = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Native", "signal-logging.app.json")))!;
            var role = app["Agents"]![0]!["Roles"]![0]!;
            role["EnvironmentConfig"]!["AdapterLoading"]!["Mode"] = mode;
            for (var index = 0; index < ai; index++) role["Adapters"]!.AsArray().Add(new JsonObject
            {
                ["Name"] = "Telemetry" + index, ["VirtualPath"] = "SovereignTrust.Adapters.Satellite.AzureApplicationInsights.Telemetry" + index + ".Persistent.Run",
                ["SchemaVersion"] = 2, ["IsMapped"] = true,
                ["Routes"] = new JsonArray(new JsonObject { ["Key"] = "primary", ["Address"] = endpoint, ["ResourceKey"] = "instrumentation" }),
                ["Resource"] = new JsonArray(new JsonObject { ["Key"] = "instrumentation", ["InstrumentationKey"] = key })
            });
            if (nonSink) role["Adapters"]!.AsArray().Add(new JsonObject { ["Name"] = "NotSink", ["VirtualPath"] = "SovereignTrust.Adapters.Session.ST.NotSink.Persistent.Run",
                ["IsMapped"] = true, ["Addresses"] = new JsonArray(fixture.ContentRoot, fixture.ContentRoot) });
            if (!example) { role["Plan"]!["Steps"] = new JsonArray(); role["Plan"]!["ReturnKeys"] = new JsonArray(); }
            File.WriteAllText(fixture.AppPath, app.ToJsonString());
            var lines = new ConcurrentQueue<string>(); var root = Path.Combine(fixture.ContentRoot, "logs");
            var factory = new NativeRuntimeFactory(absent ? null : callback ?? ((_, line) => { lines.Enqueue(line); return true; }), root,
                authorized ? Enumerable.Range(0, ai).Select(index => "Satellite.Telemetry" + index).Concat(nonSink ? ["Session.NotSink"] : Array.Empty<string>()).ToArray() : []);
            var runtime = await factory.CreateAsync(await new AppLoader().LoadAsync(new(fixture.AppPath), default), HostCredentials.Developer(), default);
            var session = runtime.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Single(f => f.FieldType == typeof(object)).GetValue(runtime)!;
            var native = session.GetType().GetField("runtime", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(session)!;
            var bootstrap = lines.ToArray(); lines.Clear();
            return new Probe { Runtime = runtime, Session = session, Conductor = Property(native, "Conductor"), Signal = Property(native, "BootstrapSignal"), LogRoot = root, Lines = lines, BootstrapLines = bootstrap };
        }
        internal IDisposable Enter() => (IDisposable)Session.GetType().GetMethod("Lifecycle", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(Session, ["Logging.EnterScope", null])!;
        internal object Parse(string json) => Signal.GetType().Assembly.GetType("SignalGraph.ValueData")!.GetMethod("Parse", [typeof(string)])!.Invoke(null, [json])!;
        internal object NewSignal() => Signal.GetType().GetMethod("Start", [typeof(string)])!.Invoke(null, ["LoggingFixture"])!;
        internal void Log(object signal, string level, string message, Exception? error = null) => Call(signal, "LogMessage", level, message, null, error);
        internal object Invoke(string activity, string? config = null, object? item = null)
        { using var scope = Enter(); return Call(Conductor, "InvokeFamily", "Condenser", "Signal", activity, Signal, Parse(config is null ? "{}" : "{\"Config\":" + config + "}"), item ?? NewSignal()); }
        internal void Configure(string config) { var result = Invoke("ConfigureLogging", config); Assert.False((bool)Call(result, "Failure")); Assert.True((bool)Call(result, "HasResult")); }
        internal IDictionary Get() => (IDictionary)Property(Invoke("GetLoggingConfiguration"), "Result");
        internal object Sink(int index = 0) => Property(Call(Conductor, "Resolve", "Satellite.Telemetry" + index, null), "Result");
        internal IDictionary SinkHealth() => (IDictionary)((Array)Get()["Sinks"]!).GetValue(0)!;
        internal Delegate Callback(bool mapped)
        {
            var module = AssemblyBuilder.DefineDynamicAssembly(new("LoggingCallback" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("Fixtures");
            var builder = module.DefineType("Callback", TypeAttributes.Public | TypeAttributes.Sealed, typeof(MulticastDelegate));
            builder.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(object), typeof(nint)]).SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
            var invoke = builder.DefineMethod("Invoke", MethodAttributes.Public | MethodAttributes.Virtual, Signal.GetType(), [typeof(string), typeof(string), Signal.GetType(), typeof(object), Signal.GetType()]);
            invoke.DefineParameter(1, ParameterAttributes.None, mapped ? "adapter" : "slot"); invoke.SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
            var args = new object?[] { builder.CreateType()!, null };
            Assert.True((bool)Conductor.GetType().GetMethod("TryActivationService", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(Conductor, args)!);
            return (Delegate)args[1]!;
        }
        public ValueTask DisposeAsync() => Runtime.DisposeAsync();
    }
}

[CollectionDefinition("Native logging ownership", DisableParallelization = true)]
public sealed class NativeLoggingOwnershipCollection { }
