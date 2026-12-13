using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SDAFusion.Adapters.Axiom;
using SignalGraph;
using V = SignalGraph.ValueData;
public static partial class Program
{
 static string axiomSourceRoot,axiomMedia,axiomStage;
 public static void SetAxiomPaths(string source,string media,string stage){axiomSourceRoot=source;axiomMedia=media;axiomStage=stage;}
 static void AxiomCases(){
  axiomSourceRoot=(string)DomainFixture.ReadJson(Path.Combine(run,"source-axiom/result.json"))["OwnedRoot"];axiomMedia=Path.Combine(owned,"Media");axiomStage=Path.Combine(owned,"Staging");Directory.CreateDirectory(axiomMedia);Directory.CreateDirectory(axiomStage);
  var roots=DomainFixture.Map("Media",axiomMedia,"Staging",axiomStage);var adapter=new AxiomArtistsAdapter();var constructed=adapter.Construct(DomainFixture.Map("Config",DomainFixture.Map("Roots",roots)));
  Check("Construct.AbsoluteRoots",()=>Need(!constructed.Failure()&&!constructed.HasResult()&&ReferenceEquals(adapter.Roots,roots),"Actual registered roots/reference"));
  object decoded=null;
  foreach(var fact in SourceFacts("source-axiom")){
   var id=(string)fact["Id"];if(fact["Input"] is not JObject input||input.Count==0)continue;
   Check("Pair:"+id,()=>{
    var activity=id=="PrepareHierarchyNode.Existing"?"PrepareHierarchyNode":id=="InvalidCategory"?"PrepareContext":id=="DecodeInvalidBase64"?"DecodeJpeg":id;
    var data=DomainFixture.Plain(input);
    if(id=="InspectSavedImage"){Need(decoded!=null,"Native stage prerequisite");var path=V.String(decoded,"StageImage.Path");var filename=V.String(decoded,"Context.FileName");File.Copy(path,Path.Combine(axiomMedia,filename),false);}
    var result=adapter.Invoke("AxiomArtists",activity,null,DomainFixture.Map("Config",data),null);
    Facts.Add(new{Id=id,Failure=result.Failure(),HasResult=result.HasResult(),Result=result.GetResult(),Critical=result.Entries.Where(e=>e.Level=="Critical").Select(e=>e.Message).ToArray()});Flush();Flags(fact,result);
    if(result.HasResult())AxiomValue(fact["Result"],DomainFixture.Json(result.GetResult()),id);
    if(id=="DecodeJpeg"&&!result.Failure())decoded=result.GetResult();
   });
  }
  foreach(var fact in SourceFacts("source-axiom").Where(x=>(string)x["Id"] is "unknown" or "preparecontext"))Check("Pair:"+(string)fact["Id"],()=>{var op=adapter.Invoke("x",(string)fact["Id"],null,DomainFixture.Map("Config",DomainFixture.Map()),null);Flags(fact,op);});
  foreach(var fact in SourceFacts("source-controls")){
   var id=(string)fact["Id"];var activity=id.StartsWith("Frame.")?"SelectFrame":id.StartsWith("State.")?"PrepareArtifactState":id.StartsWith("Response.")?"ParseCreationResponse":id=="Stage.SourceCollision"?"DecodeJpeg":null;
   if(activity==null||fact["Input"] is not JObject input)continue;
   Check("ControlPair:"+id,()=>{
    object data=DomainFixture.Plain(input);
    if(id=="State.UnknownTextOutcome"){
     // The source case used this immutable earlier snapshot before a later duplicate-category mutation.
     var original=SourceFacts("source-axiom").Single(x=>(string)x["Id"]=="PrepareArtifactState")["Result"];
     var state=DomainFixture.Plain(original["State"]);Paths.WriteMember(state,"TextStatus","Reserved");data=DomainFixture.Map("Context",DomainFixture.Plain(original["Context"]),"State",state,"Profile",DomainFixture.Plain(original["Profile"]),"Artifacts",DomainFixture.Plain(original["Artifacts"]));
    }
    if(id=="Stage.SourceCollision"){
     var response=Paths.Read(data,"Response");var bytes=Convert.FromBase64String(V.String(V.Items(Paths.Read(response,"data"))[0],"b64_json"));var hash=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();var path=Path.Combine(axiomStage,"."+V.String(data,"Work.Context.Stem")+"."+hash.Substring(0,12)+".source");File.WriteAllBytes(path,new byte[]{1,2,3});
    }
    var result=adapter.Invoke("AxiomArtists",activity,null,DomainFixture.Map("Config",data),null);Facts.Add(new{Id=id,Failure=result.Failure(),HasResult=result.HasResult(),Result=result.GetResult(),Critical=result.Entries.Where(e=>e.Level=="Critical").Select(e=>e.Message).ToArray()});Flush();Flags(fact,result);if(result.HasResult())AxiomValue(fact["Result"],DomainFixture.Json(result.GetResult()),id);
   });
  }
  Check("Construct.RelativeRefusal",()=>{var a=new AxiomArtistsAdapter();var result=a.Construct(DomainFixture.Map("Config",DomainFixture.Map("Roots",DomainFixture.Map("Media","relative","Staging",axiomStage))));Need(result.Failure()&&!result.HasResult(),"Source relative root refusal");});
 }
 public static void AxiomValue(JToken expected,JToken actual,string location){
  if(expected is JObject o){Need(actual is JObject,"Object:"+location);var a=(JObject)actual;Need(o.Count==a.Count,"Fields:"+location);foreach(var p in o.Properties()){Need(a.TryGetValue(p.Name,StringComparison.Ordinal,out var value),"Field:"+p.Name);if(p.Name=="Path"&&p.Value.Type==JTokenType.String&&value.Type==JTokenType.String&&OwnedPathEquivalent((string)p.Value,(string)value)){continue;}AxiomValue(p.Value,value,location+"."+p.Name);}return;}
  if(expected is JArray list){Need(actual is JArray arr&&arr.Count==list.Count,"Array:"+location);for(int i=0;i<list.Count;i++)AxiomValue(list[i],actual[i],location+"["+i+"]");return;}
  EqualValue(expected,actual,location);
 }
 static bool OwnedPathEquivalent(string source,string current){
  foreach(var role in new[]{"Media","Staging"}){
   var sourceRoot=Path.GetFullPath(Path.Combine(axiomSourceRoot,role))+Path.DirectorySeparatorChar;var currentRoot=Path.GetFullPath(role=="Media"?axiomMedia:axiomStage)+Path.DirectorySeparatorChar;
   var first=Path.GetFullPath(source);var second=Path.GetFullPath(current);if(!first.StartsWith(sourceRoot,StringComparison.OrdinalIgnoreCase)||!second.StartsWith(currentRoot,StringComparison.OrdinalIgnoreCase))continue;
   Need(Path.GetRelativePath(sourceRoot,first)==Path.GetRelativePath(currentRoot,second),"Exact owned path role/suffix");Need(File.Exists(first)&&File.Exists(second),"Owned path files present");
   Need(new FileInfo(first).Length==new FileInfo(second).Length&&SHA256.HashData(File.ReadAllBytes(first)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(second))),"Actual source/native path file bytes");return true;
  }return false;
 }
}

