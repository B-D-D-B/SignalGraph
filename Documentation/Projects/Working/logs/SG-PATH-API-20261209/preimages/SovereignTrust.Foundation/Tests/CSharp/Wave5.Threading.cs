using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Adapters;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Utilities.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Foundation.Utilities.Graph;
using SovereignTrust.Foundation.Utilities.Threading;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
using SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;
using V = SignalGraph.ValueData;

public static class Wave5ThreadingSuite
{
    sealed class Host
    {
        public bool Ready,FailWorker,NoEnvelope,DisposeThrows,StopFails,PoolCloseThrows,EndThrows,StopJobThrows,InlineThrows;
        public bool PrepareResourceFailure,InlineResourceFailure,OpenResourceFailure;
        public PhaseTask LastTask;
        public string StreamError;
        public int Opens,Disposals,Stops,Closes,PoolCloses,Prepares,Inlines,SelectionResolutions,SelectionMismatches;
        public object CurrentSelection;
        public bool PoolOpenFailure,ReadyOpenFailure,ReadyFailedBeforeSignal,ReadyEndFailure,ReadyDisposeFailure,ReadyNeverCompletes;
        public int ReadyOpens,ReadyDisposals,ReadyEnds;
        public object LastPool;
        public PhaseTask LastHolder;
        public List<PhaseWorkerPool.ReadinessGate> ReadyGates=new();
        public Func<PhaseTask,object> BuildEnvelope;
        public object Envelope(PhaseTask t){if(BuildEnvelope!=null)return BuildEnvelope(t);var init=Signal.Start("Initialize");init.SetResult("runtime");var worker=Signal.Start("Worker");worker.SetResult(Paths.Read(t.Payload,"WorkItem.Value",false));if(FailWorker)worker.LogMessage("Critical","keep-first-critical");return V.Dictionary("Index",Paths.Read(t.Payload,"WorkItem.Index",0),"TaskId",t.TaskId,"InitializationSignal",SignalSnapshotCodec.ToSignalRecord(init,false),"InitializationFailed",false,"WorkerSignal",SignalSnapshotCodec.ToSignalRecord(worker,true),"WorkerFailed",FailWorker,"Failed",FailWorker,"Error",null);}
        public object Invoke(string action,object value){var t=value as PhaseTask;
            switch(action){
                case "Prepare":Prepares++;LastTask=t;if(ReadyGates.Any(g=>!g.Release.IsSet))throw new InvalidOperationException("Business before readiness release.");t.PrepareFailureContext(null,Array.Empty<object>());if(PrepareResourceFailure){t.PowerShell=new object();t.Handle=new object();throw new InvalidOperationException("prepare-resource-effect");}if(Paths.Read(t.Payload,"Pool")!=null&&(!Equals(Paths.Read(t.Payload,"PoolSelectionResolved"),true)||!ReferenceEquals(Paths.Read(t.Payload,"PoolSelection"),CurrentSelection)))SelectionMismatches++;return null;
                case "Open":Opens++;t.PowerShell=new object();t.Runspace=new object();t.Handle=new object();if(OpenResourceFailure)throw new InvalidOperationException("open-resource-effect");return null;
                case "Inline":Inlines++;if(InlineResourceFailure){t.PowerShell=new object();t.Handle=new object();throw new InvalidOperationException("inline-resource-effect");}if(InlineThrows)throw new InvalidOperationException("inline-effect");return Envelope(t);
                case "Completed":return t.TaskName=="PoolReadiness"?!ReadyNeverCompletes&&((PhaseWorkerPool.ReadinessGate)Paths.Read(t.Payload,"Readiness")).Release.IsSet:Ready;
                case "End":if(EndThrows)throw new InvalidOperationException("end-effect");return V.Dictionary("Envelope",NoEnvelope?null:Envelope(t),"Error",StreamError);
                case "Dispose":if(t.TaskName=="PoolReadiness"){ReadyDisposals++;if(ReadyDisposeFailure)throw new InvalidOperationException("ready-dispose-effect");return null;}Disposals++;if(DisposeThrows)throw new InvalidOperationException("dispose-effect");return null;
                case "BeginStop":Stops++;t.StopHandle=new object();return null;
                case "WaitStop":return !StopFails;
                case "InvocationState":return "Stopped";
                case "CloseAsync":Closes++;return null;
                case "RunspaceState":return "Closed";
                case "DisposeClosed":Disposals++;return null;
                case "PoolOpen":SelectionResolutions++;CurrentSelection=new object();Paths.Write(value,"Selection",CurrentSelection);Paths.Write(value,"SelectionResolved",true);LastPool=new object();Paths.Write(value,"AllocatedPool",LastPool);if(PoolOpenFailure)throw new InvalidOperationException("partial-pool-open-effect");return LastPool;
                case "ReadyOpen":ReadyOpens++;LastHolder=t;t.PowerShell=new object();t.Runspace=Paths.Read(t.Payload,"Pool");t.Handle=new object();var gate=(PhaseWorkerPool.ReadinessGate)Paths.Read(t.Payload,"Readiness");if(!ReadyGates.Contains(gate))ReadyGates.Add(gate);if(ReadyOpenFailure)throw new InvalidOperationException("partial-ready-open-effect");if(ReadyFailedBeforeSignal)gate.Fail(t.TaskId,"before-signal-effect");else gate.Arrive(t.TaskId,Guid.NewGuid(),V.Dictionary("SelectionVerified",true));return null;
                case "ReadyError":return "ready-early-end-effect";
                case "ReadyEnd":ReadyEnds++;if(ReadyEndFailure)throw new InvalidOperationException("ready-end-effect");return null;
                case "ReadyWaitStop":return !StopFails;
                case "PoolClose":PoolCloses++;if(PoolCloseThrows)throw new InvalidOperationException("pool-close-effect");return null;
                case "StopJob":Stops++;if(StopJobThrows)throw new InvalidOperationException("stop-job-effect");return null;
                default:throw new Exception(action);
            }
        }
        public PhaseTaskRegistry Registry()=>new(){Host=Invoke};
    }
    static object Payload(int index=0,object value=null)=>V.Dictionary("WorkItem",V.Dictionary("Index",index,"Value",value),"Environment",V.Dictionary(),"Context",V.Dictionary());
    static string Id(Signal start)=>V.String(start.Result,"TaskId");
    static ExecutionSummary Summary(string final)=> (ExecutionSummary)typeof(ExecutionSummary).GetConstructors(BindingFlags.NonPublic|BindingFlags.Instance).Single().Invoke(new object[]{Guid.NewGuid(),final,"typed-probe",1,0L,0L,0L,null,final!="Fatal",new List<ExecutionAttemptSummary>(),null});
    static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
    static Signal Item(){var item=Signal.Start("Async.Item");item.CreateGraph();return item;}
    sealed class Leaf:IAdapterInvoker
    {
        public int Calls; public Signal LastItem;
        public Signal Invoke(string slot,string activity,Signal conduction,object plan,Signal item){Calls++;LastItem=item;var result=Signal.Start("Async.Leaf");result.SetResult(false);return result;}
    }
    static Conductor Owner(){var owner=new Conductor();owner.MetadataConverter=o=>o as IDictionary;owner.InitializeMappedAdapters(_=>typeof(Leaf),null,null);return owner;}
    static object Step()=>V.Dictionary("Name","Leaf","Adapter","Storage.Probe","Activity","Read","ExitAfterAdapter",true,"Config",V.Dictionary());
    static object PhaseEnvelope(int index,Signal worker,Signal initializer=null,bool initFailed=false,bool? workerFailed=null,string error=null)
        =>V.Dictionary("Index",index,"InitializationSignal",initializer==null?null:SignalSnapshotCodec.ToSignalRecord(initializer,false),"InitializationFailed",initFailed,"WorkerSignal",worker==null?null:SignalSnapshotCodec.ToSignalRecord(worker,true),"WorkerFailed",workerFailed??worker?.Failure()??false,"Failed",initFailed||(worker?.Failure()??false),"Error",error);
    static PhaseTask Completed(string id,string owner,Signal worker)=>new(){TaskId=id,TaskName=id,OwnerId=owner,State="Completed",CompletionEnvelope=PhaseEnvelope(0,worker)};
    static Signal Export(params object[] records){var worker=Signal.Start("Phase.Exports");worker.SetResult(V.Dictionary("Completed",true,"ExportedResults",records));return worker;}
    static object Record(string key,object value,bool present=true)=>V.Dictionary("Key",key,"Name","Imported."+key,"Meta",V.Dictionary("Marker","meta"),"HasResult",present,"Result",value);
    static void PlanAsyncCases(Action<string,Func<bool>> check,string evidenceRoot)
    {
        foreach(var shape in new object[]{false,0,"",Array.Empty<object>(),null})
        {
            var value=shape;
            check("Async.Complete.Shape."+(value?.GetType().Name??"Absent"),()=>{
                var registry=new PhaseTaskRegistry();var item=Item();var worker=Export(Record("Value",value,value!=null));var summary=Summary("Succeeded");worker.AddProperty("ExecutionSummary",summary);
                var task=Completed("shape","ours",worker);registry.Tasks[task.TaskId]=task;
                var result=PlanCondenser.CompletePhaseTask(registry,task.TaskId,item,null,"Error",0,true);
                var imported=((Graph)item.Pointer).Grid["Value"];
                Require(!result.Failure()&&!registry.Tasks.Contains(task.TaskId)&&V.String(result.Result,"TaskId")==task.TaskId,"completion/removal/status");
                Require(imported.Name=="Imported.Value"&&V.String(imported.Meta,"Marker")=="meta"&&ReferenceEquals(imported.ReversePointer,item),"import metadata/parent");
                Require(imported.HasResult()==(value!=null)&&V.Json(imported.Result)==V.Json(value)&&ReferenceEquals(result.GetProperty("ExecutionSummary"),summary),"typed result and summary");return true;
            });
        }
        foreach(var action in new[]{"error","preserveparent","overwriteparent"})
        {
            var collision=action;
            check("Async.Complete.Collision."+collision,()=>{
                var registry=new PhaseTaskRegistry();var item=Item();var graph=(Graph)item.Pointer;graph.RegisterResultAsSignal("Value","old");var old=graph.Grid["Value"];
                registry.Tasks["collision"]=Completed("collision","ours",Export(Record("Value",false)));
                var result=PlanCondenser.CompletePhaseTask(registry,"collision",item,null,collision,0,true);
                Require(result.Failure()==(collision=="error")&&!registry.Tasks.Contains("collision"),"receive removes before collision processing");
                Require(collision=="overwriteparent"?graph.Grid["Value"].Result is false:ReferenceEquals(graph.Grid["Value"],old),"collision graph behavior");return true;
            });
        }
        foreach(var mode in new[]{"missing-envelope","missing-worker","failed-worker","cancelled","cleanup","timeout"})
        {
            var selected=mode;
            check("Async.Complete.Failure."+selected,()=>{
                var registry=new PhaseTaskRegistry();var worker=Export(Record("Forbidden",true));if(selected=="failed-worker")worker.LogMessage("Critical","worker-primary");
                var task=Completed("failed","ours",selected=="missing-worker"?null:worker);
                if(selected=="missing-envelope")task.CompletionEnvelope=null;
                if(selected=="cancelled"){task.State="Cancelled";task.CancellationAcknowledged=true;}
                if(selected=="cleanup")task.CleanupFailed=true;
                if(selected=="timeout"){task.State="Running";task.Handle=new object();task.Host=(action,_)=>action=="Completed"?false:throw new Exception(action);}
                registry.Tasks[task.TaskId]=task;var item=Item();
                var result=PlanCondenser.CompletePhaseTask(registry,task.TaskId,item,null,"Error",selected=="timeout"?1:0,true);
                Require(result.Failure()==(selected!="missing-worker"),"existing ordinary missing-worker behavior");
                Require(registry.Tasks.Contains(task.TaskId)==(selected is "cleanup" or "timeout"),"safe removal versus uncertain ownership");
                Require(!((Graph)item.Pointer).Grid.Contains("Forbidden"),"failed/missing worker cannot import later effects");
                if(selected=="failed-worker")Require(result.Entries.Any(e=>e.Message=="worker-primary"),"primary worker failure retained");return true;
            });
        }
        foreach(object timeout in new object[]{1,300000L})
        {
            var configured=timeout;
            check("Async.Await.NativeBound."+configured,()=>{
                var owner=Owner();var item=Item();owner.Tasks.Tasks["done"]=Completed("done","ours",Export());
                var result=new PlanCondenser(owner).Invoke("Plan","AwaitPhase",owner.Signal,V.Dictionary("Path","done","Config",V.Dictionary("TimeoutMilliseconds",configured)),item);
                return !result.Failure()&&!owner.Tasks.Tasks.Contains("done");
            });
        }
        foreach(var mode in new[]{"start","unsupported","invalid-boolean","end-throw"})
        {
            var selected=mode;
            check("Async.Start.Lifecycle."+selected,()=>{
                var owner=Owner();var item=Item();((Graph)item.Pointer).RegisterResultAsSignal("Steps",new[]{Step()});
                ((Graph)owner.Signal.Pointer).RegisterResultAsSignal("EnvironmentDetails",V.Dictionary("Config",V.Dictionary("SupportParallelism",selected!="unsupported")));
                var plan=V.Dictionary("Name","Start","Path","*.#.Steps.@","Config",V.Dictionary("DebugInline",selected=="invalid-boolean"?(object)"true":true,"SkipRename",true,"ReturnKeys",new[]{"Value"}));
                var host=new Host{Ready=true};owner.Tasks.Host=host.Invoke;var events=new List<string>();var state=new object();var proofs=new object[]{"proof"};object phase=null;
                owner.SerialLifecycle=(action,request)=>{events.Add(action);if(action=="PlanBegin")return state;if(action=="PhaseContext")phase=Paths.Read(request,"Plan");if(action=="TransferProofs")return proofs;if(action=="PlanEnd"){Require(ReferenceEquals(Paths.Read(request,"State"),state),"plan state identity");if(selected=="end-throw")throw new InvalidOperationException("end-marker");}return null;};
                try{
                    Signal result=null;Exception escaped=null;try{result=new PlanCondenser(owner).Invoke("Plan","InvokePhaseAsync",owner.Signal,plan,item);}catch(Exception error){escaped=error;}
                    Require((escaped!=null)==(selected=="end-throw")&&events[^1]=="PlanEnd","PlanEnd escape/order");
                    bool started=selected is "start" or "end-throw";Require(owner.Tasks.NativeStarts==(started?1:0),"no task effect before validated start");
                    Require(events.IndexOf("SelectedComplete")<events.IndexOf("PlanEnd"),"selection precedes support/boolean failure");
                    if(started){var task=host.LastTask;Require(task.OwnerId=="Item:"+System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item)&&ReferenceEquals(Paths.Read(task.Payload,"WorkItem.Phase"),phase),"task owner/phase identity");Require(ReferenceEquals(Paths.Read(task.Payload,"Context.FailureNodeProofs"),proofs)&&Paths.Read(task.Payload,"Context.SnapshotJson") is string&&Paths.Read(task.Payload,"SerializeWork") is true&&host.Inlines==1&&host.Opens==0,"context/snapshot/inline start");}
                    else Require(result.Failure(),"invalid setup must fail");return true;
                }finally{owner.SerialLifecycle=null;owner.Tasks.Host=null;}
            });
        }
        foreach(bool failFirst in new[]{false,true})
        {
            var failure=failFirst;
            check("Async.AwaitAll.OwnerAndFailure."+failure,()=>{
                var owner=Owner();var item=Item();string identity="Item:"+System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item);
                foreach(var id in new[]{"one","two"})owner.Tasks.Tasks[id]=Completed(id,identity,Export(Record(id,false)));
                owner.Tasks.Tasks["foreign"]=Completed("foreign","other",Export(Record("foreign",true)));
                var order=V.Items(owner.Tasks.Wait(identity).Result).Select(x=>V.String(x,"Status.TaskId")).ToArray();
                if(failure){var task=(PhaseTask)owner.Tasks.Tasks[order[0]];var worker=Export();worker.LogMessage("Critical","first-owned-failure");task.CompletionEnvelope=PhaseEnvelope(0,worker);}
                var result=new PlanCondenser(owner).Invoke("Plan","AwaitAllPhases",owner.Signal,V.Dictionary("Config",V.Dictionary()),item);
                Require(result.Failure()==failure&&owner.Tasks.Tasks.Contains("foreign")&&!((Graph)item.Pointer).Grid.Contains("foreign"),"foreign ownership preserved");
                if(failure)Require(!owner.Tasks.Tasks.Contains(order[0])&&owner.Tasks.Tasks.Contains(order[1])&&!((Graph)item.Pointer).Grid.Contains(order[1]),"failed completion removes first received task and stops later imports");
                else Require(V.Items(result.Result).Select(x=>V.String(x,"TaskId")).SequenceEqual(order)&&!owner.Tasks.Tasks.Contains("one")&&!owner.Tasks.Tasks.Contains("two"),"ordered status/removal");return true;
            });
        }
        foreach(var mode in new[]{"success","item","fatal","missing-worker","missing-init","flags","missing-envelope","uncollected","unsafe"})
        {
            var selected=mode;
            check("Async.Parallel.Aggregate."+selected,()=>{
                var owner=Owner();var item=Item();var leaf=new Leaf();owner.GetFamily("Storage").RegisterAdapter(leaf,"Probe");((Graph)item.Pointer).RegisterResultAsSignal("Steps",new[]{Step()});
                ((Graph)owner.Signal.Pointer).RegisterResultAsSignal("EnvironmentDetails",V.Dictionary("Config",V.Dictionary("SupportParallelism",true,"MaxParallelism",2)));
                var plan=V.Dictionary("Name","Parallel","Adapter","Condenser.Plan","Path","*.#.Steps.@","Config",V.Dictionary("Activity","InvokePhase","IterationArray",new object[]{0,1,2},"SkipRename",true,"OnIterationFailure","Continue","Threading",V.Dictionary("Enabled",true,"Warmup",1,"DebugInline",true)));
                var host=new Host{Ready=true,InlineThrows=selected=="uncollected",InlineResourceFailure=selected=="unsafe",DisposeThrows=selected=="unsafe"};object firstOutcome=null;
                host.BuildEnvelope=task=>{
                    int index=Convert.ToInt32(Paths.Read(task.Payload,"WorkItem.Index"));if(selected=="missing-envelope")return null;
                    bool failed=selected is "item" or "fatal";var outcome=V.Dictionary("Index",index,"Attempted",true,"AttemptKnown",true,"Completed",!failed,"FailureKind",selected=="fatal"?"Fatal":failed?"Item":"None","CleanupComplete",true,"FailureContext",null);
                    if(firstOutcome==null)firstOutcome=outcome;var worker=Signal.Start("Pool.Worker");worker.SetResult(outcome);worker.AddProperty("IterationOutcome",outcome);if(failed)worker.LogMessage("Critical","pool-primary");
                    return PhaseEnvelope(index,selected=="missing-worker"?null:worker,selected=="missing-init"?null:Signal.Start("Pool.Init"),false,selected=="flags"?true:failed);
                };
                owner.Tasks.Host=host.Invoke;
                try{
                    var result=new PlanCondenser(owner).Invoke("Plan","IteratePhase",owner.Signal,plan,item);var summary=result.GetProperty("IterationSummary");var outcomes=V.Items(Paths.Read(summary,"Outcomes"));
                    Require(leaf.Calls==1&&host.Prepares>=1,"serial warmup precedes pool submission");
                    Require(Convert.ToInt32(Paths.Read(summary,"Selected"))==3&&outcomes.Length>=2,"selected/collected outcomes");
                    if(selected=="success"||selected=="item")Require(outcomes.Length==3&&ReferenceEquals(outcomes[1],firstOutcome)&&Convert.ToInt32(Paths.Read(summary,"Attempted"))==3&&Convert.ToInt32(Paths.Read(summary,"Unknown"))==0,"consistent outcomes retained by identity");
                    if(selected=="success")Require(!result.Failure()&&Convert.ToInt32(Paths.Read(summary,"Succeeded"))==3,"success summary");
                    else Require(result.Failure()&&Equals(result.GetProperty("IterationFatal"),true)==(selected!="item"),"item versus fatal classification");
                    if(selected is "uncollected" or "unsafe")Require(Convert.ToInt32(Paths.Read(summary,"Unknown"))==1&&Convert.ToInt32(Paths.Read(summary,"Unstarted"))==1,"submitted without envelope is unknown, remainder unstarted");
                    if(selected=="missing-init")Require(V.String(outcomes[1],"FailureKind")=="Fatal"&&!ReferenceEquals(outcomes[1],firstOutcome),"envelope inconsistency replaces valid worker outcome");
                    if(selected=="unsafe")Require(owner.Tasks.Pools.Single().RetainedJobs.Count==1&&Paths.Read(outcomes[1],"CleanupComplete") is false,"unsafe resource ownership retained");return true;
                }finally{owner.Tasks.Host=null;}
            });
        }
        foreach(var mode in new[]{"phase","fresh","reuse","prepare-failure","import-failure","end-throw"})
        {
            var selected=mode;
            check("Async.Worker.Lifecycle."+selected,()=>{
                var initialized=EnvironmentInitializer.Initialize(V.Json(V.Dictionary("Name","AsyncWorker","Config",V.Dictionary("ContentRootPath",evidenceRoot))));
                Require(!initialized.Failure()&&initialized.Result is EnvironmentRuntime,"local runtime initialization");var runtime=(EnvironmentRuntime)initialized.Result;
                runtime.Conductor.MetadataConverter=o=>o as IDictionary;runtime.Conductor.InitializeMappedAdapters(_=>typeof(Leaf),null,null);
                var owner=(PlanCondenser)runtime.Conductor.GetFamily("Condenser").Graph.Grid["PlanCondenser"].Result;
                var source=Item();((Graph)source.Pointer).RegisterResultAsSignal("Retained",false);var events=new List<string>();object boundary=null;Signal workerItem=null;
                bool phase=selected is "phase" or "import-failure" or "end-throw";
                var plan=phase?V.Dictionary("Name","Phase","Steps",Array.Empty<object>()):V.Dictionary("Name","Iteration","Adapter","Condenser.Plan","Path","*.#.Steps.@","Config",V.Dictionary("Activity","InvokePhase","SkipRename",true));
                ((Graph)source.Pointer).RegisterResultAsSignal("Steps",Array.Empty<object>());
                ((Graph)runtime.ConductionSignal.Pointer).RegisterResultAsSignal("Steps",Array.Empty<object>());
                var work=V.Dictionary("Index",0,phase?"Phase":"Plan",plan,"Value",false);var context=V.Dictionary("SnapshotJson",selected=="import-failure"?"invalid":SignalSnapshotCodec.Export(source).Result,"ReturnKeys",Array.Empty<string>(),"SourceItemSignal",source,"ReuseItemSignalGrid",selected=="reuse","IterationName","Iteration","IterationArray",new object[]{false});
                runtime.Conductor.SerialLifecycle=(action,request)=>{if(action=="WorkerPrepare"){events.Add(action);boundary=Paths.Read(request,"Value");Require(ReferenceEquals(Paths.Read(boundary,"Runtime"),runtime)&&ReferenceEquals(Paths.Read(boundary,"Context"),context),"worker boundary identity");if(selected=="prepare-failure")throw new InvalidOperationException("prepare-marker");}if(action=="WorkerEnd"){events.Add(action);Require(ReferenceEquals(Paths.Read(request,"Value"),boundary),"same boundary at end");workerItem=(Signal)Paths.Read(request,"Item");if(selected=="end-throw")throw new InvalidOperationException("worker-end-marker");}return null;};
                try{
                    Signal result=null;Exception escaped=null;try{result=PlanCondenser.RunWorker(runtime,work,context,phase);}catch(Exception error){escaped=error;}
                    Require(owner.NativeWorkerInvocations==1&&string.Join(",",events)=="WorkerPrepare,WorkerEnd","worker count/order");
                    Require((escaped!=null)==(selected=="end-throw"),"WorkerEnd exception escapes");
                    if(selected is "prepare-failure" or "import-failure")Require(result.Failure()&&ReferenceEquals(workerItem,runtime.ConductionSignal)&&(!phase?V.String(result.Result,"FailureKind")=="Fatal"&&!V.Truth(Paths.Read(result.Result,"AttemptKnown")):!result.HasResult()),"failure fallback and phase/iteration distinction");
                    if(selected is "phase" or "reuse" or "fresh")Require(!result.Failure()&&workerItem!=null&&!ReferenceEquals(workerItem,source)&&result.HasResult(),"worker operation result/item");
                    if(selected=="reuse")Require(((Graph)workerItem.Pointer).Grid["Retained"].Result is false,"reuse fork carries source graph signal");
                    if(selected=="fresh")Require(!((Graph)workerItem.Pointer).Grid.Contains("Retained"),"fresh worker uses runtime graph");return true;
                }finally{runtime.Conductor.SerialLifecycle=null;}
            });
        }
    }
    static int Main(string[] args)
    {
        if(args.Length<1||File.Exists(args[0]))throw new ArgumentException("New output required.");
        var rows=new List<object>();int failed=0;
        bool planOnly=args.Contains("--plan-condenser");
        var selectedPrefixes=args.Where(argument=>argument.StartsWith("--prefix=",StringComparison.Ordinal)).Select(argument=>argument["--prefix=".Length..]).ToArray();
        void Check(string name,Func<bool> f){if(planOnly&&!new[]{"Plan.","Await.","Async."}.Any(prefix=>name.StartsWith(prefix,StringComparison.Ordinal)))return;if(selectedPrefixes.Length>0&&!selectedPrefixes.Any(prefix=>name.StartsWith(prefix,StringComparison.Ordinal)))return;try{bool pass=f();if(!pass)failed++;rows.Add(V.Dictionary("Name",name,"Pass",pass));if(!pass)Console.WriteLine("W5_ASSERT "+name+": returned false");}catch(Exception e){failed++;rows.Add(V.Dictionary("Name",name,"Pass",false,"Error",e.ToString()));Console.WriteLine("W5_ASSERT "+name+": "+e.Message);}}
        Check("Queue.CapAndExactView",()=>{var h=new Host();var r=h.Registry();var a=r.Start(null,Payload(),"a","owner",1);var b=r.Start(null,Payload(),"b","owner",1);return !a.Failure()&&!b.Failure()&&r.Tasks.Count==2&&r.Tasks[Id(a)] is PhaseTask first&&first.State=="Running"&&((PhaseTask)r.Tasks[Id(b)]).State=="Queued"&&h.Opens==1&&r.NativeStarts==2;});
        Check("Queue.CompletedStartsNext",()=>{var h=new Host();var r=h.Registry();var a=r.Start(null,Payload(),"a","owner",1);var b=r.Start(null,Payload(),"b","owner",1);h.Ready=true;var u=r.Update();return !u.Failure()&&((PhaseTask)r.Tasks[Id(a)]).State=="Completed"&&((PhaseTask)r.Tasks[Id(b)]).State=="Running"&&h.Disposals==1&&h.Opens==2;});
        Check("Receive.RemoveOnce.FalseResult",()=>{var h=new Host{Ready=true};var r=h.Registry();var a=r.Start(null,Payload(0,false));var id=Id(a);var x=r.Receive(id,null,true,true);var worker=SignalSnapshotCodec.FromSignalRecord(Paths.Read(x.Result,"CompletionEnvelope.WorkerSignal"));return !x.Failure()&&worker.Result is false&&!r.Tasks.Contains(id)&&r.Receive(id).Failure();});
        Check("Wait.OwnerPreservesForeign",()=>{var h=new Host{Ready=true};var r=h.Registry();var a=r.Start(null,Payload(),"a","ours");var b=r.Start(null,Payload(),"b","foreign");var waited=r.Wait("ours",null,true);return !waited.Failure()&&V.Items(waited.Result).Length==1&&!r.Tasks.Contains(Id(a))&&r.Tasks.Contains(Id(b));});
        Check("Receive.PendingHasNoEnvelope",()=>{var h=new Host();var r=h.Registry();var a=r.Start(null,Payload());var x=r.Receive(Id(a));return !x.Failure()&&x.HasResult()&&Paths.Read(x.Result,"CompletionEnvelope")==null&&V.String(x.Result,"Status.State")=="Running";});
        Check("Receive.TimeoutRetainsHandle",()=>{var h=new Host();var r=h.Registry();var a=r.Start(null,Payload());var x=r.Receive(Id(a),null,true,false,false,1);return x.Failure()&&r.Tasks[Id(a)] is PhaseTask t&&t.Handle!=null&&t.State=="Running";});
        Check("WorkerFailed.RetentionAndPrimary",()=>{var h=new Host{Ready=true,FailWorker=true};var r=h.Registry();var a=r.Start(null,Payload());var x=r.Receive(Id(a));var s=SignalSnapshotCodec.FromSignalRecord(Paths.Read(x.Result,"CompletionEnvelope.WorkerSignal"));return x.Failure()&&V.String(x.Result,"Status.State")=="Failed"&&s.Entries.First().Message=="keep-first-critical";});
        Check("MissingEnvelope.Failed",()=>{var h=new Host{Ready=true,NoEnvelope=true};var r=h.Registry();var a=r.Start(null,Payload());return r.Receive(Id(a)).Failure()&&((PhaseTask)r.Tasks[Id(a)]).State=="Failed";});
        Check("DisposeUncertain.RetainsExactOwner",()=>{var h=new Host{Ready=true,DisposeThrows=true};var r=h.Registry();var a=r.Start(null,Payload());var t=(PhaseTask)r.Tasks[Id(a)];var handle=t.Handle;var x=r.Receive(Id(a),null,true,true);return x.Failure()&&r.Tasks.Contains(Id(a))&&t.CleanupFailed&&ReferenceEquals(handle,t.Handle);});
        Check("Stop.QueuedAcknowledgement",()=>{var h=new Host();var r=h.Registry();r.Start(null,Payload(),"a","owner",1);var b=r.Start(null,Payload(),"b","owner",1);var x=r.Stop(Id(b));return !x.Failure()&&((PhaseStopStatus)x.Result).PriorState=="Queued"&&h.Stops==0&&!r.Receive(Id(b),null,false,true,true,0,Array.Empty<string>()).Failure();});
        Check("Stop.ActiveClosedAndTerminal",()=>{var h=new Host();var r=h.Registry();var a=r.Start(null,Payload());var x=r.Stop(Id(a));var again=r.Stop(Id(a));return !x.Failure()&&((PhaseStopStatus)x.Result).StopCompleted&&((PhaseTask)r.Tasks[Id(a)]).Handle==null&&h.Stops==1&&h.Closes==1&&((PhaseStopStatus)again.Result).AlreadyTerminal;});
        Check("Stop.UncertainOwnership",()=>{var h=new Host{StopFails=true};var r=h.Registry();var a=r.Start(null,Payload());var t=(PhaseTask)r.Tasks[Id(a)];var handle=t.Handle;var x=r.Stop(Id(a));return x.Failure()&&t.State=="Running"&&ReferenceEquals(t.Handle,handle)&&h.Closes==0&&!t.CancellationAcknowledged;});
        Check("Stop.CompletedPendingNotDiscarded",()=>{var h=new Host();var r=h.Registry();var a=r.Start(null,Payload());h.Ready=true;var x=r.Stop(Id(a));return x.Failure()&&h.Stops==0&&((PhaseTask)r.Tasks[Id(a)]).Handle!=null;});
        Check("Start.InvalidBoundsNoEffect",()=>{var h=new Host();var r=h.Registry();return r.Start(null,Payload(),"a","owner",0).Failure()&&r.Start(null,Payload(),"a","owner",1025).Failure()&&r.Tasks.Count==0&&h.Prepares==0;});
        Check("Inline.NoOpenedHandle",()=>{var h=new Host();var r=h.Registry();var a=r.Start(null,Payload(),"a","owner",1,true);return !a.Failure()&&V.String(a.Result,"State")=="Completed"&&h.Prepares==1&&h.Inlines==1&&h.Opens==0&&h.Disposals==0;});
        Check("Inline.ThrowRetainsFailedRecord",()=>{var h=new Host{InlineThrows=true};var r=h.Registry();var a=r.Start(null,Payload(),"a","owner",1,true);return a.Failure()&&r.Tasks.Count==1&&r.Tasks.Values.Cast<PhaseTask>().Single().State=="Failed"&&h.Opens==0;});
        Check("Start.PrepareUncertainResourceRetainsOwner",()=>{var h=new Host{PrepareResourceFailure=true};var r=h.Registry();var a=r.Start(null,Payload());return a.Failure()&&r.Tasks.Count==1&&ReferenceEquals(r.Tasks.Values.Cast<PhaseTask>().Single(),h.LastTask)&&h.LastTask.CleanupFailed&&h.LastTask.Handle!=null;});
        Check("Inline.UncertainResourceCannotBeReceivedAway",()=>{var h=new Host{InlineResourceFailure=true};var r=h.Registry();var a=r.Start(null,Payload(),"a","owner",1,true);var task=r.Tasks.Values.Cast<PhaseTask>().Single();var receive=r.Receive(task.TaskId,null,false,true);var stop=r.Stop(task.TaskId);return a.Failure()&&receive.Failure()&&stop.Failure()&&task.CleanupFailed&&ReferenceEquals(r.Tasks[task.TaskId],task)&&task.Handle!=null;});
        Check("Pool.OrderAndDispose",()=>{var h=new Host{Ready=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(2,2),"WorkItem"),Paths.Read(Payload(0,false),"WorkItem"),Paths.Read(Payload(1,0),"WorkItem")},"external",2);return !x.Failure()&&V.Items(x.Result).Select(v=>Paths.Read(v,"Index")).Cast<int>().SequenceEqual(new[]{0,1,2})&&h.Opens==3&&h.Disposals==3&&h.PoolCloses==1&&r.Pools.Count==0;});
        Check("Pool.SelectionOncePerPoolAndIsolated",()=>{var h=new Host{Ready=true};var r=h.Registry();var work=new[]{Paths.Read(Payload(0),"WorkItem"),Paths.Read(Payload(1),"WorkItem"),Paths.Read(Payload(2),"WorkItem")};var first=r.CreatePool().Run(null,V.Dictionary(),work,"external",2);var selection=h.CurrentSelection;var second=r.CreatePool().Run(null,V.Dictionary(),work,"external",2);return !first.Failure()&&!second.Failure()&&h.SelectionResolutions==2&&h.Prepares==6&&h.SelectionMismatches==0&&!ReferenceEquals(selection,h.CurrentSelection)&&r.Pools.Count==0;});
        foreach(var stage in new[]{"Prepare","Inline","Open"}){
          var selectedStage=stage;
          Check("Pool.Pending"+stage+"ResourceRetainsOwner",()=>{var h=new Host{Ready=true,DisposeThrows=true,PrepareResourceFailure=selectedStage=="Prepare",InlineResourceFailure=selectedStage=="Inline",OpenResourceFailure=selectedStage=="Open"};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1,inline:selectedStage!="Open");return x.Failure()&&p.RetainedJobs.Count==1&&ReferenceEquals(p.RetainedJobs[0],h.LastTask)&&h.LastTask.Handle!=null&&r.Pools.Contains(p)&&Equals(x.GetProperty("CleanupComplete"),false);});
        }
        Check("Pool.EndFailureStillCleans",()=>{var h=new Host{Ready=true,EndThrows=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1);return x.Failure()&&h.Disposals==1&&h.PoolCloses==1&&r.Pools.Count==0;});
        Check("Pool.DisposeFailureQuarantinesPool",()=>{var h=new Host{Ready=true,DisposeThrows=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1);return x.Failure()&&p.RetainedJobs.Count==1&&p.RetainedJobs[0].Handle!=null&&p.RetainedPool!=null&&h.PoolCloses==0&&r.Pools.Contains(p);});
        Check("Pool.StopFailureRetainsReference",()=>{var h=new Host{Ready=true,EndThrows=true,DisposeThrows=true,StopJobThrows=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem"),Paths.Read(Payload(1),"WorkItem")},"external",2);return x.Failure()&&p.RetainedJobs.Count==2&&p.RetainedPool!=null&&h.PoolCloses==0;});
        Check("Pool.CloseFailureRetainsPool",()=>{var h=new Host{Ready=true,PoolCloseThrows=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1);return x.Failure()&&p.RetainedPool!=null&&r.Pools.Contains(p)&&h.PoolCloses==1;});
        foreach(int count in new[]{0,1,2,5}){
            int workCount=count;
            Check("Pool.ReadinessCapacity"+count,()=>{var h=new Host{Ready=true};var r=h.Registry();var p=r.CreatePool();var work=Enumerable.Range(0,workCount).Select(i=>Paths.Read(Payload(i,i),"WorkItem")).ToArray();var x=p.Run(null,V.Dictionary(),work,"external",2);return !x.Failure()&&h.ReadyOpens==Math.Min(2,workCount)&&h.ReadyDisposals==h.ReadyOpens&&p.ReadyProof.Length==h.ReadyOpens&&p.ReadyProof.Select(q=>Paths.Read(q,"RunspaceId")).Distinct().Count()==h.ReadyOpens&&h.Prepares==workCount&&h.PoolCloses==1&&r.Pools.Count==0;});
        }
        Check("Pool.InlineNoReadinessAllocation",()=>{var h=new Host{Ready=true};var r=h.Registry();var x=r.CreatePool().Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",2,inline:true);return !x.Failure()&&h.ReadyOpens==0&&h.SelectionResolutions==0&&h.Inlines==1;});
        Check("Pool.PartialOpenHandbackCleans",()=>{var h=new Host{Ready=true,PoolOpenFailure=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1);return x.Failure()&&h.Prepares==0&&h.PoolCloses==1&&p.RetainedPool==null&&r.Pools.Count==0;});
        Check("Pool.PartialOpenHandbackQuarantines",()=>{var h=new Host{Ready=true,PoolOpenFailure=true,PoolCloseThrows=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1);return x.Failure()&&ReferenceEquals(p.RetainedPool,h.LastPool)&&r.Pools.Contains(p)&&Equals(x.GetProperty("CleanupComplete"),false);});
        Check("Pool.ReadinessFailedBeforeSignal",()=>{var h=new Host{Ready=true,ReadyFailedBeforeSignal=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1);return x.Failure()&&h.Prepares==0&&h.ReadyDisposals==1&&h.ReadyGates.All(g=>g.Release.IsSet)&&r.Pools.Count==0;});
        Check("Pool.ReadinessPartialOpenCleanup",()=>{var h=new Host{Ready=true,ReadyOpenFailure=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1);return x.Failure()&&h.Prepares==0&&h.ReadyDisposals==1&&h.ReadyGates.All(g=>g.Release.IsSet)&&r.Pools.Count==0;});
        Check("Pool.ReadinessEndFailureSuppressesBusiness",()=>{var h=new Host{Ready=true,ReadyEndFailure=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1);return x.Failure()&&h.Prepares==0&&h.ReadyDisposals==1&&r.Pools.Count==0;});
        Check("Pool.ReadinessDisposeFailureRetainsReleasedOwner",()=>{var h=new Host{Ready=true,ReadyDisposeFailure=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1);return x.Failure()&&h.Prepares==0&&p.RetainedJobs.Count==1&&ReferenceEquals(p.RetainedJobs[0],h.LastHolder)&&ReferenceEquals(p.RetainedPool,h.LastPool)&&p.RetainedReadiness!=null&&p.RetainedReadiness.Release.IsSet&&r.Pools.Contains(p)&&Equals(x.GetProperty("CleanupComplete"),false);});
        Check("Pool.ReadinessStopUsesOneSharedBudget",()=>{var h=new Host{Ready=true,ReadyNeverCompletes=true,StopFails=true};var r=h.Registry();var p=r.CreatePool();var clock=System.Diagnostics.Stopwatch.StartNew();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem"),Paths.Read(Payload(1),"WorkItem")},"external",2);return x.Failure()&&clock.ElapsedMilliseconds>=30000&&clock.ElapsedMilliseconds<35000&&h.Stops==2&&p.RetainedJobs.Count==2&&ReferenceEquals(p.RetainedPool,h.LastPool)&&p.RetainedReadiness.Release.IsSet&&r.Pools.Contains(p)&&h.Prepares==0;});
        Check("Pool.StreamErrorRetainedInRecord",()=>{var h=new Host{Ready=true,StreamError="keep-error-stream"};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(),"WorkItem")},"external",1);return x.Failure()&&V.String(V.Items(x.Result).Single(),"Error")=="keep-error-stream"&&h.Disposals==1;});
        Check("Pool.DuplicateIndexesRejectBeforeOpen",()=>{var h=new Host{Ready=true};var r=h.Registry();var p=r.CreatePool();var x=p.Run(null,V.Dictionary(),new[]{Paths.Read(Payload(3),"WorkItem"),Paths.Read(Payload(3),"WorkItem")},"external",1);return x.Failure()&&!x.HasResult()&&h.Opens==0&&h.PoolCloses==0&&r.Pools.Count==0;});
        foreach(var invalid in new object[]{null,0,-1,300001,"5",true,1.0}){
            var setting=invalid;
            Check("Await.StrictTimeout."+(setting?.GetType().Name??"Null")+"."+setting,()=>{var c=new SovereignTrust.Foundation.Classes.Conduction.Conductor(V.Dictionary());var p=new PlanCondenser(c);var item=Signal.Start("item");var r=p.Invoke("Plan","AwaitPhase",item,V.Dictionary("Path","@","Config",V.Dictionary("TimeoutMilliseconds",setting)),item);return r.Failure()&&r.Entries.Any(e=>e.Message.Contains("native Int32 or Int64"))&&c.Tasks.Tasks.Count==0;});
        }
        foreach(var activity in new[]{"AwaitPhase","GetPhaseStatus","StopPhase"})foreach(var statusObject in new[]{false,true}){
            var mode=activity;var objectPath=statusObject;
            Check("Plan.RawTaskPath."+mode+"."+objectPath,()=>{
                var c=new SovereignTrust.Foundation.Classes.Conduction.Conductor(V.Dictionary());var p=new PlanCondenser(c);var item=Signal.Start("parent");item.SetPointer(new Graph());
                var worker=Signal.Start("phase");worker.SetResult(V.Dictionary("ExportedResults",Array.Empty<object>()));
                var task=new PhaseTask{TaskId="known-task",TaskName="known",OwnerId="owner",State="Completed",CompletionEnvelope=V.Dictionary("Failed",false,"Error",null,"InitializationSignal",null,"WorkerSignal",SignalSnapshotCodec.ToSignalRecord(worker,true))};c.Tasks.Tasks[task.TaskId]=task;
                var r=p.Invoke("Plan",mode,item,V.Dictionary("Path",objectPath?task.Status():task.TaskId,"Config",V.Dictionary()),item);
                return !r.Failure()&&r.HasResult()&&V.String(r.Result,"TaskId")==task.TaskId;
            });
        }
        Check("Codec.ExecutionSummaryFinalRoundtrip",()=>{var s=Signal.Start("summary");var summary=Summary("Fatal");s.AddProperty("ExecutionSummary",summary);var decoded=SignalSnapshotCodec.FromSignalRecord(SignalSnapshotCodec.ToSignalRecord(s,true));return ReferenceEquals(decoded.GetProperty("ExecutionSummary"),summary)&&!((ExecutionSummary)decoded.GetProperty("ExecutionSummary")).CleanupComplete;});
        Check("Summary.PriorNonSuccessNotOverwritten",()=>{var a=Signal.Start("a");var b=Signal.Start("b");a.AddProperty("ExecutionSummary",Summary("Fatal"));b.AddProperty("ExecutionSummary",Summary("Succeeded"));PlanCondenser.CopyProperties(b,a);return ((ExecutionSummary)a.GetProperty("ExecutionSummary")).FinalDisposition=="Fatal";});
        Check("Clone.LiveGraphCanonicalBoundary",()=>{try{V.Clone(new Graph());return false;}catch(ArgumentException){return true;}});
        PlanAsyncCases(Check,Path.GetDirectoryName(Path.GetFullPath(args[0])));
        if(args.Contains("-DeliberateFailure"))Check("Deliberate.Fail",()=>false);
        if(rows.Count==0)throw new InvalidOperationException("No matching Wave5 threading cases.");
        File.WriteAllText(args[0],V.Json(V.Dictionary("Pass",rows.Count-failed,"Fail",failed,"Total",rows.Count,"Selection",selectedPrefixes.Length>0?"prefix":planOnly?"Plan/Await/Async":"all","SelectedPrefixes",selectedPrefixes,"Cases",rows,"NativeAssembly",typeof(PhaseTaskRegistry).Assembly.Location,"NativeMvid",typeof(PhaseTaskRegistry).Module.ModuleVersionId,"NativeSha256",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(PhaseTaskRegistry).Assembly.Location)))),true));
        Console.WriteLine("Wave5 threading "+(rows.Count-failed)+"/"+failed+"/"+rows.Count);return failed==0?0:1;
    }
}
