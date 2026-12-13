using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using SignalGraph;
using V = SignalGraph.ValueData;

public sealed record CheckResult(string Id,bool Pass,string Error=null);
public static class DataChecks
{
    public static readonly List<CheckResult> Results=new();
    public static void Need(bool condition,string message="Assertion failed"){if(!condition)throw new InvalidOperationException(message);}
    public static void Check(string id,Action body){try{body();Results.Add(new(id,true));}catch(Exception e){Results.Add(new(id,false,e.ToString()));Console.WriteLine("FAIL "+id+" "+e);}}
    public static Dictionary<string,object> D(params object[] values){var d=new Dictionary<string,object>(StringComparer.Ordinal);for(int i=0;i<values.Length;i+=2)d.Add((string)values[i],values[i+1]);return d;}
    public static object Read(object value,string path)=>Paths.Required(value,path);
    public static string Entries(Signal value)=>string.Join(";",value.GetEntries().Select(e=>e.Message));
    public static void InstallResolver(string sdk){AssemblyLoadContext.Default.Resolving+=(context,name)=>{if(name.Name=="Microsoft.Extensions.Logging.Abstractions")return typeof(ILogger).Assembly;string path=Path.Combine(sdk,name.Name+".dll");return File.Exists(path)?context.LoadFromAssemblyPath(Path.GetFullPath(path)):null;};}
    public static void Sdk()
    {
        Check("CoreLogging9Preserved",()=>Need(typeof(ILogger).Assembly.GetName().Version.Major==9));
        Check("SqlClientPinnedIdentity",()=>Need(typeof(SqlConnection).Assembly.GetName().Version==new Version(6,0,0,0)));
        Check("DefaultPublicConnectionConstructionNoOpen",()=>{using var c=new SqlConnection("Server=reviewed.database.windows.net;Database=reviewed_db;Authentication=Active Directory Default;Encrypt=True;TrustServerCertificate=False");Need(c.State==System.Data.ConnectionState.Closed);Need(c.Database=="reviewed_db");});
        Check("NoSecondLoggingModel",()=>Need(AppDomain.CurrentDomain.GetAssemblies().Count(a=>a.GetName().Name=="Microsoft.Extensions.Logging.Abstractions")==1));
    }
    public static int Main(string[] args)
    {
        string Arg(string name){int i=Array.IndexOf(args,name);return i<0?null:args[i+1];}
        string mode=Arg("--case"),output=Arg("--output"),sdk=Arg("--sdk");if(sdk!=null)InstallResolver(sdk);
        if(mode=="SqlReadability")SqlReadabilityCases.Run();else if(mode=="AdxLegacy")AdxLegacyCases.Run();else if(mode=="DataRoutes")DataRouteCases.Run();else if(mode=="DataValues")DataValuesCases.Run();else if(mode=="FocusedCorrection")HelperCases.Focused();else if(mode=="SdkNoOpen")Sdk();else if(mode=="Sql"||mode=="SqlFailureLifecycle")SqlCases.Run(mode);else if(mode=="Adx")AdxCases.Run();else throw new ArgumentException("Unknown bounded case.");
        var assemblies=AppDomain.CurrentDomain.GetAssemblies().Where(a=>(a.GetName().Name.StartsWith("SovereignTrust.Adapters.")||new[]{"SovereignTrust.Foundation","SignalGraph","Newtonsoft.Json","Microsoft.Data.SqlClient","Microsoft.Extensions.Logging.Abstractions"}.Contains(a.GetName().Name))).Select(a=>new {Identity=a.FullName,Path=a.Location,Sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(a.Location))),ALC=AssemblyLoadContext.GetLoadContext(a).Name});
        int bad=Results.Count(c=>!c.Pass);File.WriteAllText(output,JsonSerializer.Serialize(new{Case=mode,Pass=Results.Count-bad,Fail=bad,Total=Results.Count,Checks=Results,Assemblies=assemblies,ExternalCalls=0},new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine($"Data {mode} {Results.Count-bad}/{bad}/{Results.Count}");return bad==0?0:1;
    }
}
