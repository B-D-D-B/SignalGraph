// Compiled only into the private integration-test candidate, never the production project.
#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;
using V = SignalGraph.ValueData;

public static class ExecutionTestBindings
{
    public sealed record RequestRecord(int Sequence, string CaseId, string Marker, string Scope, string Method, int BodyLength, string BodySha256, long EnteredMs, long? ExitedMs);
    public sealed record OwnerRecord(string Stage, Guid OperationId, int ThreadId, Guid RunspaceId, Guid RegistryId);
    sealed class VirtualClock : IExecutionClock
    {
        public long MonotonicMs { get; private set; }
        public DateTimeOffset UtcNow => DateTimeOffset.Parse("2026-11-20T00:00:00Z");
        public void Delay(int milliseconds, CancellationToken cancellation) {
            cancellation.ThrowIfCancellationRequested();
            if(selectedCase=="EX.N05"&&selectedVariant=="Backoff") { lock(gate)faultProof["CancelledAtBackoff"]=true;caseCancellation.Cancel();cancellation.ThrowIfCancellationRequested(); }
            MonotonicMs += milliseconds;
        }
    }
    static readonly object gate = new();
    static readonly List<RequestRecord> requests = new();
    static readonly List<OwnerRecord> owners = new();
    static readonly Dictionary<Guid, string> operationCases = new();
    static readonly Dictionary<Guid, string> operationMarkers = new();
    static readonly Dictionary<string, int> sends = new(StringComparer.Ordinal);
    static readonly Dictionary<string, int> activeScopes = new(StringComparer.Ordinal);
    static readonly Dictionary<string, int> maximumScopes = new(StringComparer.Ordinal);
    static readonly Dictionary<string, bool> caseChecks = new(StringComparer.Ordinal);
    static readonly Dictionary<string, List<string>> caseErrors = new(StringComparer.Ordinal);
    static readonly Dictionary<string, List<ExecutionSummary>> summaries = new(StringComparer.Ordinal);
    static readonly Dictionary<ExecutionHttpRequest, VirtualClock> clocks = new();
    static readonly ConcurrentDictionary<int, Task> handlers = new();
    static readonly ConcurrentBag<string> handlerErrors = new();
    static readonly CancellationTokenSource stop = new();
    static TcpListener? listener;
    static Task? acceptLoop;
    static JObject fixtures = new();
    static string authority = "";
    static int nextHandler, sequence, maximumActive, active;
    static Conductor? runtime;
    static readonly HashSet<Conductor> guardedConductors = new();
    static readonly List<string> dispatches = new();
    static readonly List<string> hydrationSuspensions = new();
    static readonly Dictionary<Conductor,object> telemetryRegistrationProofs = new();
    static int telemetryBoundaryViolations;
    static string? reviewedStorageSecretResource;
    static string selectedCase="", selectedVariant="";
    static readonly CancellationTokenSource caseCancellation=new();
    static readonly TaskCompletionSource<bool> lateTermination=new(TaskCreationOptions.RunContinuationsAsynchronously);
    static readonly TaskCompletionSource<bool> queueRelease=new(TaskCreationOptions.RunContinuationsAsynchronously);
    static readonly Exception originalFailure=new InvalidOperationException("Execution fixture original failure");
    static readonly Exception firstFailure=new InvalidOperationException("Execution fixture first failure");
    static readonly List<object> handlerPayloads=new();
    static readonly HashSet<string> seenHandlerPayloads=new(StringComparer.Ordinal);
    static readonly List<(string Case,Signal Result,Signal Owner)> failedSignals=new();
    static readonly Dictionary<string,object> faultProof=new(StringComparer.Ordinal);
    public static void ConfigureCase(string caseId,string variant)
    {
        selectedCase=caseId;selectedVariant=variant;
        if(caseId=="EX.N06"||caseId=="EX.N09"&&variant is "Fatal" or "IncompleteCleanup")ExecutionHttpSender.TestTransport=async (request,cancellation,send)=> {
            var response=await send().ConfigureAwait(false);
            if(Identity(request).Case==selectedCase)await lateTermination.Task.ConfigureAwait(false);
            return response;
        };
    }
    static readonly Dictionary<string, HashSet<string>> observedKeys = new(StringComparer.Ordinal);
    public static string Authority => authority;
    public static int ListenerPort => listener == null ? 0 : ((IPEndPoint)listener.LocalEndpoint).Port;
    public static Conductor? LastConductor => runtime;
    static void ArmReviewedStorageNamespace(string resource)
    {
        if (!resource.StartsWith("sttest-vault-", StringComparison.Ordinal) || !Guid.TryParse(resource.Substring(13), out var id) || resource != "sttest-vault-" + id.ToString("D"))
            throw new InvalidOperationException("Invalid exact reviewed storage namespace.");
        var telemetry = runtime?.GetRegistration("Satellite.Telemetry");
        if (listener != null || selectedCase.Length != 0 || guardedConductors.Count != 1 || telemetry == null || !telemetry.Definition.Lazy || telemetry.State != AdapterState.Registered || telemetry.Attempts != 0 || telemetry.Instance != null || telemetry.Configuration != null)
            throw new InvalidOperationException("Storage namespace can arm only in the untouched reviewed stock host.");
        if (reviewedStorageSecretResource != null && reviewedStorageSecretResource != resource)
            throw new InvalidOperationException("Reviewed storage namespace cannot be replaced.");
        reviewedStorageSecretResource = resource;
    }
    static void DisarmReviewedStorageNamespace() => reviewedStorageSecretResource = null;
    static string[] Parts(ExecutionHttpRequest request) => request.Uri.AbsolutePath.Trim('/').Split('/');
    static (string Scope, string Case, string Marker) Identity(ExecutionHttpRequest request)
    {
        if (request.Uri.GetLeftPart(UriPartial.Authority) != authority) throw new ArgumentException("InvalidService: fixture authority mismatch.");
        var parts = Parts(request);
        if(parts.Length < 2 || parts[0] is not ("fixture" or "fixture-a" or "fixture-b") || fixtures[parts[1]] == null) throw new ArgumentException("InvalidService: fixture resource/case mismatch.");
        return (parts[0], parts[1], parts.Length > 2 ? parts[2] : "single");
    }
    static string ResolveScope(ExecutionHttpRequest request)
    {
        var id = Identity(request);
        if(id.Case=="EX.N04")
        {
            int count=selectedVariant is "Full" or "Default"?3:2;
            if(id.Marker=="0"&&!SpinWait.SpinUntil(()=>{lock(gate)return operationCases.Values.Count(c=>c==id.Case)>=count;},60000))throw new TimeoutException("Real negative worker materializations barrier");
            if(id.Marker!="0")Wait(()=>{lock(gate)return requests.Any(r=>r.CaseId==id.Case&&r.Marker=="0");},"Active queue owner barrier");
            if(id.Marker=="2")Wait(()=>ServiceAdmissionRegistry.Shared.Snapshot("ExecutionShared").Waiting==1,"Existing real queued ticket barrier");
        }
        if(id.Case is "EX.P03" or "EX.P05" && id.Marker=="0" || id.Case=="EX.P04")
            if(!SpinWait.SpinUntil(()=>{lock(gate)return operationCases.Values.Count(c=>c==id.Case)>=3;},60000))throw new TimeoutException("Three real worker materializations barrier");
        if(id.Case is "EX.P03" or "EX.P05" && id.Marker != "0") Wait(() => { lock(gate) return requests.Any(r => r.CaseId == id.Case && r.Marker == "0"); }, "First worker request barrier");
        if(id.Case == "EX.P05" && id.Marker == "2") Wait(() => ServiceAdmissionRegistry.Shared.Snapshot("ExecutionShared").Waiting >= 1, "FIFO peer1 ticket barrier");
        return id.Scope;
    }
    static void Wait(Func<bool> predicate, string name)
    { if(!SpinWait.SpinUntil(predicate, 30000)) throw new TimeoutException(name); }

    public static string Start(string fixturePath)
    {
        if(listener != null) throw new InvalidOperationException("Fixture listener already started.");
        string json=File.ReadAllText(fixturePath);
        using(var raw=System.Text.Json.JsonDocument.Parse(json)) RawMembers(raw.RootElement);
        fixtures = (JObject)JArray.Parse(json)[0]["Cases"]!;
        listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        authority = "http://127.0.0.1:" + ListenerPort;
        ExecutionCondenser.RegisterTestCapability("ExecutionLoopbackV1", new ExecutionCondenser.RestCapability(ResolveScope, Classify,
            request => {
                var id = Identity(request);
                if(id.Case != "EX.P06" && id.Case != "EX.N10" && !(id.Case=="EX.N05"&&selectedVariant=="Backoff")) return new SystemExecutionClock();
                lock(gate) { if(!clocks.TryGetValue(request,out var clock)) clocks.Add(request,clock=new VirtualClock()); return clock; }
            }, _ => 0));
        ExecutionCondenser.TestObserver = (stage, operation, thread, runspace) => { lock(gate) owners.Add(new OwnerRecord(stage,operation,thread,runspace,ServiceAdmissionRegistry.Shared.InstanceId)); };
        ExecutionCondenser.TestPreparedObserver = (operation, request) => { var id=Identity(request);lock(gate) { operationCases[operation]=id.Case;operationMarkers[operation]=id.Marker; } };
        ExecutionCondenser.TestRuntimeObserver = GuardRuntime;
        ExecutionCondenser.TestStepObserver = ObserveStep;
        acceptLoop = Accept();
        return authority;
    }
    static void GuardRuntime(Conductor conductor)
    {
        runtime = conductor;
        if(selectedCase=="EX.N05"||selectedCase=="EX.N04"&&selectedVariant=="QueuedCancellation"||selectedCase=="EX.N09"&&selectedVariant=="Cancellation")
        {
            conductor.ExecutionCancellation=caseCancellation.Token;
            if(selectedVariant=="BeforeAdmission")conductor.ExecutionCallerTimeoutMs=0;
        }
        lock(gate)
        {
            if(conductor.SerialLifecycle == null || !guardedConductors.Add(conductor)) return;
            var previous=conductor.SerialLifecycle;
            conductor.SerialLifecycle=(action,request)=> {
                if(action=="HydrationSuspend")
                {
                    string stepName=V.String(Paths.Read(request,"Plan"),"Name");
                    lock(gate)if(hydrationSuspensions.Count<512)hydrationSuspensions.Add(stepName.Length<=256?stepName:stepName.Substring(0,256));
                }
                if(action=="StepBegin")
                {
                    var telemetry=conductor.GetRegistration("Satellite.Telemetry");
                    if(telemetry!=null)
                    {
                        bool untouched=telemetry.Definition.Lazy&&telemetry.State==AdapterState.Registered&&telemetry.Attempts==0&&telemetry.Instance==null&&telemetry.Configuration==null;
                        lock(gate)telemetryRegistrationProofs[conductor]=new{Lazy=telemetry.Definition.Lazy,State=telemetry.State.ToString(),telemetry.Attempts,InstanceAbsent=telemetry.Instance==null,ConfigurationAbsent=telemetry.Configuration==null,BeforeBusinessDispatch=true};
                        if(!untouched)throw new InvalidOperationException("NoTelemetryBoundary: telemetry must remain registered, lazy and unconstructed before business dispatch.");
                    }
                    var plan=Paths.Read(request,"Plan");
                    string adapter=Convert.ToString(Paths.Read(plan,"Adapter"))??"";
                    string activity=Convert.ToString(Paths.Read(plan,"Activity"))??"";
                    string name=Convert.ToString(Paths.Read(plan,"Name"))??"";
                    string resource=Convert.ToString(Paths.Read(plan,"Resource"))??"";
                    string path=Convert.ToString(Paths.Read(plan,"Path"))??"";
                    bool reviewedSecret = adapter == "Storage.Secrets" && reviewedStorageSecretResource != null && resource == reviewedStorageSecretResource && new[]{"Read","Write","Exists","Delete"}.Contains(activity, StringComparer.Ordinal);
                    bool forbidden=adapter.StartsWith("Satellite.",StringComparison.OrdinalIgnoreCase)
                        || adapter.Equals("Storage.Secrets",StringComparison.OrdinalIgnoreCase) && !reviewedSecret
                        || name is "GetTelemetryKey" or "EmitEntries" or "EmitSignal"
                        || new[]{"_GetTelemetryKey","_EmitEntries","_EmitSignal"}.Any(suffix=>name.EndsWith(suffix,StringComparison.Ordinal))
                        || path.Contains(".EmitEntries",StringComparison.Ordinal)||path.Contains(".EmitSignal",StringComparison.Ordinal)
                        || resource.Contains("telemetry-bodies",StringComparison.OrdinalIgnoreCase);
                    lock(gate) { dispatches.Add(adapter+"/"+activity+"/"+name+"/"+resource);if(forbidden)telemetryBoundaryViolations++; }
                    if(forbidden) throw new InvalidOperationException("NoTelemetryBoundary: rejected before adapter dispatch.");
                }
                return previous(action,request);
            };
        }
    }
    static void RawMembers(System.Text.Json.JsonElement element)
    {
        if(element.ValueKind==System.Text.Json.JsonValueKind.Object)
        {
            var names=new HashSet<string>(StringComparer.Ordinal);
            foreach(var property in element.EnumerateObject()){if(!names.Add(property.Name))throw new ArgumentException("DuplicateRawMember:"+property.Name);RawMembers(property.Value);}
        }
        else if(element.ValueKind==System.Text.Json.JsonValueKind.Array)foreach(var child in element.EnumerateArray())RawMembers(child);
    }
    public static object InspectSummary(object value)
    {
        var summary=(ExecutionSummary)value;
        return new{CriticalDiagnostics=summary.Diagnostics.Count(d=>d.HadFailureSignal),DiagnosticCount=summary.Diagnostics.Count,OriginalExceptions=summary.Diagnostics.Count(d=>d.Error!=null)};
    }
    static ExecutionAttemptOutcome Classify(ExecutionHttpRequest request, ExecutionHttpResponse response)
    {
        var id=Identity(request);
        if(id.Case=="EX.N07")
        {
            var same=ServiceAdmissionRegistry.Shared.Acquire("ExecutionShared",0,CancellationToken.None);
            var different=ServiceAdmissionRegistry.Shared.Acquire("ExecutionB",0,CancellationToken.None);
            var operation=new Dictionary<string,object>{{"Adapter","Condenser.Rest"},{"Activity","Get"},{"Config",new Dictionary<string,object>{{"Uri",authority+"/fixture/EX.N07/forbidden-nested"},{"Method","Get"},{"SkipBearerToken",true}}}};
            var item=Signal.Start("NestedProbe");
            var nested=new ExecutionCondenser(runtime!).ExecutePrepared(operation,new Dictionary<string,object>(),runtime!.Signal,item);
            lock(gate){faultProof["NestedSameReason"]=same.Reason??"";faultProof["NestedDifferentReason"]=different.Reason??"";faultProof["NestedExecutionReason"]=((ExecutionSummary)nested.GetProperty("ExecutionSummary")).Reason;}
            same.Lease?.Dispose();different.Lease?.Dispose();
        }
        JObject? body = null;
        try { body=JToken.Parse(Encoding.UTF8.GetString(response.Body)) as JObject; } catch(Newtonsoft.Json.JsonReaderException) { }
        DateTimeOffset utcNow;lock(gate) utcNow=clocks.TryGetValue(request,out var clock)?clock.UtcNow:DateTimeOffset.UtcNow;
        TimeSpan? retry=null;string? diagnostic=null;
        if(response.Headers.TryGetValue("Retry-After",out var header)) retry=ExecutionHttpSender.ParseRetryAfter(header,utcNow,out diagnostic);
        if(response.Status == 409 && body?["Code"]?.Value<string>() == "FixtureBusy" && body?["Accepted"]?.Type == JTokenType.Boolean && body["Accepted"]!.Value<bool>() == false)
            return new ExecutionAttemptOutcome(ExecutionDisposition.TransientFailure,ExecutionAcceptance.NotAccepted,ExecutionReplay.NotAcceptedOnly,providerCode:"FixtureBusy",status:409,retryAfter:retry,retryAfterDiagnostic:diagnostic,error:id.Case=="EX.N11"?firstFailure:null);
        if(response.Status == 202 && body?["JobHandle"]?.Type == JTokenType.String)
            return new ExecutionAttemptOutcome(ExecutionDisposition.Accepted,ExecutionAcceptance.Accepted,result:new Dictionary<string,object>{{"JobHandle",body["JobHandle"]!.Value<string>()!}},status:202);
        return new ExecutionAttemptOutcome(response.Status is >=200 and <=299?ExecutionDisposition.Succeeded:ExecutionDisposition.TerminalFailure,result:response.Status is >=200 and <=299||id.Case=="EX.N11"?response:null,status:response.Status,error:id.Case=="EX.N11"?originalFailure:null);
    }
    static async Task Accept()
    {
        while(!stop.IsCancellationRequested)
        {
            TcpClient socket;
            try { socket=await listener!.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false); } catch(OperationCanceledException) { break; } catch(SocketException) when(stop.IsCancellationRequested) { break; }
            int id=Interlocked.Increment(ref nextHandler);
            var task=Handle(socket);handlers[id]=task;
            _=task.ContinueWith(completed=>{if(completed.IsFaulted)handlerErrors.Add(completed.Exception!.GetBaseException().Message);handlers.TryRemove(id,out var ignored);},CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
    }
    static async Task Handle(TcpClient socket)
    {
        RequestRecord? record=null;
        using(socket)
        try
        {
            using var stream=socket.GetStream();using var reader=new StreamReader(stream,Encoding.UTF8,false,1024,true);
            string first=await reader.ReadLineAsync(stop.Token).ConfigureAwait(false)??throw new EndOfStreamException();
            var tokens=first.Split(' ');string method=tokens[0];string path=tokens[1];var parts=path.Split('?')[0].Trim('/').Split('/');
            string scope=parts[0],caseId=parts[1],marker=parts.Length>2?parts[2]:"single";
            int length=0;string? line;
            while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync(stop.Token).ConfigureAwait(false)))if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Split(':')[1]);
            var body=new char[length];int read=0;while(read<length){int count=await reader.ReadAsync(body.AsMemory(read),stop.Token).ConfigureAwait(false);if(count==0)throw new EndOfStreamException();read+=count;}
            int ordinal;
            lock(gate)
            {
                ordinal=sends.TryGetValue(caseId+"/"+marker,out var count)?count+1:1;sends[caseId+"/"+marker]=ordinal;
                record=new RequestRecord(++sequence,caseId,marker,scope,method,length,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))),Environment.TickCount64,null);requests.Add(record);
                active++;maximumActive=Math.Max(maximumActive,active);activeScopes[scope]=activeScopes.GetValueOrDefault(scope)+1;maximumScopes[scope]=Math.Max(maximumScopes.GetValueOrDefault(scope),activeScopes[scope]);
            }
            if(caseId=="EX.N03")
            {
                lock(gate)faultProof["UnknownSubmissionBodyReceived"]=length>0;
                if(selectedVariant=="ConnectionLoss"){lock(gate)faultProof["ConnectionClosedAfterBody"]=true;return;}
            }
            if(caseId is "EX.P03" or "EX.P05" && marker=="0" && ordinal==1)
            {
                var deadline=Environment.TickCount64+30000;
                while(ServiceAdmissionRegistry.Shared.Snapshot("ExecutionShared").Waiting<2){if(Environment.TickCount64>=deadline)throw new TimeoutException("Real two-worker queue barrier");await Task.Delay(5,stop.Token).ConfigureAwait(false);}
                lock(gate)faultProof[caseId+".WaitingWhileFirstHeld"]=ServiceAdmissionRegistry.Shared.Snapshot("ExecutionShared").Waiting;
            }
            if(caseId=="EX.P04")
            {
                var deadline=Environment.TickCount64+30000;
                while(true){lock(gate)if(requests.Count(r=>r.CaseId==caseId)>=2)break;if(Environment.TickCount64>=deadline)throw new TimeoutException("Independent service overlap barrier");await Task.Delay(5,stop.Token).ConfigureAwait(false);}
            }
            int status=200;string payload="{\"Value\":\"single\"}";string extra="";
            var input=fixtures[caseId]!["Inputs"]!;
            if(caseId=="EX.N04"&&marker=="0")
            {
                if(selectedVariant=="QueuedCancellation")
                {
                    var deadline=Environment.TickCount64+30000;
                    while(ServiceAdmissionRegistry.Shared.Snapshot("ExecutionShared").Waiting<1){if(Environment.TickCount64>=deadline)throw new TimeoutException("Actual queued cancellation ticket barrier");await Task.Delay(5,stop.Token).ConfigureAwait(false);}
                    lock(gate)faultProof["CallerCancellationWhileQueued"]=true;caseCancellation.Cancel();
                }
                else await queueRelease.Task.WaitAsync(TimeSpan.FromSeconds(30),stop.Token).ConfigureAwait(false);
            }
            if(caseId=="EX.N05"&&selectedVariant is not ("BeforeAdmission" or "Backoff")){lock(gate)faultProof["CallerCancellationAfterBody"]=length>0;caseCancellation.Cancel();}
            if(caseId=="EX.N09"&&selectedVariant=="Cancellation")caseCancellation.Cancel();
            if(caseId=="EX.P07") payload=input["Shapes"]!.First(x=>x["Id"]!.Value<string>()==marker)["ResponseJson"]?.Value<string>()??"";
            else if(caseId is "EX.P02" or "EX.P03" or "EX.P05" or "EX.P06" or "EX.N10" || caseId=="EX.P09"&&marker=="busy" || caseId=="EX.N13"&&marker=="failed")
            {
                if(ordinal==1 && (caseId is not ("EX.P03" or "EX.P05") || marker=="0") || caseId=="EX.N13"&&marker=="failed") {status=409;payload="{\"Code\":\"FixtureBusy\",\"Accepted\":false}";}
                if(caseId=="EX.P06"&&ordinal==1)extra="Retry-After: "+(marker=="date"?"Fri, 20 Nov 2026 00:00:01 GMT":"2")+"\r\n";
                if(caseId=="EX.N10")extra="Retry-After: 2\r\n";
            }
            else if(caseId=="EX.P08"){status=202;payload="{\"JobHandle\":\"fixture-job-001\"}";}
            else if(caseId=="EX.P09"&&marker.Contains("auth")){status=401;payload="unauthorized";}
            else if(caseId=="EX.N02"){status=409;payload=marker=="spoofed"?"{\"Retryable\":true}":"busy";}
            else if(caseId=="EX.N05"&&selectedVariant=="Backoff"){status=409;payload="{\"Code\":\"FixtureBusy\",\"Accepted\":false}";}
            else if(caseId is "EX.N03" or "EX.N05") {await Task.Delay(Timeout.Infinite,stop.Token).ConfigureAwait(false);}
            else if(caseId=="EX.N11"&&ordinal==1){status=409;payload="{\"Code\":\"FixtureBusy\",\"Accepted\":false}";}
            else if(caseId=="EX.N12"){status=401;payload="unauthorized";}
            else if(caseId.StartsWith("EX.N",StringComparison.Ordinal)&&caseId is not ("EX.N13" or "EX.N04")){status=500;payload=caseId=="EX.N11"?"failure-body-sentinel-must-not-enter-diagnostics":"failed";}
            if(caseId=="EX.P07"&&marker=="no-result")status=204;
            if(input["ResponseSequence"] is JArray responses)
            {
                var response=responses[Math.Min(ordinal-1,responses.Count-1)];
                status=response["Status"]!.Value<int>();payload=response["JsonBody"]?.ToString(Newtonsoft.Json.Formatting.None)??"";
            }
            if(caseId=="EX.P03")
            {
                var response=marker=="0"?input["FirstWorkerResponseSequence"]![Math.Min(ordinal-1,1)]:input["OtherWorkerResponses"]![int.Parse(marker)-1];
                status=response!["Status"]!.Value<int>();payload=response["JsonBody"]!.ToString(Newtonsoft.Json.Formatting.None);
            }
            byte[] payloadBytes=Encoding.UTF8.GetBytes(payload);
            string header=$"HTTP/1.1 {status} Fixture\r\nContent-Type: application/json\r\nContent-Length: {payloadBytes.Length}\r\nConnection: close\r\n{extra}\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header),stop.Token).ConfigureAwait(false);
            if(method!="HEAD")await stream.WriteAsync(payloadBytes,stop.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(stop.IsCancellationRequested) { }
        finally
        {
            if(record!=null)lock(gate){int index=requests.FindIndex(r=>r.Sequence==record.Sequence);requests[index]=record with{ExitedMs=Environment.TickCount64};active--;activeScopes[record.Scope]--;}
        }
    }
    static void ObserveStep(Signal item,object step,Signal? result,Signal owner)
    {
        string name=V.String(step,"Name");
        if(name.Contains("ExecutionHandlerPayload",StringComparison.Ordinal))
        {
            var graph=(Graph)item.Pointer;
            foreach(string key in graph.Grid.Keys.Cast<string>().Where(k=>k.StartsWith("ExecutionFailurePayload_",StringComparison.Ordinal)).ToArray())
            {
                lock(gate)if(!seenHandlerPayloads.Add(key))continue;
                var payload=graph.Grid[key].GetResult();var payloadSummary=Paths.Read(payload,"ExecutionSummary") as ExecutionSummary;
                lock(gate)handlerPayloads.Add(new{FailureId=V.String(payload,"FailureId"),SummaryPresent=payloadSummary!=null,AttemptsStarted=payloadSummary?.AttemptsStarted,Reason=payloadSummary?.Reason,OperationId=payloadSummary?.OperationId});
            }
        }
        int marker=name.LastIndexOf("ExecutionCase.",StringComparison.Ordinal);
        string? namedCase=marker<0?null:fixtures.Properties().FirstOrDefault(p=>p.Value["Name"]?.Value<string>()==name.Substring(marker+"ExecutionCase.".Length))?.Name;
        if(result?.GetProperty("ExecutionSummary") is ExecutionSummary summary)
        {
            string? caseId;lock(gate)operationCases.TryGetValue(summary.OperationId,out caseId);
            if(caseId==null&&namedCase!=null){caseId=namedCase;lock(gate){operationCases[summary.OperationId]=caseId;operationMarkers[summary.OperationId]="no-dispatch";}}
            if(caseId!=null)lock(gate){if(!summaries.TryGetValue(caseId,out var list))summaries.Add(caseId,list=new());if(!list.Any(s=>s.OperationId==summary.OperationId))list.Add(summary);}
            if(caseId=="EX.N04"&&summary.Reason is "QueueFull" or "QueueTimeout")queueRelease.TrySetResult(true);
            if((caseId=="EX.N06"||caseId=="EX.N09")&&!summary.CleanupComplete)
            {
                var snapshot=ServiceAdmissionRegistry.Shared.Snapshot("ExecutionShared");
                var peer=ServiceAdmissionRegistry.Shared.Acquire("ExecutionShared",0,CancellationToken.None);
                lock(gate){faultProof["RetainedActiveBeforeTermination"]=snapshot.Active;faultProof["UncertainBeforeTermination"]=snapshot.Uncertain;faultProof["PeerAdmissionReason"]=peer.Reason??"";}
                peer.Lease?.Dispose();
            }
        }
        if(result?.Failure()==true&&namedCase!=null)lock(gate)failedSignals.Add((namedCase,result,owner));
        if(namedCase=="EX.N09"&&result?.Failure()==true)
        {
            if(selectedVariant=="ActiveHandler")Paths.WriteMember(item.GetProperty("FailureExecution"),"HandlerActive",true);
            if(selectedVariant=="HandlerAlreadyAttempted")
            {
                runtime!.Lifecycle("Failure",V.Dictionary("Op",owner,"Plan",step,"Item",item,"Conduction",runtime.Signal));
                Paths.WriteMember(owner.GetProperty("IterationFailureContext"),"HandlerAttempted",true);
            }
        }
        if(marker<0)return;
        string caseName=name.Substring(marker+"ExecutionCase.".Length);
        var caseNode=fixtures.Properties().FirstOrDefault(p=>p.Value["Name"]?.Value<string>()==caseName);
        if(caseNode==null)return;
        bool passed;string[] errors;
        lock(gate){errors=CheckCase(caseNode.Name,item,result,owner).ToArray();passed=errors.Length==0;caseChecks[caseNode.Name]=passed;caseErrors[caseNode.Name]=errors.ToList();}
        ((Graph)item.Pointer).RegisterResultAsSignal("ExecutionCheck_"+caseName,passed);
    }
    static IEnumerable<string> CheckCase(string caseId,Signal item,Signal? result,Signal owner)
    {
        var calls=requests.Where(r=>r.CaseId==caseId).ToArray();
        var values=summaries.GetValueOrDefault(caseId)??new();
        if(calls.Length==0)yield return "Missing actual transport marker";
        if(result==null||result.Failure()||owner.Failure())yield return "Actual successful case step failed";
        if(values.Count==0 && caseId is not ("EX.P03" or "EX.P04" or "EX.P05"))yield return "Missing actual execution summary";
        if(caseId is "EX.P01" or "EX.P02")
        {
            string expected=fixtures[caseId]!["Expected"]!["Result"]!["Value"]!.Value<string>()!;
            if(result?.HasResult()!=true||V.String(result.Result,"Value")!=expected)yield return "Actual result differs from immutable expected value";
            if(caseId=="EX.P01"&&calls.Length!=2)yield return "No-policy companion or single attempt marker missing";
        }
        foreach(var value in values)
        {
            if(!value.CleanupComplete)yield return "Cleanup incomplete";
            var stages=owners.Where(o=>o.OperationId==value.OperationId).ToArray();
            if(stages.Select(o=>o.ThreadId).Distinct().Count()!=1||stages.Select(o=>o.RunspaceId).Distinct().Count()!=1||stages.Any(o=>o.RunspaceId==Guid.Empty))yield return "Owner thread/runspace mismatch";
            if(stages.Count(o=>o.Stage=="RestPreparation")!=1||stages.Count(o=>o.Stage=="Materialization")!=1)yield return "Preparation/materialization not exactly once";
        }
        if(caseId=="EX.P02"&&(calls.Length!=2||values.LastOrDefault()?.RetryCount!=1||!values.Last().Diagnostics.Any(d=>d.HadFailureSignal)))yield return "Retry/isolated Critical diagnostic missing";
        if(caseId is "EX.P03" or "EX.P05")
        {
            if(calls.Length!=4||maximumScopes.GetValueOrDefault("fixture")!=1)yield return "Shared service send count/capacity mismatch";
            var caseOwners=owners.Where(o=>operationCases.GetValueOrDefault(o.OperationId)==caseId&&o.Stage=="AdapterEntry").ToArray();
            if(caseOwners.Select(o=>o.RunspaceId).Distinct().Count()!=3||caseOwners.Select(o=>o.RegistryId).Distinct().Count()!=1)yield return "Real three-runspace shared registry proof missing";
            if(caseId=="EX.P05"&&!calls.Select(r=>r.Marker).SequenceEqual(new[]{"0","1","2","0"}))yield return "FIFO retry tail order mismatch";
        }
        if(caseId=="EX.P04"&&(calls.Length!=3||maximumActive<2||maximumScopes.GetValueOrDefault("fixture-a")>1||maximumScopes.GetValueOrDefault("fixture-b")>1))yield return "Independent service overlap/capacity missing";
        if(caseId=="EX.P08"&&(calls.Length!=1||values.LastOrDefault()?.FinalDisposition!="Accepted"))yield return "Accepted submission replayed or handle missing";
        if(caseId=="EX.P06")
        {
            if(calls.Length!=4||values.Count!=2)yield return "Date/duration actual sends or summaries missing";
            foreach(var value in values){string marker=operationMarkers.GetValueOrDefault(value.OperationId,"missing");long bound=marker=="date"?1000:2000;if(value.DelayMs<bound||value.AttemptsStarted!=2)yield return "Actual monotonic delay violates Retry-After lower bound";}
        }
        if(caseId=="EX.P07")
        {
            foreach(var shape in fixtures[caseId]!["Inputs"]!["Shapes"]!)
            {
                string id=shape["Id"]!.Value<string>()!;string key="ExecutionShape_"+id;
                if(!((Graph)item.Pointer).Grid.Contains(key)){yield return "Missing actual Key for "+id;continue;}
                var signal=((Graph)item.Pointer).Grid[key];bool present=shape["ResultPresent"]!.Value<bool>();
                if(signal.HasResult()!=present){yield return "Result presence changed for "+id;continue;}
                if(!present)continue;
                object actual=signal.Result;
                if(id=="false"&&(actual is not bool b||b))yield return "False Boolean shape changed";
                if(id=="zero"&&(actual is not long number||number!=0))yield return "Numeric zero shape changed";
                if(id=="empty-string"&&(actual is not string text||text.Length!=0))yield return "Empty string shape changed";
                if(id=="empty-array"&&(actual is not Array array||array.Length!=0))yield return "Empty array shape changed";
                if(id=="array"&&(actual is not Array items||items.Length!=2))yield return "Multiple array shape changed";
            }
            if(calls.Length!=7||values.Count!=7)yield return "Seven actual shape operations required";
        }
    }
    public static object Report()
    {
        lock(gate)return new {Requests=requests.ToArray(),Owners=owners.ToArray(),Operations=operationCases.Select(p=>new{OperationId=p.Key,CaseId=p.Value,Marker=operationMarkers[p.Key]}).ToArray(),Checks=new Dictionary<string,bool>(caseChecks),Errors=caseErrors.ToDictionary(p=>p.Key,p=>p.Value.ToArray()),Summaries=summaries.ToDictionary(p=>p.Key,p=>p.Value.ToArray()),DiagnosticProofs=DiagnosticProof(),RegistryStates=RegistryStates(),HandlerPayloads=handlerPayloads.ToArray(),HandlerEntries=dispatches.Count(d=>d.Contains("ExecutionHandlerMarker/",StringComparison.Ordinal)),FailedBoundaries=failedSignals.Select(p=>new{CaseId=p.Case,ResultPresent=p.Result.HasResult(),OwnerResultPresent=p.Owner.HasResult(),SummaryPresent=p.Result.GetProperty("ExecutionSummary") is ExecutionSummary,OriginalExceptionAtPublic=p.Result.Entries.Cast<object>().Any(e=>ReferenceEquals(Paths.Read(e,"Exception"),originalFailure)),OriginalExceptionAtOwner=p.Owner.Entries.Cast<object>().Any(e=>ReferenceEquals(Paths.Read(e,"Exception"),originalFailure)),OriginalExceptionAtContext=ReferenceEquals(Paths.Read(p.Owner.GetProperty("IterationFailureContext"),"Exception"),originalFailure),RawOriginalExceptionPreserved=OriginalExceptionPreserved(p.Result,p.Owner),RedactedFailureContextPreserved=RedactedFailureContextPreserved(p.Result,p.Owner)}).ToArray(),FaultProof=new Dictionary<string,object>(faultProof),MaximumActive=maximumActive,MaximumScopes=new Dictionary<string,int>(maximumScopes),Active=active,LiveHandlers=handlers.Count,AcceptLoopTerminal=acceptLoop?.IsCompleted??true,RegistryId=ServiceAdmissionRegistry.Shared.InstanceId,Dispatches=dispatches.ToArray(),HydrationSuspensions=hydrationSuspensions.ToArray(),TelemetryRegistrationProofs=telemetryRegistrationProofs.Values.ToArray(),GuardedConductorCount=guardedConductors.Count,TelemetryBoundaryViolations=telemetryBoundaryViolations,HandlerErrors=handlerErrors.ToArray()};
    }
    static object[] DiagnosticProof() => summaries.SelectMany(pair=>pair.Value.Select(summary=>(object)new {
        CaseId=pair.Key,summary.OperationId,
        FailedPayloadCount=summary.Diagnostics.Count(d=>d.Disposition is not (ExecutionDisposition.Succeeded or ExecutionDisposition.Accepted)&&(d.Result!=null||d.FinalSignal!=null)),
        FirstExceptionReferencePreserved=summary.Diagnostics.Count>0&&ReferenceEquals(summary.Diagnostics[0].Error,firstFailure),
        FinalExceptionReferencePreserved=summary.Diagnostics.Count>0&&ReferenceEquals(summary.Diagnostics[^1].Error,originalFailure)
    })).ToArray();
    static bool OriginalExceptionPreserved(Signal result,Signal owner)
    {
        object? original=result.Entries.Cast<object>().Select(entry=>Paths.Read(entry,"Exception")).FirstOrDefault(error=>error is Exception);
        return original!=null&&owner.Entries.Cast<object>().Any(entry=>ReferenceEquals(Paths.Read(entry,"Exception"),original))
            &&ReferenceEquals(Paths.Read(owner.GetProperty("IterationFailureContext"),"Exception"),original);
    }
    static bool RedactedFailureContextPreserved(Signal result,Signal owner)
    {
        var entry=result.Entries.Cast<object>().FirstOrDefault(e=>V.String(e,"Level")=="Critical");
        string message=V.String(entry,"Message");
        var context=owner.GetProperty("IterationFailureContext");
        return message=="REST bearer token refresh failed."&&Paths.Read(entry,"Exception")==null
            &&owner.Entries.Cast<object>().Any(e=>V.String(e,"Level")=="Critical"&&V.String(e,"Message")==message&&Paths.Read(e,"Exception")==null)
            &&context!=null&&Paths.Read(context,"Exception")==null&&V.String(context,"CriticalMessage")==message;
    }
    static object[] RegistryStates()
    {
        var values=new List<object>();
        foreach(string service in new[]{"ExecutionShared","ExecutionA","ExecutionAliasA","ExecutionB"})
            try {var value=ServiceAdmissionRegistry.Shared.Snapshot(service);values.Add(new{Service=service,value.Active,value.Waiting,value.Uncertain});}catch(KeyNotFoundException) { }
        return values.ToArray();
    }
    public static void Stop()
    {
        if(selectedCase=="EX.N06"||selectedCase=="EX.N09"&&selectedVariant is "Fatal" or "IncompleteCleanup")
        {
            lateTermination.TrySetResult(true);
            Wait(()=>ServiceAdmissionRegistry.Shared.Snapshot("ExecutionShared").Active==0,"Actual late transport/lease termination");
            var snapshot=ServiceAdmissionRegistry.Shared.Snapshot("ExecutionShared");
            lock(gate){faultProof["ActiveAfterActualTermination"]=snapshot.Active;faultProof["UncertainAfterActualTermination"]=snapshot.Uncertain;faultProof["WaitingAfterActualTermination"]=snapshot.Waiting;}
        }
        stop.Cancel();listener?.Stop();
        try{acceptLoop?.Wait(3000);}catch(AggregateException){ }
        var pending=handlers.Values.ToArray();try{Task.WaitAll(pending,3000);}catch(AggregateException){ }
        if(acceptLoop is{IsCompleted:false}||pending.Any(t=>!t.IsCompleted))throw new InvalidOperationException("Fixture cleanup uncertain.");
    }
}
