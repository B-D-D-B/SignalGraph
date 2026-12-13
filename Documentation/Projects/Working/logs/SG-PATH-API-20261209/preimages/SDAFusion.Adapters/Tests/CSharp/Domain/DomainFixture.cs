using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SignalGraph;
using SDAFusion.Adapters.Token;
using V = SignalGraph.ValueData;
public sealed class DomainFixture
{
 public readonly List<object> Calls=new();public readonly Dictionary<string,object> Store=new();public string Mode="";public object Hydrated=Map("Sources",new[]{Map("Label","L","Path","value")},"Separator","|");
 public static Dictionary<string,object> Map(params object[] kv){var d=new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase);for(int i=0;i<kv.Length;i+=2)d[(string)kv[i]]=kv[i+1];return d;}
 public static object Get(object o,string path,object fallback=null)=>Paths.Read(o,path,fallback);
 public static object Plain(JToken t)=>t==null||t.Type==JTokenType.Null?null:V.Parse(t.ToString(Formatting.None));
 public static JObject ReadJson(string path){using var sr=File.OpenText(path);using var reader=new JsonTextReader(sr){DateParseHandling=DateParseHandling.None};return JObject.Load(reader);}
 public TokenSdaAdapter Adapter()=>new(null,Condenser,Mapped);
 public static Signal Item(object records){var item=Signal.Start("W7.Native.Item");item.CreateGraph();var graph=(Graph)item.GetPointer();foreach(var pair in V.Members(records))graph.RegisterResultAsSignal(pair.Key,pair.Value);return item;}
 public Signal Condenser(string slot,string activity,Signal conduction,object plan,Signal item){
  Calls.Add(Map("Route","Condenser","Slot",slot,"Activity",activity,"PlanName",Get(plan,"Name"),"StepNames",Get(plan,"Steps")==null?new object[]{null}:V.Items(Get(plan,"Steps")).Select(s=>Get(s,"Name")).ToArray()));
  if(slot=="Hydration"){var r=Signal.Start("Fixture.Hydration");if(Mode=="HydrationFailure")return r.LogCritical("owned fixture failure");r.SetResult(Hydrated);return r;}
  if(slot!="Memory"||activity!="Generate")throw new InvalidOperationException("DENY unexpected condenser route");
  foreach(var step in V.Items(Get(plan,"Steps"))){var adapter=V.Text(Get(step,"Adapter"));if(adapter!="Storage.Meta"&&adapter!="Storage.Content"||V.Text(Get(step,"Activity"))!="Read")throw new InvalidOperationException("DENY unexpected read");
   var key=V.Text(Get(step,"Container"))+"/"+V.Text(Get(step,"Resource"));Store.TryGetValue(key,out var doc);
   if(doc==null&&V.Truth(Get(step,"Config.Content"))){doc=Get(step,"Config.Content");if(doc is string s)doc=V.Parse(s);Store[key]=doc;}
   if(doc!=null&&V.Truth(Get(step,"Path")))doc=Get(doc,V.Text(Get(step,"Path")));
   if(doc!=null&&V.Truth(Get(step,"Key")))((Graph)item.GetPointer()).RegisterResultAsSignal(V.Text(Get(step,"Key")),doc);
  }return Signal.Start("Fixture.Memory");
 }
 public Signal Mapped(string adapter,string activity,Signal conduction,object plan,Signal item){
  if(adapter!="Storage.Meta"&&adapter!="Storage.Content")throw new InvalidOperationException("DENY unexpected mapped route");
  var key=V.Text(Get(plan,"Container"))+"/"+V.Text(Get(plan,"Resource"));var content=Get(plan,"Config.Content");Calls.Add(Map("Route","Mapped","Adapter",adapter,"Activity",activity,"Container",Get(plan,"Container"),"Resource",Get(plan,"Resource"),"Content",content));
  var op=Signal.Start("Fixture.Storage");if(Mode=="WriteFailure")return op.LogCritical("owned write failure");
  if(activity=="Write"){if(content is string s)content=V.Parse(s);Store[key]=content;}else if(activity=="Read"){Store.TryGetValue(key,out var value);op.SetResult(value);}else throw new InvalidOperationException("DENY unexpected activity");return op;
 }
 public static JToken Json(object value)=>JToken.Parse(V.Json(value));
 public static string Kind(object value)=>value==null?"Null":value is string?"String":value is bool?"Boolean":value is ValueType?"Scalar":value is Array?"Array":"Object";
}

