using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using SDAFusion.Adapters.Token;
using SignalGraph;
using V = SignalGraph.ValueData;
public static partial class Program
{
 static void AdoptionCases(){
  var fixture=new DomainFixture();var adapter=fixture.Adapter();var config=DomainFixture.Map("Config",DomainFixture.Map("EntityType","Run"));
  Check("Adoption.ConstructIdentity",()=>{var r=adapter.Construct(config);Need(!r.Failure()&&!r.HasResult()&&ReferenceEquals(adapter.Signal.GetJacketResult(),config),"Exact native config");});
  Signal Call(string path)=>adapter.Invoke("SDA","Get",Signal.Start("Adoption"),DomainFixture.Map("Path",path,"Config",DomainFixture.Map()),DomainFixture.Item(DomainFixture.Map()));
  Check("Adoption.EntityLevel",()=>{var r=Call("SDA.EntityLevel.Agency");Need(!r.Failure()&&r.HasResult()&&r.GetResult() is int n&&n==1,"Agency integer level");});
  Check("Adoption.UnknownLevel",()=>{var r=Call("SDA.EntityLevel.Unknown");Need(!r.HasResult(),"Unknown has no result");});
  Check("Adoption.EnrollmentZero",()=>{var r=Call("SDA.Enrollment.Count");Need(!r.Failure()&&r.HasResult(),"Enrollment JSON result");var obj=JObject.Parse((string)r.GetResult());Need((int)obj["ArtifactCount"]==0,"Native zero property");});
  Check("Adoption.ClonePlanParents",()=>{var parent=new object();var phase=new object();var p=DomainFixture.Map("Plan",parent,"Phase",phase,"Config",DomainFixture.Map("Value",false));var copy=SovereignTrust.Foundation.Classes.Adapters.Condenser.MemoryCondenser.ClonePlan(p);Need(ReferenceEquals(Paths.Read(copy,"Plan"),parent)&&ReferenceEquals(Paths.Read(copy,"Phase"),phase)&&!ReferenceEquals(Paths.Read(copy,"Config"),p["Config"]),"Parent identity and Config isolation");});
  var data=typeof(TokenSdaAdapter).Assembly.GetType("SDAFusion.Adapters.Domain.D",true);object Invoke(string name,params object[] args)=>data.GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,args);
  Check("Adoption.DomainNullAndLiteral",()=>{var root=DomainFixture.Map("Rows[1]",false,"Rows[-1]",null);Need(Invoke("Get",root,"Rows[1]","fallback") is false&&Invoke("Get",root,"Rows[-1]","fallback")==null,"Domain raw path presence");});
  Check("Adoption.DomainDuplicateCaseRejected",()=>{bool rejected=false;try{Invoke("Parse","{\"Name\":1,\"name\":2}");}catch(TargetInvocationException e)when(e.InnerException is InvalidOperationException){rejected=true;}Need(rejected,"Domain comparer contract");});
  Check("Adoption.NoProviderCalls",()=>Need(fixture.Calls.Count==0,"Pure domain selection only"));
 }
 static void TokenCases(){
  var fixture=new DomainFixture();
  foreach(var lane in new[]{"source-tokenpure","source-tokenresource","source-tokenresource02","source-controls"}){
   fixture.Store.Clear();
   foreach(var fact in SourceFacts(lane)){
    var id=(string)fact["Id"];
    if(lane=="source-tokenresource"&&(id=="ID.Code"||id.StartsWith("RefTag.")))continue;
    if(fact["Failure"]==null||fact["Input"]?["Path"]==null){if(id=="Construct.Null")Check("Pair:"+id,()=>{var a=fixture.Adapter();var r=a.Construct(null);Flags(fact,r);});continue;}
    Check("Pair:"+id,()=>{
     if(id is "ID.Generate" or "ID.Code" or "RefTag.Custom")fixture.Store.Clear();
     var input=(JObject)fact["Input"];var path=(string)input["Path"];var config=DomainFixture.Plain(input["Config"]);var records=DomainFixture.Plain(input["Records"]);fixture.Mode=(string)input["Mode"]??"";
     fixture.Hydrated=id=="Context.CustomSeparator"?DomainFixture.Map("Sources",new[]{DomainFixture.Map("Label","","Path","a"),DomainFixture.Map("Label","L","Path","b")},"Separator","|"):id=="Context.EmptyText"?DomainFixture.Map("Sources",Array.Empty<object>(),"Separator",""):DomainFixture.Map("Sources",new[]{DomainFixture.Map("Label","L","Path","value")},"Separator","|");
     var adapter=fixture.Adapter();var jacket=DomainFixture.Map("Config",config);var constructed=adapter.Construct(jacket);Need(!constructed.Failure()&&!constructed.HasResult()&&ReferenceEquals(adapter.Signal.GetJacketResult(),jacket),"Construct exact config/noresult");
     var item=DomainFixture.Item(records);fixture.Calls.Clear();var plan=DomainFixture.Map("Name",id,"Path",path,"Config",DomainFixture.Map());var result=adapter.Invoke("SDA","Get",Signal.Start("Source.Context"),plan,item);
     Facts.Add(new{Id=id,Lane=lane,Failure=result.Failure(),HasResult=result.HasResult(),Kind=DomainFixture.Kind(result.GetResult()),Result=result.GetResult(),Critical=result.Entries.Where(e=>e.Level=="Critical").Select(e=>e.Message).ToArray(),Calls=fixture.Calls.ToArray(),SameConfig=ReferenceEquals(adapter.Signal.GetJacketResult(),jacket)});Flush();
     Flags(fact,result);if(result.HasResult())EqualValue(fact["Result"],DomainFixture.Json(result.GetResult()),id);
     if(fact["Calls"] is JArray expected){Need(expected.Count==fixture.Calls.Count,"Source callback count:"+id);var actual=(JArray)DomainFixture.Json(fixture.Calls.ToArray());for(int i=0;i<expected.Count;i++){foreach(var key in new[]{"Route","Slot","Activity","Adapter","Container","Resource","PlanName","StepNames","Content"})if(expected[i][key]!=null)EqualValue(expected[i][key],actual[i][key],id+".Call."+key);}}
     if(result.Failure())Need(result.Entries.Any(e=>e.Level=="Critical"),"Critical source failure retained");
    });
   }
  }
  Check("TypedMappedConstructor",()=>Need(typeof(TokenSdaAdapter).GetConstructor(new[]{typeof(SovereignTrust.Foundation.Classes.Adapters.MappedTokenAdapter)})!=null,"Public typed constructor"));
  Check("SourceClonedPlanParents",()=>{var parent=new object();var phase=new object();var p=DomainFixture.Map("Plan",parent,"Phase",phase,"Config",DomainFixture.Map("Original",true));var clone=SovereignTrust.Foundation.Classes.Adapters.Condenser.MemoryCondenser.ClonePlan(p);Need(ReferenceEquals(Paths.Read(clone,"Plan"),parent)&&ReferenceEquals(Paths.Read(clone,"Phase"),phase)&&!ReferenceEquals(Paths.Read(clone,"Config"),p["Config"]),"Parent refs and Config clone isolation");});
  foreach(var fact in SourceFacts("source-controls").Where(f=>((string)f["Id"]).StartsWith("Emoji."))){
   Check("Component:"+(string)fact["Id"],()=>{
    var type=typeof(TokenSdaAdapter).Assembly.GetType("SDAFusion.Adapters.Token.EmojiCombinatorics");var list=V.Items(DomainFixture.Plain(fact["Input"]["EmojiList"]));object result;
    if((string)fact["Id"]=="Emoji.FromSeed")result=type.GetMethod("FromSeed",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{0L,1,list,Array.Empty<object>(),true,true});
    else result=type.GetMethod("RandomSet",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{1,list,Array.Empty<object>(),true});
    var actual=DomainFixture.Json(result);foreach(var key in new[]{"IsNew","Id","CanonicalKey","Code","Ordinals","Indexes"})EqualValue(fact["Result"][key],actual[key],key);
   });
  }
 }
}

