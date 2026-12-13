using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using SignalGraph;
using SDAFusion.Adapters.Media;
using V = SignalGraph.ValueData;
partial class Cases
{
    internal static string Root,Magick;internal static string SourceRepositoryRoot;internal static ProcessFixture Process;internal static MediaOperations Media;internal static Signal Conduction=Signal.Start("Media.Direct.Conduction"),Item=Signal.Start("Media.Direct.Item");
    internal static List<object> Checks=new(),Observations=new();internal static int Failed;
    internal static Dictionary<string,object> D(params object[] pairs){var d=new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase);for(int i=0;i<pairs.Length;i+=2)d.Add((string)pairs[i],pairs[i+1]);return d;}
    internal static object Get(object host,string key)=>Paths.TryMember(host,key,out var value)?value:null;
    internal static string P(string name)=>Path.Combine(Root,name);
    internal static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    internal static void Check(string id,Action body){try{body();Checks.Add(new{Id=id,Pass=true});}catch(Exception e){Failed++;Checks.Add(new{Id=id,Pass=false,Error=e.ToString()});Console.WriteLine("FAIL "+id+" "+e.Message);}File.WriteAllText(P("checks.json"),JsonSerializer.Serialize(Checks,new JsonSerializerOptions{WriteIndented=true}));}
    internal static Signal Observe(string id,Signal signal,object plan){Observations.Add(new{Id=id,Failure=signal.Failure(),Success=signal.Success(),HasResult=signal.HasResult(),ResultType=signal.HasResult()?signal.GetResult()?.GetType().FullName:null,Result=signal.HasResult()?signal.GetResult():null,PlanType=plan.GetType().FullName,Entries=signal.Entries.Select(e=>new{e.Level,e.Message,ExceptionType=e.Exception?.GetType().FullName}).ToArray(),Calls=Process.Calls.ToArray()});File.WriteAllText(P("observations.json"),JsonSerializer.Serialize(Observations,new JsonSerializerOptions{WriteIndented=true}));return signal;}
    internal static Signal Call(string id,string activity,object config,object trusted=null){var plan=D("Path","@.Body","Config",config);Process.Calls.Clear();var s=activity switch{"Resize"=>Media.Resize(Conduction,Item,"@.Body",plan),"Overlay"=>Media.Overlay(Conduction,Item,"@.Body",plan),"Inspect"=>Media.Inspect(Conduction,Item,plan,trusted),"Vision"=>Media.ValidateVisionSelection(Conduction,Item,plan),_=>throw new Exception("Unknown direct fixture")};return Observe(id,s,plan);}
    internal static void SuccessBool(Signal s,bool value){Need(!s.Failure()&&s.HasResult()&&s.GetResult() is bool b&&b==value,"Successful native Boolean "+value);}
    internal static void Failure(Signal s){Need(s.Failure()&&!s.HasResult(),"Critical/no result required");}
    static int Main(string[] args){SourceRepositoryRoot=args.Length>4?Path.GetFullPath(args[4]):Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../.."));Root=Path.GetFullPath(args[1]);Magick=args[2];Directory.CreateDirectory(Root);Item.CreateGraph();Process=new ProcessFixture(Magick,Path.Combine(SourceRepositoryRoot,"Tests/Fixtures/MediaMagickShim.ps1"));Media=new MediaOperations(Process,Magick);
        switch(args[0]){case "Adoption":AdoptionReceipt();break;case "Raster":Raster();break;case "InspectVisionClass":Inspect();Vision();Adapter();break;case "ProcessStageFaults":Faults();break;case "R01R02":Correction();break;case "OwnedGeneration":OwnedGeneration(args[3]);break;case "R03R04":OwnedCorrection(args[3]);break;default:throw new Exception("Unknown group");}
        Check("NoSMAEngineDependency",()=>Need(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name=="System.Management.Automation"),"Direct native must not load SMA"));
        var assemblies=AppDomain.CurrentDomain.GetAssemblies().Where(a=>new[]{"SDAFusion.Adapters","SovereignTrust.Foundation","SignalGraph","Newtonsoft.Json","Microsoft.Extensions.Logging.Abstractions"}.Contains(a.GetName().Name)).Select(a=>new{Name=a.FullName,Path=a.Location,Sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(a.Location))),ALC=AssemblyLoadContext.GetLoadContext(a).Name}).ToArray();File.WriteAllText(P("result.json"),JsonSerializer.Serialize(new{Group=args[0],Pass=Checks.Count-Failed,Fail=Failed,Total=Checks.Count,Checks,Assemblies=assemblies,ProviderCalls=0},new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(args[0]+" "+(Checks.Count-Failed)+"/"+Failed+"/"+Checks.Count);return Failed==0?0:1;
    }
}
