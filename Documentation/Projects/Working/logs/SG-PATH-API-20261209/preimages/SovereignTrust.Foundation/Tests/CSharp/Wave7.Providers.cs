using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Text;
using Newtonsoft.Json.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
using SovereignTrust.Foundation.Classes.Adapters.Storage;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V=SignalGraph.ValueData;
public static class Wave7Suite {
 static readonly List<object> checks=new(); static readonly List<object> calls=new(); static int fallback;
 static object D(params object[] p)=>V.Dictionary(p);
 static Signal S(object v=null){var s=Signal.Start("W7"); if(v!=null)s.SetResult(v);return s;}
 static Signal Item(){var s=S();s.CreateGraph();return s;}
 static void Need(bool b,string message="Assertion failed"){if(!b)throw new Exception(message);}
 static void Check(string id,Action a){try{a();checks.Add(D("Id",id,"Pass",true));}catch(Exception e){if(unsafeState!=null&&!guardTesting)throw new SafetyAbort(unsafeState);checks.Add(D("Id",id,"Pass",false,"Error",e.ToString()));}}
 static string Errors(Signal s)=>string.Join(";",s.Entries.Select(e=>e.Message));
 public sealed class Leaf:IAdapterInvoker {
  public string Label,Mode="Value";public int Count;public object LastPlan;public Signal LastItem,LastConduction,Returned;public string LastSlot,LastActivity;
  public Signal Invoke(string slot,string activity,Signal context,object plan,Signal item){Count++;LastPlan=plan;LastItem=item;LastConduction=context;LastSlot=slot;LastActivity=activity;
   calls.Add(D("Label",Label,"Slot",slot,"Activity",activity,"Name",V.String(plan,"Name"),"PlanType",plan.GetType().FullName,"ItemType",item.GetType().FullName));
   if(Mode=="Throw")throw new InvalidOperationException("W7 controlled throw");
   var s=S();if(Mode!="Missing"&&Mode!="FailureMissing")s.SetResult(Paths.Read(plan,"Config.Content",D("Value",false,"Count",0,"Items",new object[]{"only"})));
   if(Mode.StartsWith("Failure"))s.LogMessage("Critical","W7 controlled failure");Returned=s;return s; }
 }
 static Conductor Owner(){var c=new Conductor{MetadataConverter=o=>o as IDictionary};c.InitializeMappedAdapters(_=>throw new Exception("Unexpected constructor"),(_,_,_,_,_,_)=>{fallback++;throw new Exception("PS business forbidden");},(v,_)=>S(v));return c;}
 static void Register(Conductor c,string family,string slot,object leaf){Need(!c.GetFamily(family).Graph.Grid.Contains(slot),"Existing slot");Need(!c.GetFamily(family).RegisterAdapter(leaf,slot).Failure());}
 static object Step(string name,string adapter,string activity,object config=null)=>D("Name",name,"Adapter",adapter,"Activity",activity,"ExitAfterAdapter",true,"Config",config??D());
 static Signal Phase(Conductor c,Signal item,params object[] steps){var r=((PlanCondenser)c.GetFamily("Condenser").Graph.Grid["PlanCondenser"].Result).InvokePhase(c.Signal,D("Name","W7Phase","Steps",steps),item);if(unsafeState!=null)throw new SafetyAbort(unsafeState);return r;}
 static object Loop(object[] values)=>D("Name","W7Loop","Adapter","Condenser.Plan","Path","*.#.LoopSteps.@","Config",D("Activity","InvokePhase","IterationArray",values,"SkipRename",true,"Threading",D("Enabled",false)));
 public sealed class SafetyAbort:Exception {public SafetyAbort(string message):base(message){}}
 static string unsafeState; static bool guardTesting;static readonly List<object> guardObservations=new();
 public sealed class OwnedFile {public string Path,Hash;public long Length;public bool Owned,Writable;}
 public sealed class Authority {
  public string Root;public bool Simulated,Reparse,Existing,InvalidLedger;public int MaxFiles=4;public long MaxBytes=262144;public Action<string> Created;
  public readonly Dictionary<string,OwnedFile> Files=new(StringComparer.OrdinalIgnoreCase);
  public Authority(string root,bool simulated=false){Root=Path.GetFullPath(root);Simulated=simulated;}
  public void Add(string name,bool owned,bool writable,string content=""){var path=Path.GetFullPath(Path.Combine(Root,name));Files.Add(path,new OwnedFile{Path=path,Owned=owned,Writable=writable,Length=Encoding.UTF8.GetByteCount(content),Hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(content)))});}
  public void SafeParents(string target){if(Simulated){if(Reparse)throw new SafetyAbort("simulated reparse identity");return;}var d=new DirectoryInfo(Path.GetDirectoryName(target));while(d!=null){if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new SafetyAbort("reparse ancestor");d=d.Parent;}if(File.Exists(target)&&(File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0)throw new SafetyAbort("reparse target");}
  public void VerifyOwned(OwnedFile file){if(Simulated)return;if(!File.Exists(file.Path))throw new SafetyAbort("owned input missing");SafeParents(file.Path);if(new FileInfo(file.Path).Length!=file.Length||Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file.Path)))!=file.Hash)throw new SafetyAbort("owned identity changed");}
 }
 public sealed class GuardedEmbeddedLeaf:IAdapterInvoker {
  public readonly Storage_EmbeddedFileSystem Native=new();public readonly Authority Authority;public int Entries,NativeCalls,ForwardCalls;public object LastPlan;public Signal LastItem,LastConduction,LastReturned;public string LastSlot,LastActivity,LastResolved;public readonly List<object> Events=new();
  public GuardedEmbeddedLeaf(Authority authority){Authority=authority;Need(!Native.Construct(D("Addresses",new[]{authority.Root})).Failure());}
  public Signal Invoke(string slot,string activity,Signal context,object plan,Signal item){Entries++;LastPlan=plan;LastItem=item;LastConduction=context;LastSlot=slot;LastActivity=activity;
   try{
    var addresses=V.Items(Paths.Read(Native.Signal.GetJacketResult(true),"Addresses"));if(addresses.Length!=1||!string.Equals(Path.GetFullPath(V.Text(addresses[0])),Authority.Root,StringComparison.OrdinalIgnoreCase))throw new SafetyAbort("native address identity changed");if(activity!="Read"&&activity!="Write")throw new SafetyAbort("unused activity");
    foreach(var field in new[]{"VirtualPath","PathSuffix","SourcePath","TargetPath","SaveIfNew","ResultDetail"})if(Paths.TryMember(Paths.Read(plan,"Config"),field,out _))throw new SafetyAbort("unused Config."+field);
    if(activity=="Read"&&Paths.TryMember(Paths.Read(plan,"Config"),"Content",out _))throw new SafetyAbort("read fallback forbidden");
    if(!Paths.TryMember(plan,"VirtualPath",out var raw)||raw is not string path||string.IsNullOrWhiteSpace(path))throw new SafetyAbort("missing actual mapped VirtualPath");
    if(Path.IsPathRooted(path)||path.IndexOfAny(new[]{':','?','#','\0','[',']'})>=0||path.Replace('\\','/').Split('/').Any(s=>s==".."))throw new SafetyAbort("rooted/ambiguous/traversal actual path");
    if(path.Replace('\\','/').Split('/').Any(s=>s.Length==0))throw new SafetyAbort("empty segment");
    var final=Path.GetFullPath(Path.Combine(Authority.Root,path.Replace('/',Path.DirectorySeparatorChar).Replace('\\',Path.DirectorySeparatorChar)));LastResolved=final;
    if(!final.StartsWith(Authority.Root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new SafetyAbort("outside root");
    if(Authority.InvalidLedger||!Authority.Files.TryGetValue(final,out var ledger))throw new SafetyAbort("unknown ledger destination");Authority.SafeParents(final);
    string content=null;long bytes=0;
    if(activity=="Write"){
     if(!ledger.Writable||ledger.Owned||Authority.Existing||(!Authority.Simulated&&File.Exists(final)))throw new SafetyAbort("write lacks preabsence/authority");
     if(!Paths.TryMember(Paths.Read(plan,"Config"),"Content",out var value)||value is not string text)throw new SafetyAbort("unknown write bytes");content=text;bytes=Encoding.UTF8.GetByteCount(text);
     if(Authority.Files.Values.Count(e=>e.Owned)+1>Authority.MaxFiles||Authority.Files.Values.Where(e=>e.Owned).Sum(e=>e.Length)+bytes>Authority.MaxBytes)throw new SafetyAbort("preIO budget");
    }else{if(!ledger.Owned||ledger.Length>Authority.MaxBytes)throw new SafetyAbort("read lacks owned bounded input");Authority.VerifyOwned(ledger);}
    Events.Add(D("Stage","Authority","Path",final,"Activity",activity,"Simulated",Authority.Simulated,"Utc",DateTime.UtcNow.ToString("o")));
    ForwardCalls++;Signal result;if(Authority.Simulated){result=S(false);}else{NativeCalls++;result=Native.Invoke(slot,activity,context,plan,item);}
    LastReturned=result;
    if(result.Failure()){unsafeState="native local IO failed: "+Errors(result);return result;}
    if(activity=="Write"&&!Authority.Simulated){if(!File.Exists(final)||!File.ReadAllBytes(final).SequenceEqual(Encoding.UTF8.GetBytes(content)))throw new SafetyAbort("postwrite identity uncertain");Authority.SafeParents(final);ledger.Owned=true;ledger.Length=bytes;ledger.Hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(content)));Authority.Created?.Invoke(final);}
    return result;
   }catch(SafetyAbort error){unsafeState=error.Message;var signal=S();signal.LogMessage("Critical",error.Message,null,error);Events.Add(D("Stage","Denied","Message",error.Message,"NativeCalls",NativeCalls,"Utc",DateTime.UtcNow.ToString("o")));return signal;}catch(Exception error){unsafeState="guard uncertainty: "+error.Message;var signal=S();signal.LogMessage("Critical",unsafeState,null,error);Events.Add(D("Stage","Uncertain","NativeCalls",NativeCalls,"Message",error.Message));return signal;}
  }
 }
 public static int RunGuard(string receipt,string root){checks.Clear();calls.Clear();guardObservations.Clear();guardTesting=true;unsafeState=null;
  var cases=new List<(string Name,string Container,string Resource,object Config,string Raw,bool Good,string Mutation)>();
  cases.Add(("valid",".","input.txt",D(),null,true,null));cases.Add(("valid-write",".","output.txt",D(),null,true,null));cases.Add(("valid-local-case",".","INPUT.TXT",D(),null,true,null));cases.Add(("valid-nested","nested","input.txt",D(),null,true,null));
  foreach(var x in new[]{("empty-container","","input.txt"),("null-container",(string)null,"input.txt"),("rooted-resource",".","/input.txt"),("drive-resource",".","C:/input.txt"),("UNC",".","\\\\server\\share\\input.txt"),("device",".","\\\\?\\C:\\input.txt"),("uri",".","file:///C:/input.txt"),("query",".","input.txt?q=x"),("fragment",".","input.txt#x"),("traversal","..","input.txt"),("nested-traversal",".","nested/../input.txt"),("unknown",".","unknown.txt"),("wrong-namespace","other","input.txt"),("rooted-container","C:/","input.txt"),("double-separator",".","nested//input.txt"),("null-resource",".",(string)null)})cases.Add((x.Item1,x.Item2,x.Item3,D(),null,false,null));
  foreach(var field in new[]{"VirtualPath","PathSuffix","SourcePath","TargetPath","SaveIfNew","ResultDetail","Content"})cases.Add(("unused-"+field,".","input.txt",D(field,field=="SaveIfNew"?(object)true:"unused"),"./input.txt",false,null));
  cases.Add(("null-override",".","input.txt",D("VirtualPath",null),null,false,null));cases.Add(("stale-raw-overwritten",".","input.txt",D(),"C:/escape.txt",true,null));
  foreach(var mode in new[]{"mutation","reparse","missing-ledger","existing","byte-budget","file-budget","unknown-bytes"})cases.Add((mode,".",mode is "existing" or "byte-budget" or "file-budget" or "unknown-bytes"?"output.txt":"input.txt",D(),null,false,mode));
  foreach(var row in cases){Check("W7.guard.actual-native."+row.Name,()=>{
   unsafeState=null;var auth=new Authority(root,true);auth.Add("input.txt",true,false,"known");auth.Add("nested/input.txt",true,false,"known");auth.Add("output.txt",false,true);auth.Reparse=row.Mutation=="reparse";auth.InvalidLedger=row.Mutation=="missing-ledger";auth.Existing=row.Mutation=="existing";if(row.Mutation=="byte-budget")auth.MaxBytes=0;if(row.Mutation=="file-budget")auth.MaxFiles=2;
   var c=Owner();var gate=new GuardedEmbeddedLeaf(auth);Register(c,"Storage","Meta",gate);var sentinel=new Leaf{Label="Sentinel"};Register(c,"Data","W7Sentinel",sentinel);var item=Item();
   var step=Step("Leaf","Storage.Meta",row.Resource=="output.txt"?"Write":"Read",row.Resource=="output.txt"?D("Content",row.Mutation=="unknown-bytes"?(object)new object[]{1}:"text"):row.Config);Paths.Write(step,"Container",row.Container);Paths.Write(step,"Resource",row.Resource);if(row.Raw!=null)Paths.Write(step,"VirtualPath",row.Raw);
   object observed=null;c.SerialLifecycle=(a,q)=>{if(a=="StepPrepared"&&V.String(Paths.Read(q,"Plan"),"Name").EndsWith("_Leaf")){observed=Paths.Read(q,"Plan");if(row.Mutation=="mutation")Paths.Write(observed,"Resource","C:/escape.txt");}return null;};
   ((Graph)item.Pointer).RegisterResultAsSignal("ProofSteps",new[]{step,Step("Sentinel","Data.W7Sentinel","CaptureWriter")});
   var r=c.InvokeFamily("Condenser","Plan","InvokePhase",c.Signal,D("Name","Prefixed","Path","*.#.ProofSteps.@","Config",D()),item);
   guardObservations.Add(D("Case",row.Name,"ActualPlanName",V.String(observed,"Name"),"MappedVirtualPath",Paths.Read(gate.LastPlan,"VirtualPath"),"Resolved",gate.LastResolved,"GateEntries",gate.Entries,"NativeIOCalls",gate.NativeCalls,"ForwardCalls",gate.ForwardCalls,"SentinelCalls",sentinel.Count,"ResultFailure",r.Failure(),"SimulatedAuthority",true,"Events",gate.Events.ToArray()));Need(gate.Entries==1&&gate.NativeCalls==0,"actual gate/native count");Need(observed!=null&&V.String(observed,"Name")=="Prefixed_Leaf");Need(ReferenceEquals(gate.LastPlan,observed)&&ReferenceEquals(gate.LastItem,item)&&ReferenceEquals(gate.LastConduction,c.Signal));
   if(row.Good){Need(!r.Failure(),Errors(r));Need(gate.ForwardCalls==1&&sentinel.Count==1&&gate.LastReturned.Result is false);}else{Need(r.Failure()&&gate.ForwardCalls==0&&sentinel.Count==0&&unsafeState!=null,"denial did not prevent later business");}
   Need(!Directory.Exists(root),"noIO probe created content");unsafeState=null;
  });}
  Check("W7.guard.actual-native.unknown-slot",()=>{unsafeState=null;var c=Owner();var auth=new Authority(root,true);auth.Add("input.txt",true,false,"known");var gate=new GuardedEmbeddedLeaf(auth);Register(c,"Storage","Meta",gate);var sentinel=new Leaf{Label="Sentinel"};Register(c,"Data","W7Sentinel",sentinel);var step=Step("Unknown","Storage.Unknown","Read");Paths.Write(step,"Container",".");Paths.Write(step,"Resource","input.txt");var result=((PlanCondenser)c.GetFamily("Condenser").Graph.Grid["PlanCondenser"].Result).InvokePhase(c.Signal,D("Name","UnknownSlot","Steps",new[]{step,Step("Sentinel","Data.W7Sentinel","CaptureWriter")}),Item());Need(result.Failure()&&gate.Entries==0&&gate.NativeCalls==0&&sentinel.Count==0);guardObservations.Add(D("Case","unknown-slot","GateEntries",0,"NativeIOCalls",0,"SentinelCalls",0,"ResultFailure",true,"SimulatedAuthority",true));});
  Check("W7.guard.sticky-abort-checker",()=>{guardTesting=false;unsafeState="simulated guard failure";bool threw=false;try{Check("must-not-be-swallowed",()=>throw new SafetyAbort("fatal"));}catch(SafetyAbort){threw=true;}finally{guardTesting=true;unsafeState=null;}Need(threw);});
  guardTesting=false;return Finish(receipt);
 }
 public static int Run(string receipt,string cases,string root,bool deliberate){
  if(File.Exists(receipt))throw new IOException("Receipt collision");checks.Clear();calls.Clear();fallback=0;
  if(deliberate){Check("W7.deliberate",()=>Need(false,"Deliberate assertion propagation"));return Finish(receipt);}
  var rows=JArray.Parse(File.ReadAllText(cases));Need(rows.Count==35);Need(!Directory.Exists(root));Directory.CreateDirectory(root);
  unsafeState=null;guardTesting=false;var nonce=Guid.NewGuid().ToString("N");var seedName="seed-"+nonce+".txt";var metaName="meta-"+nonce+".txt";var workflowName="workflow-"+nonce+".txt";var authority=new Authority(root);var gates=new List<GuardedEmbeddedLeaf>();var created=new List<string>();void Make(string name,string value){var path=Path.GetFullPath(Path.Combine(root,name));Need(path.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));Need(created.Count<4&&created.Sum(f=>new FileInfo(f).Length)+Encoding.UTF8.GetByteCount(value)<=262144,"input preIO budget");Need(!File.Exists(path));using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write)){var b=Encoding.UTF8.GetBytes(value);f.Write(b);}created.Add(path);}
  Make(seedName,"seed-false-0");authority.Add(seedName,true,false,"seed-false-0");authority.Add(metaName,false,true);authority.Add(workflowName,false,true);authority.Created=path=>created.Add(path);var seed=File.ReadAllBytes(created[0]);
  try{
   var c=Owner();var item=Item();var graph=(Graph)item.Pointer;graph.RegisterResultAsSignal("Seed",D("Value",false,"Zero",0,"Items",new object[]{1,2}));
   var external=new Dictionary<string,Leaf>();foreach(var pair in new[]{("Data","ArtifactProcess"),("Network","Channels"),("Intelligence","AI"),("Utility","Media")}){var leaf=new Leaf{Label=pair.Item1+"."+pair.Item2};Register(c,pair.Item1,pair.Item2,leaf);external[leaf.Label]=leaf;}
   foreach(var slot in new[]{"Meta","Content"}){var e=new GuardedEmbeddedLeaf(authority);gates.Add(e);Register(c,"Storage",slot,e);}
   var probe=new Leaf{Label="Probe"};Register(c,"Data","W7Probe",probe);
   Check("W7.native-owner-provenance",()=>{foreach(var name in new[]{"Memory","Plan","Transform"})Need(c.GetFamily("Condenser").Graph.Grid[name+"Condenser"].Result.GetType().Assembly==typeof(Conductor).Assembly);Need(c.GetFamily("Storage").Graph.Grid["Meta"].Result is GuardedEmbeddedLeaf g&&g.Native.GetType()==typeof(Storage_EmbeddedFileSystem));Need(AssemblyLoadContext.GetLoadContext(typeof(Conductor).Assembly)==AssemblyLoadContext.Default);});
   var prepared=new Dictionary<string,object>();var preparedItems=new Dictionary<string,Signal>();int phases=0;var names=new List<string>();
   c.SerialLifecycle=(action,request)=>{if(action=="PhaseBegin")phases++;if(action=="StepPrepared"){var p=Paths.Read(request,"Plan");Need(!V.String(p,"Adapter").StartsWith("Conduit."));prepared[V.String(p,"Name")]=p;preparedItems[V.String(p,"Name")]=(Signal)Paths.Read(request,"Item");names.Add(V.String(p,"Name"));}return null;};
   graph.RegisterResultAsSignal("Inserted",new[]{Step("InsertedProbe","Data.W7Probe","CaptureWriter",D("Content",false))});
   graph.RegisterResultAsSignal("LoopSteps",new[]{Step("LoopProbe","Data.W7Probe","ReadCaptured",D("Content",0))});
   var steps=new List<object>();foreach(var row in rows){var index=(int)row["Index"];var adapter=(string)row["Adapter"];var activity=(string)row["Activity"];var s=Step("Operation"+index,adapter,activity,D("Content",D("Value",false,"Count",0,"Items",new object[]{"only"})));
    if(adapter.StartsWith("Storage.")){Paths.Write(s,"Container",".");Paths.Write(s,"Resource",activity=="Write"?metaName:seedName);if(activity=="Write")Paths.Write(s,"Config.Content","written-false-0");else Paths.Write(s,"Config",D());}
    if(index==1){Paths.Write(s,"Path","*.#.Inserted.@");Paths.Write(s,"Config.SkipRename",true);}
    if(index==4){Paths.Write(s,"Config",D("Key","Registered","Content",D("Value",false)));}
    if(index==5){Paths.Write(s,"Path","*.#.Registered.@.Injected");Paths.Write(s,"Config.Content",0);}
    if(index==15)Paths.Write(s,"Config",D("Keys",new[]{"Registered"}));
    if(index==16){s=Loop(new object[]{1,2});Paths.Write(s,"Name","Operation16");Paths.Write(s,"Activity","IteratePhase");}
    if(index==17){Paths.Write(s,"Path","Value");Paths.Write(s,"Format","Json");Paths.Write(s,"Config.DefaultPath","*.#.Seed.@");}
    if(adapter=="Utility.Media"){Paths.Write(s,"Container","media");Paths.Write(s,"Resource","fixture.png");}
    Paths.Write(s,"Key","Result"+index);steps.Add(s);
   }
   var sourceJson=V.Json(steps.ToArray());var result=Phase(c,item,steps.ToArray());
   Check("W7.workflow.native35.phase",()=>Need(!result.Failure(),Errors(result)));
   Check("W7.workflow.native35.immutability",()=>Need(V.Json(steps.ToArray())==sourceJson));
   foreach(var row in rows){int index=(int)row["Index"];string adapter=(string)row["Adapter"],activity=(string)row["Activity"];
    Check("W7.backlog."+index+"."+adapter+"."+activity,()=>{Need(prepared.ContainsKey("Operation"+index),"Authored step not prepared");if(external.ContainsKey(adapter)){var matches=calls.Where(x=>V.String(x,"Name")=="Operation"+index).ToArray();Need(matches.Length==1,"Wrong leaf count");Need(V.String(matches[0],"Label")==adapter&&V.String(matches[0],"Activity")==activity);Need(graph.Grid.Contains("Result"+index));Need(Paths.Read(graph.Grid["Result"+index].Result,"Value") is false,"Typed false lost");}else{Need(preparedItems["Operation"+index]==item);if(adapter.StartsWith("Storage."))Need(c.GetFamily("Storage").Graph.Grid[adapter.Split('.')[1]].Result is GuardedEmbeddedLeaf gg&&gg.Native.GetType()==typeof(Storage_EmbeddedFileSystem));}});
   }
   Check("W7.local.readwrite-byte-effects",()=>{Need(File.ReadAllText(created[1])=="written-false-0");Need(File.ReadAllBytes(created[0]).SequenceEqual(seed));Need((string)graph.Grid["Result0"].Result=="seed-false-0");Need(graph.Grid["Result17"].Result is false);Need(!graph.Grid.Contains("Registered"));});
   Check("W7.phase-insertion-and-serial-order",()=>{Need(names.IndexOf("InsertedProbe")==names.IndexOf("Operation1")+1);Need(names.Count(n=>n=="LoopProbe")==2);Need(phases>=3);});
   foreach(var pair in external){var leaf=pair.Value;Check("W7.fivearg."+pair.Key,()=>{Need(ReferenceEquals(leaf.LastConduction,c.Signal));Need(ReferenceEquals(leaf.LastItem,item));var n=V.String(leaf.LastPlan,"Name");Need(ReferenceEquals(leaf.LastPlan,prepared[n]));Need(leaf.LastSlot==pair.Key.Split('.')[1]);if(pair.Key=="Utility.Media")Need(V.String(leaf.LastPlan,"VirtualPath")=="media/fixture.png");});}
   Check("W7.workflow.local-graph-write-readback",()=>{var content="false/0/local";var file=workflowName;var a=Step("Write","Storage.Meta","Write",D("Content",content));Paths.Write(a,"Resource",file);Paths.Write(a,"Container",".");var b=Step("Read","Storage.Content","Read");Paths.Write(b,"Resource",file);Paths.Write(b,"Container",".");Paths.Write(b,"Key","ReadBack");var r=Phase(c,item,a,b);Need(!r.Failure(),Errors(r));Need((string)graph.Grid["ReadBack"].Result==content);Need(File.ReadAllText(created.Last())==content);});
   foreach(int n in new[]{0,1,2})Check("W7.workflow.serial-cardinality."+n,()=>{var target=Item();((Graph)target.Pointer).RegisterResultAsSignal("LoopSteps",new[]{Step("Capture","Data.W7Probe","CaptureWriter",D("Content",false)),Step("ReadCaptured","Data.W7Probe","ReadCaptured",D("Content",new object[]{0,1}))});int before=probe.Count;var p=Loop(Enumerable.Range(0,n).Cast<object>().ToArray());var prior=V.Json(p);var r=c.InvokeFamily("Condenser","Plan","IteratePhase",c.Signal,p,target);Need(!r.Failure(),Errors(r));Need(probe.Count-before==2*n);Need(Convert.ToInt32(Paths.Read(r.GetProperty("IterationSummary"),"Succeeded"))==n);Need(V.Json(p)==prior);if(n>0)Need(ReferenceEquals(((Graph)target.Pointer).Grid["Iteration"].ReversePointer,target));});
   Check("W7.workflow.synthetic-ai-downstream",()=>{var ai=Step("AI","Intelligence.AI","HandleMessage",D("Content",D("Text","controlled","Published",false)));Paths.Write(ai,"Key","AIResult");var send=Step("Channel","Network.Channels","SendMessage",D("Content","[Memory.Item.*.#.AIResult.@.Text|]"));Paths.Write(send,"DeferredHydrationPlan","@");var media=Step("Media","Utility.Media","Overlay",D("Content",new object[]{false,0}));Paths.Write(media,"Container","media");Paths.Write(media,"Resource","out.png");var r=Phase(c,item,ai,send,media);Need(!r.Failure(),Errors(r));Need(Paths.Read(graph.Grid["AIResult"].Result,"Published") is false);Need((string)external["Network.Channels"].Returned.Result=="controlled");Need(external["Utility.Media"].Returned.Result is object[] a&&a.Length==2);});
   foreach(var mode in new[]{"Failure","FailureMissing","Throw"})Check("W7.negative.no-later."+mode,()=>{probe.Mode=mode;int before=probe.Count;var r=Phase(c,Item(),Step("Fault","Data.W7Probe","CaptureWriter"),Step("Sentinel","Data.W7Probe","ReadCaptured"));Need(r.Failure());Need(probe.Count==before+1);probe.Mode="Value";});
   foreach(var spec in new[]{("Data.Missing","CaptureWriter"),("Data.W7Probe","Unknown")})Check("W7.negative.route."+spec.Item2,()=>{int before=probe.Count;var r=Phase(c,Item(),Step("Invalid",spec.Item1,spec.Item2),Step("Sentinel","Data.W7Probe","ReadCaptured"));Need(r.Failure());Need(probe.Count==before);});
   foreach(var val in new object[]{false,0,new object[0],new object[]{1},new object[]{1,2}})Check("W7.typed."+checks.Count,()=>{var r=c.InvokeFamily("Data","W7Probe","ReadCaptured",c.Signal,D("Config",D("Content",val)),item);Need(!r.Failure()&&V.Json(r.Result)==V.Json(val));});
   Check("W7.typed.null-missing",()=>{probe.Mode="Missing";var r=c.InvokeFamily("Data","W7Probe","ReadCaptured",c.Signal,D(),item);Need(!r.Failure()&&!r.HasResult());probe.Mode="Value";});
   foreach(var f in new[]{"Data","Network","Intelligence","Utility"})Check("W7.family-failure-result."+f,()=>{var leaf=new Leaf{Label="Negative",Mode="Failure"};Register(c,f,"W7Negative",leaf);var activity=f=="Data"?"CaptureWriter":f=="Utility"?"Resize":"SendMessage";var r=c.InvokeFamily(f,"W7Negative",activity,c.Signal,D("Config",D("Content",false)),item);Need(r.Failure());Need(r.HasResult()==(f=="Data"));});
   Check("W7.no-PS-business-fallback",()=>Need(fallback==0));Check("W7.bounded-local-files",()=>Need(created.Distinct().Count()<=4&&created.Sum(f=>new FileInfo(f).Length)<=262144));
  }catch(SafetyAbort error){checks.Add(D("Id","W7.SAFETY-ABORT","Pass",false,"Error",error.ToString()));}finally{foreach(var gate in gates)guardObservations.Add(D("Mode","ActualIO","GateEntries",gate.Entries,"NativeIOCalls",gate.NativeCalls,"ForwardCalls",gate.ForwardCalls,"Events",gate.Events.ToArray()));foreach(var entry in authority.Files.Values)guardObservations.Add(D("Mode","OwnedBeforeCleanup","Path",entry.Path,"Owned",entry.Owned,"Writable",entry.Writable,"Length",entry.Length,"Hash",entry.Hash));foreach(var f in created.Distinct()){var entry=authority.Files[f];if(!entry.Owned)throw new SafetyAbort("cleanup lacks ownership");authority.VerifyOwned(entry);File.Delete(f);entry.Owned=false;}Check("W7.local-cleanup-owned",()=>Need(!Directory.EnumerateFileSystemEntries(root).Any()));guardObservations.Add(D("Mode","AfterCleanup","Remaining",Directory.EnumerateFileSystemEntries(root).Count(),"UnsafeState",unsafeState));}
  return Finish(receipt);
 }
 static int Finish(string receipt){int fail=checks.Count(x=>!(bool)Paths.Read(x,"Pass"));var data=D("Pass",checks.Count-fail,"Fail",fail,"Total",checks.Count,"Checks",checks.ToArray(),"Calls",calls.ToArray(),"GuardObservations",guardObservations.ToArray(),"Core",typeof(Conductor).Assembly.Location,"CoreIdentity",typeof(Conductor).Assembly.FullName,"SG",typeof(Signal).Assembly.Location,"LoadContext",AssemblyLoadContext.GetLoadContext(typeof(Conductor).Assembly).Name,"RealProviders","NOT RUN","P10","OwnerDeferred/excluded");using var f=new FileStream(receipt,FileMode.CreateNew,FileAccess.Write);f.Write(Encoding.UTF8.GetBytes(V.Json(data,true)));return fail==0?0:1;}
}