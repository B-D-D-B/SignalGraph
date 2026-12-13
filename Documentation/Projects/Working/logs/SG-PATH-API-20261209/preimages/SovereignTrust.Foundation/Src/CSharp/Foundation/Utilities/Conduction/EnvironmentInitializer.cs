using System;
using System.Collections.Generic;
using System.Collections;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;


namespace SovereignTrust.Foundation.Utilities.Conduction;

public sealed class EnvironmentRuntime
{
    public object Environment { get; internal set; }
    public Conductor Conductor { get; internal set; }
    public Signal ConductionSignal { get; internal set; }
    public Signal EnvironmentSignal { get; internal set; }
    public Signal ConductorSignal { get; internal set; }
    public Signal ConductorJacketSignal { get; internal set; }
    public Signal BootstrapSignal { get; internal set; }
    public string CreationOwner => "NativeEnvironmentInitializer";
    public Guid CreationIdentifier { get; } = Guid.NewGuid();
    sealed class WorkerFailureBinding
    {
        internal readonly SovereignTrust.Foundation.Utilities.Threading.WorkerFailureContext Metadata;
        internal readonly object Work, Context;
        internal WorkerFailureBinding(SovereignTrust.Foundation.Utilities.Threading.WorkerFailureContext metadata, object work, object context)
        {
            Metadata = metadata;
            Work = work;
            Context = context;
        }
    }
    WorkerFailureBinding workerFailureBinding;
    public SovereignTrust.Foundation.Utilities.Threading.WorkerFailureContext WorkerFailureContext => System.Threading.Volatile.Read(ref workerFailureBinding)?.Metadata;
    internal void BindWorkerFailureContext(SovereignTrust.Foundation.Utilities.Threading.WorkerFailureContext context, object work, object businessContext)
    {
        var candidateBinding = new WorkerFailureBinding(context, work, businessContext);
        var priorBinding = System.Threading.Interlocked.CompareExchange(ref workerFailureBinding, candidateBinding, null);
        if (priorBinding != null && (!ReferenceEquals(priorBinding.Metadata, context) || !ReferenceEquals(priorBinding.Work, candidateBinding.Work) || !ReferenceEquals(priorBinding.Context, candidateBinding.Context)))
        {
            throw new InvalidOperationException("Runtime already belongs to another task failure binding.");
        }
    }
    internal SovereignTrust.Foundation.Utilities.Threading.WorkerFailureContext GetWorkerFailureContext(object work, object context)
    {
        var binding = System.Threading.Volatile.Read(ref workerFailureBinding);
        if (binding == null)
        {
            return null;
        }
        if (Convert.ToInt32(Paths.Read(work, "Index")) != binding.Metadata.WorkerIndex || !ReferenceEquals(binding.Work, work) || !ReferenceEquals(binding.Context, context))
        {
            throw new InvalidOperationException("Bound native worker task/index/context mismatch.");
        }
        return binding.Metadata;
    }
}

public static class EnvironmentInitializer
{
    public static Signal InitializeExecutionServices(EnvironmentRuntime runtime, object selectedHostRole)
    {
        if (runtime?.Conductor == null)
        {
            return Signal.Start("InitializeExecutionServices").LogMessage("Critical", "InvalidService: runtime is required.");
        }
        return SovereignTrust.Foundation.Classes.Adapters.Condenser.ExecutionCondenser.ConfigureServices(runtime.Conductor, selectedHostRole);
    }
    public static Signal InitializeExecutionServices(EnvironmentRuntime runtime, object selectedHostRole,
        IEnumerable<SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution.ExecutionRestResourceBinding> bindings)
    {
        if (runtime?.Conductor == null)
        {
            return Signal.Start("InitializeExecutionServices").LogMessage("Critical", "InvalidService: runtime is required.");
        }
        return SovereignTrust.Foundation.Classes.Adapters.Condenser.ExecutionCondenser.ConfigureServices(runtime.Conductor, selectedHostRole, bindings);
    }
    public static Signal InitializeRuntime(object definition, string contentRoot, string moduleName, Func<string, Type> types, Func<object, string, string, Signal, object, Signal, Signal> invoke, Func<object, object, Signal> hydrate, Func<object, IDictionary> metadata, Func<EnvironmentRuntime, Signal> bootstrap, Action<object, string, object> writePlanMember = null, Func<object, string, object> readPlanMember = null, Signal parentSignal = null)
        => InitializeRuntime(definition, contentRoot, moduleName, types, invoke, hydrate, metadata, bootstrap, writePlanMember, readPlanMember, parentSignal, null);

    public static Signal InitializeRuntime(object definition, string contentRoot, string moduleName, Func<string, Type> types, Func<object, string, string, Signal, object, Signal, Signal> invoke, Func<object, object, Signal> hydrate, Func<object, IDictionary> metadata, Func<EnvironmentRuntime, Signal> bootstrap, Action<object, string, object> writePlanMember, Func<object, string, object> readPlanMember, Signal parentSignal, Func<string, object, object> serialLifecycle)
        => InitializeRuntime(definition, contentRoot, moduleName, types, invoke, hydrate, metadata, bootstrap, writePlanMember, readPlanMember, parentSignal, serialLifecycle, true);

    public static Signal InitializeRuntime(object definition, string contentRoot, string moduleName, Func<string, Type> types, Func<object, string, string, Signal, object, Signal, Signal> invoke, Func<object, object, Signal> hydrate, Func<object, IDictionary> metadata, Func<EnvironmentRuntime, Signal> bootstrap, Action<object, string, object> writePlanMember, Func<object, string, object> readPlanMember, Signal parentSignal, Func<string, object, object> serialLifecycle, bool registerDefaultContent)
    {
        var operation = Signal.Start("Initialize-STEnvironment", parentSignal);
        try
        {
            if (definition == null || string.IsNullOrWhiteSpace(contentRoot))
            {
                throw new ArgumentException("Environment Config.ContentRootPath is required.");
            }
            var environmentSignal = Signal.Start("Environment", operation);
            environmentSignal.SetJacketResult(definition);
            environmentSignal.CreateGraph();
            var conductor = new Conductor(definition)
            {
                BusinessModuleName = moduleName,
                MetadataConverter = metadata,
                PlanMemberWriter = writePlanMember,
                PlanMemberReader = readPlanMember,
                SerialLifecycle = serialLifecycle
            };
            var bondingSignal = Signal.Start("Start-BondingConduction", environmentSignal);
            conductor.Signal.Jacket = bondingSignal;
            conductor.InitializeMappedAdapters(types, invoke, hydrate);
            var bootstrapSignal = Signal.Start("EmbeddedFabRequest", operation);
            bootstrapSignal.Jacket = conductor.Signal;
            var conductorJacket = Signal.Start("Conductor", environmentSignal);
            conductorJacket.Jacket = conductor.Signal;
            conductorJacket.Pointer = environmentSignal.Pointer;
            var conductionSignal = Signal.Start("Conduction", operation);
            conductionSignal.Jacket = conductorJacket;
            conductionSignal.Control = conductorJacket;
            conductionSignal.Pointer = environmentSignal.Pointer;
            var runtime = new EnvironmentRuntime
            {
                Environment = definition,
                EnvironmentSignal = environmentSignal,
                Conductor = conductor,
                ConductorSignal = conductor.Signal,
                ConductorJacketSignal = conductorJacket,
                ConductionSignal = conductionSignal,
                BootstrapSignal = bootstrapSignal
            };
            if (registerDefaultContent)
            {
                var storage = Paths.NewDictionary();
                storage["VirtualPath"] = "SovereignTrust.Adapters.Storage.EmbeddedFileSystem.Content.Persistent.Read";
                storage["Addresses"] = new[] { contentRoot };
                var registered = conductor.Fab.Register(storage, bootstrapSignal, true, false);
                if (operation.MergeSignalAndVerifyFailure(registered))
                {
                    return operation;
                }
            }
            if (bootstrap != null)
            {
                var initialized = bootstrap(runtime);
                if (initialized == null)
                {
                    throw new InvalidOperationException("Environment bootstrap returned no Signal.");
                }
                if (operation.MergeSignalAndVerifyFailure(initialized))
                {
                    return operation;
                }
            }
            ((SignalGraph.Graph)environmentSignal.Pointer).RegisterResultAsSignal("EnvironmentDetails", definition);
            operation.Result = runtime;
        }
        catch (Exception error)
        {
            operation.LogMessage("Critical", error.InnerException?.Message ?? error.Message, null, error);
        }
        return operation;
    }
    public static string CloneEnvironmentJson(string environmentJson)
    {
        if (string.IsNullOrWhiteSpace(environmentJson))
        {
            throw new ArgumentException("Environment JSON is required.");
        }
        var definition = JsonConvert.DeserializeObject<Dictionary<string, object>>(environmentJson)
            ?? throw new ArgumentException("Environment must be a JSON object.");
        return JsonConvert.SerializeObject(definition);
    }
    public static Signal Initialize(string environmentJson)
    {
        var operation = Signal.Start("Initialize-STEnvironment");
        try
        {
            var clone = CloneEnvironmentJson(environmentJson);
            var root = JObject.Parse(clone);
            var config = root.GetValue("Config", StringComparison.OrdinalIgnoreCase) as JObject;
            if (string.IsNullOrWhiteSpace(config?.GetValue("ContentRootPath", StringComparison.OrdinalIgnoreCase)?.Value<string>()))
            {
                throw new ArgumentException("Environment Config.ContentRootPath is required.");
            }
            var definition = JsonConvert.DeserializeObject<Dictionary<string, object>>(clone);
            var conductor = new Conductor(definition);
            var conductionSignal = Signal.Start("Conduction", operation);
            conductionSignal.Pointer = conductor.Memory;
            conductionSignal.Jacket = conductor.Signal;
            conductionSignal.Control = conductor.Signal;
            operation.Result = new EnvironmentRuntime
            {
                Environment = definition,
                Conductor = conductor,
                ConductionSignal = conductionSignal
            };
        }
        catch (Exception exception)
        {
            operation.LogMessage("Critical", exception.Message, null, exception);
        }
        return operation;
    }
}
