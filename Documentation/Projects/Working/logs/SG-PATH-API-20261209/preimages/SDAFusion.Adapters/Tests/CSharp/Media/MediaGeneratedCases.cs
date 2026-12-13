using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using SignalGraph;
using SDAFusion.Adapters.Media;
using SovereignTrust.Foundation.Classes.Conduction;
using V = SignalGraph.ValueData;
partial class Cases
{
    sealed class NativeCountFixture
    {
        public int Reads;
        public int Value { get { Reads++; throw new InvalidOperationException("Getter must not execute during count"); } }
        public int WriteOnly { set { } }
        public int this[int index] => index;
        public static int StaticValue => 1;
    }
    static void AdoptionReceipt(){
        Check("Adoption.NativePropertyCount",()=>{var count=typeof(MediaOperations).Assembly.GetType("SDAFusion.Adapters.Media.MediaValues",true).GetMethod("PropertyCount",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Public);int Count(object value)=>(int)count.Invoke(null,new[]{value});var native=new NativeCountFixture();Need(Count(null)==0&&Count(new{One=1,Two=false,Three=(object)null})==3&&Count(native)==2&&native.Reads==0,"CLR public instance properties only; no indexer/static/field/getter execution");});
        var method=typeof(MediaOperations).GetMethod("ParsedReceipt",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
        object ReadReceipt(object response)=>method.Invoke(Media,new[]{(object)"OpenAI",response});
        var bytes=new byte[]{1,2,3};var encoded=Convert.ToBase64String(bytes);
        Check("Adoption.ReceiptByteCountHash",()=>{var r=ReadReceipt(new{data=new[]{new{b64_json=encoded}}});Need(Convert.ToInt32(Get(r,"ByteCount"))==3&&(string)Get(r,"Sha256")==Convert.ToHexString(SHA256.HashData(bytes)),"Exact native CLR receipt");});
        Check("Adoption.ReceiptDictionaryComparer",()=>{var d=new System.Collections.Generic.Dictionary<string,object>(StringComparer.Ordinal){{"Data",new[]{D("b64_json",encoded)}}};bool rejected=false;try{ReadReceipt(d);}catch(System.Reflection.TargetInvocationException e)when(e.InnerException is ArgumentException){rejected=true;}Need(rejected,"Ordinal wrong-case rejected");var insensitive=D("DATA",new[]{D("B64_JSON",encoded)});Need(Convert.ToInt32(Get(ReadReceipt(insensitive),"ByteCount"))==3,"Carrier comparer retained");});
        Check("Adoption.ReceiptInvalidBase64",()=>{bool rejected=false;try{ReadReceipt(D("data",new[]{D("b64_json","%%%=")}));}catch(System.Reflection.TargetInvocationException e)when(e.InnerException is ArgumentException){rejected=true;}Need(rejected,"Malformed base64 rejected");});
        Check("Adoption.UntrustedMaterializationFails",()=>Failure(Media.MaterializeGeneratedImage(Conduction,Item,D("Config",D("Producer","OpenAI","RunId","w5adoption01","ResultKey","GeneratedResponse_OpenAI")),null)));
        Check("Adoption.NoProcessCalls",()=>Need(Process.Calls.Count==0,"Pure receipt vector performs no process work"));
    }
    static string OriginalMediaModule=>Path.Combine(SourceRepositoryRoot,"Src/Utility/Media/PowerShell.CSharp");
    static string TrustedContent=>Path.GetFullPath(Path.Combine(SourceRepositoryRoot,"../BDDB.Infrastructure/integration/sovereign-trust/content/test"));
    static string Id()=>"w5"+Guid.NewGuid().ToString("N")[..10];
    static Signal Materialized(string producer,string id,object response){((Graph)Item.GetPointer()).RegisterResultAsSignal("GeneratedResponse_"+producer,response);var cfg=new{Producer=producer,RunId=id,ResultKey="GeneratedResponse_"+producer};var plan=D("Config",cfg);return Observe("Materialize."+producer+"."+id,Media.MaterializeGeneratedImage(Conduction,Item,plan,Trusted()),plan);}
    static Signal Finalized(string producer,string id){var cfg=new{Producer=producer,RunId=id};var plan=D("Config",cfg);return Observe("Finalize."+producer+"."+id,Media.FinalizeGeneratedImage(Conduction,Item,plan),plan);}
    static void OwnedGeneration(string resource)
    {
        Need(Path.GetFullPath(resource).StartsWith("C:\\GitHub\\.st-w5a-",StringComparison.Ordinal)&&!Directory.Exists(resource)&&!File.Exists(resource),"Fresh exact owned resource root");Directory.CreateDirectory(resource);foreach(var r in new[]{"media","media/test","meta","config"})Directory.CreateDirectory(Path.Combine(resource,r));File.WriteAllText(Path.Combine(resource,"sentinel.txt"),"unrelated native sentinel");
        Environment.SetEnvironmentVariable("STTestContentRoot",TrustedContent);Environment.SetEnvironmentVariable("STTestMediaRoot",Path.Combine(resource,"media"));Environment.SetEnvironmentVariable("STTestMetaRoot",Path.Combine(resource,"meta"));
        var context=MediaOwnershipContext.FromMediaModuleDirectory(OriginalMediaModule);Media=new MediaOperations(Process,Magick,context);
        Func<string,Type> types=name=>typeof(Conductor).Assembly.GetType("SovereignTrust.Foundation.Classes.Adapters.Condenser."+name)??typeof(Conductor).Assembly.GetType("SovereignTrust.Foundation.Classes.Adapters.Token."+name);
        var core=new Conductor{BusinessModuleName="SovereignTrust.Foundation",MetadataConverter=value=>(IDictionary)value};core.InitializeMappedAdapters(types,null,(configuration,owner)=>{var hydrated=Signal.Start("Direct.ConfigurationHydration",owner);hydrated.SetResult(V.Clone(configuration));return hydrated;});
        // Direct unit configuration uses the actual JSON-selected declaration and
        // real native family/provider. The separate normal PS app role proves hydration/bootstrap.
        using(var app=JsonDocument.Parse(File.ReadAllText(Path.Combine(TrustedContent,"config/STTestApp.json")))){var role=app.RootElement.GetProperty("Agents").EnumerateArray().Single(a=>a.GetProperty("Name").GetString()=="st-test").GetProperty("Roles").EnumerateArray().Single(r=>r.GetProperty("Name").GetString()=="STIntegrationTest");var selected=role.GetProperty("Adapters").EnumerateArray().Single(a=>a.GetProperty("Name").GetString()=="LocalMedia");var jacket=(IDictionary)V.Parse(selected.GetRawText());jacket["Routes"]=new[]{D("Key","primary","Address",Path.Combine(resource,"media"))};
            Check("Direct.MissingHydrate.ShapeControl",()=>{var raw=new Conductor{BusinessModuleName="SovereignTrust.Foundation",MetadataConverter=value=>(IDictionary)value};raw.InitializeMappedAdapters(types,null,null);Need(!raw.Fab.Register((IDictionary)V.Clone(jacket),Conduction,true,false).Failure(),"Control selected source registration");var failed=raw.Resolve("Storage.LocalMedia");var routes=Paths.Read(raw.GetRegistration("Storage.LocalMedia").Configuration,"Routes");File.WriteAllText(P("missing-hydrate-control.json"),JsonSerializer.Serialize(new{Failure=failed.Failure(),RoutesType=routes?.GetType().FullName,Entries=failed.Entries.Select(e=>new{e.Level,e.Message}).ToArray()}));Need(failed.Failure()&&routes is not Array&&failed.Entries.Any(e=>e.Message.Contains("Routes are invalid")),"Source-bound merge List vs required Array control before corrected actual setup");});
            var registered=core.Fab.Register(jacket,Conduction,true,false);Need(!registered.Failure(),"Real native direct-unit Fab declaration");}
        Process.Other=(slot,activity,c,p,i)=>core.InvokeFamily("Storage","LocalMedia",activity,c,p,i);
        using var fixture=JsonDocument.Parse(File.ReadAllText(Path.Combine(TrustedContent,"fixtures/intelligence/image-generation-dispatch-cases.json")));string encoded=fixture.RootElement.GetProperty("ParsedSendResult").GetProperty("data")[0].GetProperty("b64_json").GetString();string sha=fixture.RootElement.GetProperty("ExpectedSha256").GetString();object response=new{data=new[]{new{b64_json=encoded}}};
        string duplicate=null,duplicateProducer=null;
        foreach(var producer in new[]{"OpenAI","FoundryOpenAI"})Check("Materialize.Positive."+producer,()=>{var id=Id();var s=Materialized(producer,id,response);Need(!s.Failure()&&s.HasResult(),"Native materialize successful");var r=s.GetResult();Need((long)Get(r,"ByteLength")==296&&(string)Get(r,"Sha256")==sha&&File.Exists((string)Get(r,"SourcePath"))&&File.Exists((string)Get(r,"ManifestPath"))&&Get(r,"Nonce").ToString().Length==64,"Actual nonce/manifest/source bytes");duplicate=id;duplicateProducer=producer;});
        Check("Materialize.DuplicateRefusesRetainedManifest",()=>Failure(Materialized(duplicateProducer,duplicate,response)));
        Check("Materialize.InvalidBase64NoReservation",()=>{var id=Id();Failure(Materialized("OpenAI",id,new{data=new[]{new{b64_json="%%%="}}}));Need(!File.Exists(Path.Combine(resource,"meta",$"st-image-gen-{id}-OpenAI.json")),"Invalid base64 no reservation");});
        Check("Materialize.AmbiguousUrlPresence",()=>Failure(Materialized("OpenAI",Id(),new{data=new[]{new{b64_json=encoded,url=(object)null}}})));
        foreach(var producer in new[]{"OpenAI","FoundryOpenAI"})Check("Finalize.PositiveRepeat."+producer,()=>{var id=Id();var made=Materialized(producer,id,response);Need(!made.Failure(),"Genuine new history");var path=(string)Get(made.GetResult(),"SourcePath");var manifest=(string)Get(made.GetResult(),"ManifestPath");var s=Finalized(producer,id);Need(!s.Failure()&&s.HasResult()&&Get(s.GetResult(),"TestResult") is true&&Get(s.GetResult(),"Exists") is false&&!File.Exists(path)&&File.Exists(manifest),"Actual mapped native cleanup and retained manifest");Need(!Finalized(producer,id).Failure(),"Repeated absent success");});
        Check("Finalize.MissingManifestNoAuthority",()=>Failure(Finalized("OpenAI",Id())));
        Check("Finalize.SourceTamperRetains",()=>{var id=Id();var made=Materialized("OpenAI",id,response);Need(!made.Failure(),"Genuine history");var path=(string)Get(made.GetResult(),"SourcePath");File.AppendAllText(path,"x");var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));Failure(Finalized("OpenAI",id));Need(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))==hash,"Tamper retained");});
        Check("Finalize.UnexpectedChildRetains",()=>{var id=Id();var made=Materialized("OpenAI",id,response);Need(!made.Failure(),"Genuine history");var extra=Path.Combine(Path.GetDirectoryName((string)Get(made.GetResult(),"SourcePath")),"unrelated.txt");File.WriteAllText(extra,"keep");Failure(Finalized("OpenAI",id));Need(File.ReadAllText(extra)=="keep","Unexpected child retained");});
        Check("Finalize.FailedInspectionGenuineStage",()=>{var id=Id();Failure(Materialized("OpenAI",id,new{data=new[]{new{b64_json=Convert.ToBase64String(new byte[]{0,1,2,3,4,5,6,7})}}}));var s=Finalized("OpenAI",id);Need(!s.Failure()&&Get(s.GetResult(),"TestResult") is true,"Genuine failed stage cleanup");});
        Check("Ownership.LiveMutexRefusal",()=>{var id=Id();var name="Local\\STImageGen-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context.ContentRoot+'\x1f'+id+'\x1f'+"OpenAI")));using var held=new HeldMutex(name);Failure(Materialized("OpenAI",id,response));Need(!File.Exists(Path.Combine(resource,"meta",$"st-image-gen-{id}-OpenAI.json")),"Live owner prevents reservation");});
        Check("Ownership.WrongContentRootRefusal",()=>{var id=Id();Environment.SetEnvironmentVariable("STTestContentRoot",resource);try{Failure(Materialized("OpenAI",id,response));Need(!File.Exists(Path.Combine(resource,"meta",$"st-image-gen-{id}-OpenAI.json")),"Wrong root no reservation");}finally{Environment.SetEnvironmentVariable("STTestContentRoot",TrustedContent);}});
        Check("NativeProviderAndSentinel",()=>{var instance=core.GetRegistration("Storage.LocalMedia").Instance;Need(instance?.GetType().FullName=="SovereignTrust.Foundation.Classes.Adapters.Storage.Storage_EmbeddedFileSystem"&&File.ReadAllText(Path.Combine(resource,"sentinel.txt"))=="unrelated native sentinel","Real provider and sibling sentinel");});
    }
    sealed class HeldMutex:IDisposable
    {
        readonly ManualResetEventSlim ready=new(),release=new();readonly Thread thread;Exception error;
        public HeldMutex(string name){thread=new Thread(()=>{try{using var mutex=new Mutex(false,name);if(!mutex.WaitOne(0))throw new Exception("Fixture mutex already owned");ready.Set();try{if(!release.Wait(TimeSpan.FromSeconds(10)))throw new Exception("Fixture lease bound elapsed");}finally{mutex.ReleaseMutex();}}catch(Exception e){error=e;ready.Set();}}){IsBackground=true};thread.Start();if(!ready.Wait(TimeSpan.FromSeconds(2))||error!=null)throw new Exception("Fixture owned CLR mutex unavailable",error);}
        public void Dispose(){release.Set();if(!thread.Join(2000))throw new Exception("Owned CLR mutex thread did not close");ready.Dispose();release.Dispose();if(error!=null)throw error;}
    }
}

partial class Cases
{
    static void OwnedCorrection(string resource)
    {
        Need(Path.GetFullPath(resource).StartsWith("C:\\GitHub\\.st-w5a-",StringComparison.Ordinal)&&!Directory.Exists(resource),"Fresh owned root");
        foreach(var part in new[]{"media","media/test","meta","config"})Directory.CreateDirectory(Path.Combine(resource,part));
        File.WriteAllText(Path.Combine(resource,"sentinel.txt"),"unrelated native sentinel");
        Environment.SetEnvironmentVariable("STTestContentRoot",TrustedContent);Environment.SetEnvironmentVariable("STTestMediaRoot",Path.Combine(resource,"media"));Environment.SetEnvironmentVariable("STTestMetaRoot",Path.Combine(resource,"meta"));
        var context=MediaOwnershipContext.FromMediaModuleDirectory(OriginalMediaModule);Media=new MediaOperations(Process,Magick,context);
        Func<string,Type> types=name=>typeof(Conductor).Assembly.GetType("SovereignTrust.Foundation.Classes.Adapters.Condenser."+name)??typeof(Conductor).Assembly.GetType("SovereignTrust.Foundation.Classes.Adapters.Token."+name);
        var core=new Conductor{BusinessModuleName="SovereignTrust.Foundation",MetadataConverter=value=>(IDictionary)value};
        core.InitializeMappedAdapters(types,null,(configuration,owner)=>{var hydrated=Signal.Start("Direct.ConfigurationHydration",owner);hydrated.SetResult(V.Clone(configuration));return hydrated;});
        using(var app=JsonDocument.Parse(File.ReadAllText(Path.Combine(TrustedContent,"config/STTestApp.json")))){
            var selected=app.RootElement.GetProperty("Agents").EnumerateArray().Single(a=>a.GetProperty("Name").GetString()=="st-test").GetProperty("Roles").EnumerateArray().Single(r=>r.GetProperty("Name").GetString()=="STIntegrationTest").GetProperty("Adapters").EnumerateArray().Single(a=>a.GetProperty("Name").GetString()=="LocalMedia");
            var jacket=(IDictionary)V.Parse(selected.GetRawText());jacket["Routes"]=new[]{D("Key","primary","Address",Path.Combine(resource,"media"))};Need(!core.Fab.Register(jacket,Conduction,true,false).Failure(),"Actual Core registration");
        }
        var calls=new System.Collections.Generic.List<(string Activity,bool? Result)>();
        Process.Other=(slot,activity,c,p,i)=>{var s=core.InvokeFamily("Storage","LocalMedia",activity,c,p,i);calls.Add((activity,s.HasResult()&&s.GetResult() is bool b?b:null));return s;};
        using var fixture=JsonDocument.Parse(File.ReadAllText(Path.Combine(TrustedContent,"fixtures/intelligence/image-generation-dispatch-cases.json")));
        string encoded=fixture.RootElement.GetProperty("ParsedSendResult").GetProperty("data")[0].GetProperty("b64_json").GetString();
        object good=new{data=new[]{new{b64_json=encoded}}};
        object Dict(bool ordinal,string dataName,string b64Name,string url=null){var comparer=ordinal?StringComparer.Ordinal:StringComparer.OrdinalIgnoreCase;var entry=new Hashtable(comparer){{b64Name,encoded}};if(url!=null)entry.Add(url,null);return new Hashtable(comparer){{dataName,new object[]{entry}}};}
        var receipts=new System.Collections.Generic.List<(string Id,object Value,bool Valid)>{
            ("R03.Ordinal.Exact",Dict(true,"data","b64_json"),true),("R03.Ordinal.DATA",Dict(true,"DATA","b64_json"),false),("R03.Ordinal.B64",Dict(true,"data","B64_JSON"),false),("R03.Ordinal.URL",Dict(true,"data","b64_json","URL"),true),
            ("R03.IgnoreCase.DATA_B64",Dict(false,"DATA","B64_JSON"),true),("R03.IgnoreCase.URL",Dict(false,"data","b64_json","URL"),false),
            ("R03.Ordered.Ordinal.DATA",new System.Collections.Specialized.OrderedDictionary(StringComparer.Ordinal){{"DATA",new object[]{new Hashtable(StringComparer.Ordinal){{"b64_json",encoded}}}}},false),
            ("R03.Object.Uppercase",new{DATA=new[]{new{B64_JSON=encoded}}},true),
            ("R04.Data.Missing",new{},false),("R04.Data.NonArray",new{data=new{b64_json=encoded}},false),("R04.Data.Empty",new{data=Array.Empty<object>()},false),("R04.Data.Two",new{data=new[]{new{b64_json=encoded},new{b64_json=encoded}}},false),
            ("R04.Item.Null",new{data=new object[]{null}},false),("R04.Item.String",new{data=new object[]{"not an object"}},false),("R04.Item.Array",new{data=new object[]{new object[]{new{b64_json=encoded}}}},false),
            ("R04.B64.Missing",new{data=new[]{new{}}},false),("R04.B64.Null",new{data=new[]{new{b64_json=(object)null}}},false),("R04.B64.Empty",new{data=new[]{new{b64_json=""}}},false),("R04.B64.Whitespace",new{data=new[]{new{b64_json="    "}}},false),
            ("R04.B64.NonString",new{data=new[]{new{b64_json=42}}},false),("R04.B64.Invalid",new{data=new[]{new{b64_json="%%%="}}},false),("R04.B64.Oversize",new{data=new[]{new{b64_json=new string('A',8*1024*1024+4)}}},false),("R04.Url.Null",new{data=new[]{new{b64_json=encoded,url=(object)null}}},false)
        };
        var paired=new System.Collections.Generic.List<object>();
        foreach(var test in receipts)Check(test.Id,()=>{
            var id=Id();var held=test.Value;var count=held is IDictionary dict?dict.Count:-1;var s=Materialized("OpenAI",id,held);var manifest=Path.Combine(resource,"meta",$"st-image-gen-{id}-OpenAI.json");
            Need(ReferenceEquals(held,test.Value)&&(held is not IDictionary dictionary||dictionary.Count==count),"Input reference/count unchanged");
            Need(test.Valid?!s.Failure()&&s.HasResult()&&Convert.ToInt64(Get(s.GetResult(),"ByteLength"))==296&&File.Exists(manifest):s.Failure()&&!s.HasResult()&&!File.Exists(manifest),"Source-paired receipt semantics");
            paired.Add(new{test.Id,ExpectedValid=test.Valid,Failure=s.Failure(),HasResult=s.HasResult(),ManifestExists=File.Exists(manifest),ReceiptType=held.GetType().FullName});
        });
        File.WriteAllText(P("paired.json"),JsonSerializer.Serialize(paired));
        foreach(var kind in new[]{"Truncated","MissingField","ExtraField","RunId","Nonce","State","ByteLength","Hash","SourcePath","StagePath","MediaRoot"})Check("R04.Manifest."+kind,()=>{
            var id=Id();var made=Materialized("OpenAI",id,good);Need(!made.Failure()&&made.HasResult(),"Real prior materialization");var path=(string)Get(made.GetResult(),"ManifestPath");var source=(string)Get(made.GetResult(),"SourcePath");var m=(IDictionary)V.Parse(File.ReadAllText(path));
            switch(kind){case "MissingField":m.Remove("Nonce");break;case "ExtraField":m.Add("Extra","unowned");break;case "RunId":m["RunId"]="different";break;case "Nonce":m["Nonce"]="BAD";break;case "State":m["State"]="Complete";break;case "ByteLength":m["ExpectedByteLength"]=0;break;case "Hash":m["ExpectedSha256"]="BAD";break;case "SourcePath":m["SourcePath"]=Path.Combine(resource,"outside.png");break;case "StagePath":m["StagePath"]=Path.Combine(resource,"outside.stage.png");break;case "MediaRoot":m["MediaRoot"]=resource;break;}
            File.WriteAllText(path,kind=="Truncated"?"{\"SchemaVersion\":":V.Json(m));var beforeManifest=Hash(path);var beforeSource=Hash(source);int before=calls.Count;var result=Finalized("OpenAI",id);
            Need(result.Failure()&&!result.HasResult()&&calls.Count==before&&Hash(path)==beforeManifest&&Hash(source)==beforeSource,"Invalid manifest refuses/preserves before cleanup");
        });
        foreach(var point in new[]{"AfterManifest","AfterPartialStage"})Check("R04.Checkpoint."+point,()=>{
            var id=Id();object first=null;bool same=true;var points=new System.Collections.Generic.List<string>();
            Action<string,object> callback=(at,owner)=>{points.Add(at);if(owner!=null){if(first==null)first=owner;else same&=ReferenceEquals(first,owner);}if(at==point)throw new InvalidOperationException("OwnedCheckpoint:"+point);};
            var held=Media;try{Media=new MediaOperations(Process,Magick,MediaOwnershipContext.FromMediaModuleDirectory(OriginalMediaModule,callback));Failure(Materialized("OpenAI",id,good));}finally{Media=held;}
            var path=Path.Combine(resource,"meta",$"st-image-gen-{id}-OpenAI.json");var m=V.Parse(File.ReadAllText(path));var stage=(string)Get(m,"StagePath");var source=(string)Get(m,"SourcePath");var hash=Hash(path);Need(same&&points.Contains(point),"Same source point/case identity");
            Need(point=="AfterManifest"?!File.Exists(stage)&&!File.Exists(source):File.Exists(stage)&&new FileInfo(stage).Length>0&&new FileInfo(stage).Length<296&&!File.Exists(source),"Retained checkpoint state before finalization");
            var name="Local\\STImageGen-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context.ContentRoot+'\x1f'+id+'\x1f'+"OpenAI")));using(var mutex=new Mutex(false,name)){Need(mutex.WaitOne(0),"Released mutex");mutex.ReleaseMutex();}
            int before=calls.Count;var done=Finalized("OpenAI",id);Need(!done.Failure()&&done.HasResult()&&Get(done.GetResult(),"TestResult") is true&&Get(done.GetResult(),"Exists") is false&&!File.Exists(stage)&&!File.Exists(source)&&!Directory.Exists(Path.GetDirectoryName(source))&&Hash(path)==hash,"Authoritative cleanup/immutable manifest");
            if(point=="AfterPartialStage")Need(calls.Count==before+2&&calls[before]==("Delete",true)&&calls[before+1]==("Exists",false),"Actual mapped Boolean cleanup");
            File.WriteAllText(P("checkpoint-"+point+".json"),JsonSerializer.Serialize(new{Point=point,Observed=points,SameCase=same,ManifestHash=hash,RetainedManifest=true}));
        });
        Check("NativeProviderAndSentinel",()=>Need(core.GetRegistration("Storage.LocalMedia").Instance.GetType().FullName=="SovereignTrust.Foundation.Classes.Adapters.Storage.Storage_EmbeddedFileSystem"&&File.ReadAllText(Path.Combine(resource,"sentinel.txt"))=="unrelated native sentinel","Real provider and sentinel"));
    }
    static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
