using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;
using SovereignTrust.Foundation.Wrappers.Adapters;
using ValueData = SignalGraph.ValueData;
using ExecutionContext = SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution.ExecutionContext;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;

// ContractStatus: Enforced; ActivityScope: AdapterAgnostic; Activities: Execute
// ActivityValidation: OnInvoke, BeforeDispatch; UnsupportedActivity: FailedSignal; ActivityComparison: CaseInsensitive
public sealed class ExecutionCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("ExecutionCondenser.Control");
    public ExecutionCondenser(Conductor conductor)
    {
        Conductor = conductor;
        TestRuntimeObserver?.Invoke(conductor);
    }

    sealed class RestInvocation
    {
        internal Conductor Owner;
        internal ExecutionHttpRequest Prepared;
        internal ExecutionContext Context;
        internal CancellationToken Cancellation;
        internal ExecutionAttemptOutcome Outcome;
        internal string Classifier;
        internal bool Preparing;
        internal Guid OperationId;
        internal RestCapability Capability;
        internal ExecutionRestResourceBinding ResourceBinding;
    }
    static readonly AsyncLocal<RestInvocation> invocation = new();
    internal sealed record RestCapability(Func<ExecutionHttpRequest, string> ResourceScope,
        Func<ExecutionHttpRequest, ExecutionHttpResponse, ExecutionAttemptOutcome> Classify,
        Func<ExecutionHttpRequest, IExecutionClock> Clock = null, Func<int, int> Random = null);
    static readonly Dictionary<string, RestCapability> capabilities = new(StringComparer.Ordinal);
    internal static Action<string, Guid, int, Guid> TestObserver = null;
    internal static Action<Guid, ExecutionHttpRequest> TestPreparedObserver = null;
    internal static Action<Signal, object, Signal, Signal> TestStepObserver = null;
    internal static Action<Conductor> TestRuntimeObserver = null;
    internal static void ObserveStep(Signal item, object step, Signal result, Signal owner) => TestStepObserver?.Invoke(item, step, result, owner);
    internal static void RegisterTestCapability(string name, RestCapability capability)
    {
        lock (capabilities)
        {
            if (capabilities.ContainsKey(name))
            {
                throw new ArgumentException("Duplicate execution capability.");
            }
            capabilities.Add(name, capability);
        }
        ServiceAdmissionRegistry.Shared.RegisterClassifier(name);
    }
    // Legacy observer field; native execution has no PowerShell runspace.
    static Guid RunspaceId() => Guid.Empty;
    internal static void Observe(string stage, Guid operation) => TestObserver?.Invoke(stage, operation, Environment.CurrentManagedThreadId, RunspaceId());
    public static void ObserveFailureOwner(Signal signal)
    {
        if (signal?.GetProperty("ExecutionSummary") is ExecutionSummary summary)
        {
            Observe("FailureHandler", summary.OperationId);
        }
    }
    public static void ObservePreparation(Conductor conductor)
    {
        if (invocation.Value?.Owner == conductor && invocation.Value.Preparing)
        {
            Observe("RestPreparation", invocation.Value.OperationId);
        }
    }
    static Dictionary<string, object> Bag(object value)
    {
        if (value == null || value is string || !(value is IDictionary || value is JObject))
        {
            throw new ArgumentException("Expected an execution property bag.");
        }
        if (value is JObject json)
        {
            return json.Properties().ToDictionary(property => property.Name, property => ValueData.FromToken(property.Value), StringComparer.Ordinal);
        }
        return ValueData.Members(value).ToDictionary(member => member.Key, member => member.Value, StringComparer.Ordinal);
    }
    static bool Has(object value, string name) => Paths.TryMember(value, name, out _);
    internal static bool TryExactMember(object value, string name, out object member)
    {
        member = null;
        if (value == null)
        {
            return false;
        }
        if (value is JObject json)
        {
            var property = json.Property(name, StringComparison.Ordinal);
            if (property == null)
            {
                return false;
            }
            member = ValueData.FromToken(property.Value);
            return true;
        }
        foreach (var pair in ValueData.Members(value))
        {
            if (string.Equals(pair.Key, name, StringComparison.Ordinal))
            {
                member = pair.Value;
                return true;
            }
        }
        return false;
    }
    internal static Signal ValidateStepPolicy(object step, Signal item)
    {
        object policy;
        var config = Paths.Read(step, "Config");
        bool explicitExecute = ValueData.String(step, "Adapter").Equals("Condenser.Execution", StringComparison.OrdinalIgnoreCase);
        if (explicitExecute && !ValueData.String(step, "Activity").Equals("Execute", StringComparison.OrdinalIgnoreCase))
        {
            return Failed(item, "UnsupportedActivity");
        }
        if (!TryExactMember(config, "Execution", out policy))
        {
            return explicitExecute ? Failed(item, "InvalidPolicy") : null;
        }
        try
        {
            ExecutionPolicy.Parse(Bag(policy));
            return null;
        }
        catch (Exception error)
        {
            return Failed(item, "InvalidPolicy", error);
        }
    }
    static Signal Failed(Signal parent, string reason, Exception error = null)
    {
        var operationSignal = SignalGraph.Signal.Start("ExecutionCondenser.Execute", parent);
        operationSignal.AddProperty("ExecutionSummary", new ExecutionSummary(Guid.NewGuid(), "TerminalFailure", reason, 0, 0, 0, 0, null, true, new List<ExecutionAttemptSummary>()));
        if (error == null)
        {
            error = new ArgumentException(reason);
        }
        if (reason is "InvalidPolicy" or "InvalidService" or "UnsupportedActivity")
        {
            error.Data["STFailureConfigurationInvalid"] = true;
        }
        return operationSignal.LogMessage("Critical", "Execution failed: " + reason + ".", null, error);
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        if (!string.Equals(activity, "Execute", StringComparison.OrdinalIgnoreCase))
        {
            return Failed(item, "UnsupportedActivity");
        }
        try
        {
            var config = Bag(Paths.Read(plan, "Config"));
            if (config.Keys.Any(key => key is not ("Operation" or "Execution" or "OnFailure"))
                || !config.TryGetValue("Operation", out var operation) || !config.TryGetValue("Execution", out var policy))
            {
                return Failed(item, "InvalidPolicy");
            }
            var body = Bag(operation);
            foreach (var member in body.Keys)
            {
                if (member is "Key" or "Format" or "Transform" or "Path" or "HydrationPlan" or "DeferredHydrationPlan" or "ContentFormat"
                    or "ExitAfterAdapter" or "ExitAfterAdapterNoResult" or "ExitAfterTransform" or "Goto" or "Phase" or "Steps"
                    || member.StartsWith("Exit", StringComparison.Ordinal))
                {
                    return Failed(item, "InvalidPolicy");
                }
            }
            if (TryExactMember(Paths.Read(operation, "Config"), "Execution", out _))
            {
                return Failed(item, "InvalidPolicy");
            }
            return ExecutePrepared(operation, policy, conduction, item);
        }
        catch (Exception error)
        {
            return Failed(item, "InvalidPolicy", error);
        }
    }
    public Signal ExecutePrepared(object operation, object policyValue, Signal conduction, Signal item)
    {
        long invocationStart = System.Diagnostics.Stopwatch.GetTimestamp();
        ExecutionPolicy policy;
        try
        {
            policy = ExecutionPolicy.Parse(Bag(policyValue));
        }
        catch (Exception error)
        {
            return Failed(item, "InvalidPolicy", error);
        }
        if (invocation.Value != null || ExecutionEngine.HasRetryOwner)
        {
            return Failed(item, "NestedOwner");
        }
        if (Conductor.ExecutionCancellation.IsCancellationRequested)
        {
            return Failed(item, "Cancelled", new OperationCanceledException("Execution cancelled."));
        }
        if (Conductor.ExecutionCallerTimeoutMs is <= 0)
        {
            return Failed(item, "DeadlineExceeded", new TimeoutException("Caller deadline exceeded."));
        }
        if (!string.Equals(ValueData.String(operation, "Adapter"), "Condenser.Rest", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(ValueData.String(operation, "Activity")) || ValueData.String(operation, "Activity").ToUpperInvariant() is not ("GET" or "HEAD" or "POST"))
        {
            return Failed(item, "InvalidPolicy");
        }
        try
        {
            ValidateModes(operation);
        }
        catch (Exception error)
        {
            return Failed(item, "InvalidPolicy", error);
        }
        var restInvocation = new RestInvocation { Owner = Conductor, Preparing = true, Classifier = "TerminalOnly", OperationId = Guid.NewGuid() };
        ExecutionService service = null;
        try
        {
            if (policy.Service != null)
            {
                service = Conductor.ExecutionRegistry.Definition(policy.Service);
                restInvocation.Classifier = service.Classifier;
                if (Conductor.ExecutionRegistry.IsNativeRestClassifier(restInvocation.Classifier))
                {
                    var identity = RestIdentity(operation);
                    restInvocation.ResourceBinding = Conductor.ExecutionRegistry.ResolveRestBinding(policy.Service, identity.Uri, identity.Method, restInvocation.Classifier);
                    restInvocation.Capability = new RestCapability(_ => restInvocation.ResourceBinding.ResourceScope,
                        (request, response) => restInvocation.ResourceBinding.Classify(request.Method, response));
                }
                else
                {
                    lock (capabilities)
                    {
                        capabilities.TryGetValue(restInvocation.Classifier, out restInvocation.Capability);
                    }
                    if (restInvocation.Classifier == "TerminalOnly" || restInvocation.Capability == null)
                    {
                        return Failed(item, "InvalidService");
                    }
                }
            }
            invocation.Value = restInvocation;
            Signal prepared;
            try
            {
                prepared = Conductor.InvokeFamily("Condenser", "Rest", ValueData.String(operation, "Activity"), conduction, operation, item);
            }
            finally
            {
                invocation.Value = null;
            }
            if (prepared == null || prepared.Failure() || restInvocation.Prepared == null)
            {
                if (prepared?.Failure() == true)
                {
                    prepared.AddProperty("ExecutionSummary", new ExecutionSummary(Guid.NewGuid(), "TerminalFailure", "InvalidPolicy", 0, 0, 0, 0, policy.Service, true, new List<ExecutionAttemptSummary>()));
                    return prepared;
                }
                return Failed(item, "InvalidPolicy");
            }
            RestCapability capability = restInvocation.Capability;
            if (restInvocation.ResourceBinding != null)
            {
                Conductor.ExecutionRegistry.ResolveRestBinding(policy.Service, restInvocation.Prepared.Uri, restInvocation.Prepared.Method, restInvocation.Classifier, restInvocation.ResourceBinding);
            }
            // A generic transport cannot establish a provider account/resource binding from caller JSON.
            // Service-bound REST requires a native registered resource resolver; TerminalOnly remains available without service admission.
            if (service != null && capability == null)
            {
                return Failed(item, "InvalidService");
            }
            string scope = capability?.ResourceScope(restInvocation.Prepared) ?? "";
            var binding = new ExecutionBinding(restInvocation.Prepared.Uri.GetLeftPart(UriPartial.Authority), scope, restInvocation.Classifier, (context, cancellation) =>
            {
                restInvocation.Context = context;
                restInvocation.Cancellation = cancellation;
                restInvocation.Preparing = false;
                restInvocation.Outcome = null;
                invocation.Value = restInvocation;
                Observe("AdapterEntry", context.OperationId);
                try
                {
                    var attemptItem = SignalGraph.Signal.Start("ExecutionCondenser.Attempt");
                    if (item.HasPointer())
                    {
                        attemptItem.SetPointer(item.GetPointer());
                    }
                    if (item.Jacket != null)
                    {
                        attemptItem.SetJacket(item.Jacket);
                    }
                    if (item.HasResult())
                    {
                        attemptItem.SetResult(item.Result);
                    }
                    var result = Conductor.InvokeFamily("Condenser", "Rest", ValueData.String(operation, "Activity"), conduction, operation, attemptItem);
                    return restInvocation.Outcome ?? new ExecutionAttemptOutcome(ExecutionDisposition.TerminalFailure, finalSignal: result, providerCode: "MissingTrustedOutcome", hadFailureSignal: result.Failure());
                }
                finally
                {
                    invocation.Value = null;
                }
            });
            int preparationElapsed = (int)Math.Min(int.MaxValue, System.Diagnostics.Stopwatch.GetElapsedTime(invocationStart).TotalMilliseconds);
            int remainingTotal = Math.Max(0, Math.Min(policy.TotalTimeoutMs, Conductor.ExecutionCallerTimeoutMs ?? policy.TotalTimeoutMs) - preparationElapsed);
            var execution = new ExecutionEngine(Conductor.ExecutionRegistry, capability?.Clock?.Invoke(restInvocation.Prepared), capability?.Random).Execute(Bag(policyValue), binding, Conductor.ExecutionCancellation, remainingTotal, restInvocation.OperationId, preparationElapsed);
            var operationSignal = SignalGraph.Signal.Start("ExecutionCondenser.Execute", item);
            operationSignal.AddProperty("ExecutionSummary", execution.Summary);
            operationSignal.AddProperty("CleanupComplete", execution.Summary.CleanupComplete);
            if (execution.Success)
            {
                if (execution.FinalAttempt.FinalSignal is Signal finalSignal)
                {
                    operationSignal.MergeSignal(finalSignal);
                }
                if (execution.FinalAttempt.HasResult)
                {
                    operationSignal.Result = execution.FinalAttempt.Result;
                }
            }
            else
            {
                if (execution.Summary.FinalDisposition == "Fatal")
                {
                    operationSignal.AddProperty("IterationFatal", true);
                }
                var error = execution.FinalAttempt?.Error;
                if (execution.Summary.Reason == "Cancelled")
                {
                    error = error as OperationCanceledException ?? new OperationCanceledException("Execution cancelled.");
                }
                if (execution.Summary.Reason is "InvalidPolicy" or "InvalidService")
                {
                    error ??= new ArgumentException(execution.Summary.Reason);
                    error.Data["STFailureConfigurationInvalid"] = true;
                }
                operationSignal.LogMessage("Critical", "Execution failed: " + execution.Summary.Reason + ".", null, error);
                if (execution.FinalAttempt?.FinalSignal is Signal failedSignal)
                {
                    operationSignal.MergeSignal(failedSignal);
                }
                operationSignal.Result = null;
            }
            return operationSignal;
        }
        catch (Exception error)
        {
            return Failed(item, error is ArgumentException ? "InvalidService" : "TerminalFailure", error);
        }
        finally
        {
            invocation.Value = null;
        }
    }
    public static bool IsDelegatedRest(Conductor conductor) => conductor != null && invocation.Value?.Owner == conductor;
    public static bool IsRestAttempt(Conductor conductor) => IsDelegatedRest(conductor) && !invocation.Value.Preparing;
    public static Signal InvokeDelegatedRest(Conductor conductor, object plan, Signal item)
    {
        var restInvocation = invocation.Value;
        if (conductor == null || restInvocation == null || restInvocation.Owner != conductor)
        {
            throw new InvalidOperationException("No trusted REST execution owner.");
        }
        var operationSignal = SignalGraph.Signal.Start("ExecutionCondenser.Rest", item);
        if (restInvocation.Preparing)
        {
            var config = Paths.Read(plan, "Config");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Paths.Read(config, "Headers") is object rawHeaders)
            {
                foreach (var header in ValueData.Members(rawHeaders))
                {
                    headers.Add(header.Key, ValueData.Text(header.Value));
                }
            }
            if (Paths.Read(config, "BearerToken") is object bearer && !string.IsNullOrWhiteSpace(ValueData.Text(bearer)))
            {
                headers["Authorization"] = "Bearer " + ValueData.Text(bearer);
            }
            var identity = RestIdentity(plan);
            restInvocation.Prepared = new ExecutionHttpRequest(identity.Method, identity.Uri, Paths.Read(config, "Body"), headers, ValueData.String(config, "ContentType", "application/json; charset=utf-8"),
                Has(config, "Form"), Has(config, "SourcePath") || Has(config, "InFile"), Has(config, "TargetPath") || Has(config, "OutFile"), Has(config, "Streaming") || Has(config, "Stream"));
            TestPreparedObserver?.Invoke(restInvocation.OperationId, restInvocation.Prepared);
            Observe("Materialization", restInvocation.OperationId);
            return operationSignal;
        }
        restInvocation.Context.AssertOwner();
        Observe("TransportEntry", restInvocation.Context.OperationId);
        var raw = ExecutionHttpSender.Send(restInvocation.Prepared, restInvocation.Context, restInvocation.Cancellation, response =>
        {
            Observe("Classification", restInvocation.Context.OperationId);
            RestCapability capability = restInvocation.Capability;
            return capability != null ? capability.Classify(restInvocation.Prepared, response) : new ExecutionAttemptOutcome(response.Status is >= 200 and <= 299 ? ExecutionDisposition.Succeeded : ExecutionDisposition.TerminalFailure, result: response.Status is >= 200 and <= 299 ? response : null, status: response.Status);
        });
        object value = raw.Result;
        if (value is ExecutionHttpResponse http)
        {
            value = http.Status == 204 || restInvocation.Prepared.Method == "HEAD" ? null : ParseBody(http.Body);
            if (ValueData.Truth(Paths.Read(plan, "Config.ReturnHttpStatus")))
            {
                value = ValueData.Dictionary("StatusCode", http.Status, "Headers", http.Headers, "Response", value);
            }
        }
        if (raw.Disposition is ExecutionDisposition.Succeeded or ExecutionDisposition.Accepted)
        {
            if (value != null)
            {
                operationSignal.Result = value;
            }
        }
        else
        {
            operationSignal.LogMessage("Critical", "Delegated REST attempt failed.", null, raw.Error);
        }
        restInvocation.Outcome = new ExecutionAttemptOutcome(raw.Disposition, raw.Acceptance, raw.Replay, value, operationSignal, raw.ProviderCode, raw.Status, raw.RetryAfter,
            raw.CleanupComplete, raw.CancellationAcknowledged, raw.Error, raw.PendingTermination, raw.StableIdempotencyKey, raw.RetryAfterDiagnostic, hadFailureSignal: operationSignal.Failure());
        return operationSignal;
    }
    static (Uri Uri, string Method) RestIdentity(object plan)
    {
        var config = Paths.Read(plan, "Config");
        string uri = ValueData.String(config, "Uri");
        string query = ValueData.String(config, "Querystring");
        if (query.Length != 0 && !uri.EndsWith(query, StringComparison.Ordinal))
        {
            uri += query;
        }
        return (new Uri(uri), ValueData.String(config, "Method", ValueData.String(plan, "Activity")).ToUpperInvariant());
    }
    static void ValidateModes(object operation)
    {
        var config = Paths.Read(operation, "Config");
        string method = ValueData.String(config, "Method", ValueData.String(operation, "Activity")).ToUpperInvariant();
        object body = Paths.Read(config, "Body");
        if (method is not ("GET" or "HEAD" or "POST") || (method == "POST" && body is not (string or byte[])) || (method != "POST" && body != null) ||
            new[] { "Form", "SourcePath", "InFile", "TargetPath", "OutFile", "Streaming", "Stream" }.Any(name => Has(config, name)))
        {
            throw new ArgumentException("InvalidPolicy: unsupported delegated HTTP request mode.");
        }
        if (!Uri.TryCreate(ValueData.String(config, "Uri"), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
        {
            throw new ArgumentException("InvalidPolicy: invalid delegated HTTP URI.");
        }
    }
    static object ParseBody(byte[] bytes)
    {
        string text = Encoding.UTF8.GetString(bytes);
        if (text.Length == 0)
        {
            return "";
        }
        try
        {
            return JsonValue(JToken.Parse(text));
        }
        catch (Newtonsoft.Json.JsonReaderException)
        {
            return text;
        }
    }
    static object JsonValue(JToken token) => token switch
    {
        JObject obj => obj.Properties().ToDictionary(p => p.Name, p => JsonValue(p.Value), StringComparer.Ordinal),
        JArray array => array.Select(JsonValue).ToArray(),
        JValue scalar => scalar.Value,
        _ => null
    };
    public static Signal ConfigureServices(Conductor conductor, object selectedHostRole)
        => ConfigureServices(conductor, selectedHostRole, null);
    public static Signal ConfigureServices(Conductor conductor, object selectedHostRole, IEnumerable<ExecutionRestResourceBinding> bindings)
    {
        var operationSignal = SignalGraph.Signal.Start("ExecutionCondenser.ConfigureServices");
        try
        {
            TestRuntimeObserver?.Invoke(conductor);
            var nativeBindings = bindings?.ToArray();
            if (!TryExactMember(selectedHostRole, "ExecutionServices", out var definitions))
            {
                if (nativeBindings?.Length > 0)
                {
                    throw new ArgumentException("InvalidService: selected role definitions required.");
                }
                return operationSignal;
            }
            if (definitions == null || definitions is string || definitions is not IEnumerable || definitions is IDictionary)
            {
                throw new ArgumentException("InvalidService: ExecutionServices must be an array.");
            }
            var parsed = ValueData.Items(definitions).Select(definition => (object)Bag(definition));
            if (nativeBindings == null)
            {
                conductor.ExecutionRegistry.Register(parsed, true);
            }
            else
            {
                conductor.ExecutionRegistry.RegisterRest(parsed, nativeBindings);
            }
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", "InvalidService: execution service initialization failed.", null, error);
        }
        return operationSignal;
    }
}
