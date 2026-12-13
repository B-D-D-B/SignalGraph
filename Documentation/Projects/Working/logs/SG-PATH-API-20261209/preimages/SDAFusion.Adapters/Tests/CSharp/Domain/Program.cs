using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SDAFusion.Adapters.Token;
public static partial class Program
{
 static readonly List<object> Checks=new();static readonly List<object> Facts=new();static int failures;static string output,run,owned;
 static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
 static string[] selectedCases;
 static void Check(string name,Action action){if(selectedCases!=null&&!selectedCases.Contains(name,StringComparer.Ordinal))return;try{action();Checks.Add(new{Id=name,Pass=true});}catch(Exception e){failures++;Checks.Add(new{Id=name,Pass=false,Error=e.ToString()});}File.WriteAllText(Path.Combine(output,"checks.json"),JsonConvert.SerializeObject(Checks,Formatting.Indented));}
 static void Flush()=>File.WriteAllText(Path.Combine(output,"observations.json"),JsonConvert.SerializeObject(Facts,Formatting.Indented));
 static int Main(string[] args){var family=args[0];selectedCases=args.Length>3?args[3].Split(','):null;run=Path.GetFullPath(args[1]);output=Path.GetFullPath(args[2]);owned=Path.Combine(output,"owned");Directory.CreateDirectory(output);Directory.CreateDirectory(owned);
  Check("NoSMA.NativeCore",()=>Need(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name=="System.Management.Automation"),"Direct native role must not load SMA"));
  if(family=="Adoption")AdoptionCases();else if(family=="Token")TokenCases();else if(family=="Axiom")AxiomCases();else throw new ArgumentException("Unknown family");
  var a=typeof(TokenSdaAdapter).Assembly;File.WriteAllText(Path.Combine(output,"result.json"),JsonConvert.SerializeObject(new{Family=family,Pass=Checks.Count-failures,Fail=failures,Total=Checks.Count,Checks,Native=new{Path=a.Location,Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location)))},ProviderCalls=0,OwnedRoot=owned},Formatting.Indented));Console.WriteLine(family+" "+(Checks.Count-failures)+"/"+failures+"/"+Checks.Count);return failures==0?0:1;
 }
 static IEnumerable<JObject> SourceFacts(string lane)=>DomainFixture.ReadJson(Path.Combine(run,lane,"result.json"))["Facts"].Cast<JObject>();
 public static void Flags(JObject expected,SignalGraph.Signal actual){Need((bool)expected["Failure"]==actual.Failure(),"Source Failure");Need((bool)expected["HasResult"]==actual.HasResult(),"Source HasResult/noresult");if(actual.HasResult())Need((string)expected["ResultKind"]==DomainFixture.Kind(actual.GetResult()),"Source scalar/string/array/object kind");}
 public static void EqualValue(JToken expected,JToken actual,string location=""){
  if(expected==null||expected.Type==JTokenType.Null){Need(actual==null||actual.Type==JTokenType.Null,"Null:"+location);return;}
  if(expected is JObject o){Need(actual is JObject,"Object:"+location);var a=(JObject)actual;Need(o.Count==a.Count,"Member count:"+location);foreach(var p in o.Properties()){Need(a.TryGetValue(p.Name,StringComparison.Ordinal,out var value),"Exact field:"+location+"."+p.Name);EqualValue(p.Value,value,location+"."+p.Name);}return;}
  if(expected is JArray list){Need(actual is JArray other&&list.Count==other.Count,"Array cardinality:"+location);for(int i=0;i<list.Count;i++)EqualValue(list[i],actual[i],location+"["+i+"]");return;}
  Need(JToken.DeepEquals(expected,actual),"Value:"+location+" expected="+expected.ToString(Formatting.None)+" actual="+actual?.ToString(Formatting.None));
 }
}

