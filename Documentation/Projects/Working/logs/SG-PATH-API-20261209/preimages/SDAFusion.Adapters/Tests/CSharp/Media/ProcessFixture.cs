using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
sealed class ProcessFixture : IAdapterInvoker
{
    public readonly ProcessCondenser Core=new();public readonly List<object> Calls=new();public string Mode="";public System.Func<string,string,Signal,object,Signal,Signal> Other;readonly string executable,shim;
    public ProcessFixture(string executable,string shim){this.executable=executable;this.shim=Path.GetFullPath(shim);}
    public Signal Invoke(string slot,string activity,Signal conduction,object plan,Signal item){if(slot=="Storage.LocalMedia"&&Other!=null){var result=Other(slot,activity,conduction,plan,item);Calls.Add(new{Slot=slot,Activity=activity,Container=Cases.Get(plan,"Container"),Resource=Cases.Get(plan,"Resource"),HasResult=result.HasResult(),Result=result.HasResult()?result.GetResult():null,Entries=result.Entries.Select(e=>new{e.Level,e.Message}).ToArray()});return result;}if(slot!="Condenser.Process"||activity!="Run")throw new InvalidOperationException("DENY unexpected route");var cfg=Cases.Get(plan,"Config");var requested=(string[])Cases.Get(cfg,"Arguments");var actualPlan=plan;
        if(Mode!=""){var clone=Cases.D("Executable",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"PowerShell/7/pwsh.exe"),"Arguments",new[]{"-NoProfile","-File",shim}.Concat(requested).ToArray(),"TimeoutMilliseconds",Cases.Get(cfg,"TimeoutMilliseconds"),"MaximumOutputBytes",Cases.Get(cfg,"MaximumOutputBytes"),"MaximumErrorBytes",Cases.Get(cfg,"MaximumErrorBytes"));var input=Cases.Get(cfg,"InputBytes");if(input!=null)clone.Add("InputBytes",input);actualPlan=Cases.D("Config",clone);}
        var signal=Core.Invoke(slot,activity,conduction,actualPlan,item);Calls.Add(new{Executable=Cases.Get(cfg,"Executable"),Arguments=requested,InputHash=Cases.Get(cfg,"InputBytes") is byte[] inputBytes?Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(inputBytes)):null,Timeout=Cases.Get(cfg,"TimeoutMilliseconds"),OutputBound=Cases.Get(cfg,"MaximumOutputBytes"),Pid=Core.LastStartedProcessId,StartUtc=Core.LastStartedProcessUtc,ProcessFailed=signal.Failure(),ActualExitCode=signal.HasResult()?Cases.Get(signal.GetResult(),"ExitCode"):null,ConductionSame=object.ReferenceEquals(conduction,Cases.Conduction),ItemSame=object.ReferenceEquals(item,Cases.Item),FaultFixtureMode=Mode});return signal;
    }
    public object Tool(params string[] arguments){var r=Core.Run(Cases.D("Config",Cases.D("Executable",executable,"Arguments",arguments,"TimeoutMilliseconds",30000,"MaximumOutputBytes",1048576,"MaximumErrorBytes",65536)));Cases.Need((int)Cases.Get(r,"ExitCode")==0,"Fixture magick exit");return r;}
    public string Text(params string[] arguments)=>Encoding.UTF8.GetString((byte[])Cases.Get(Tool(arguments),"StandardOutputBytes"));
}
