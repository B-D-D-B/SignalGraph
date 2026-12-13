using System;
using System.IO;
using SignalGraph;
using SDAFusion.Adapters.Media;
partial class Cases
{
    static void Adapter(){var adapter=new MediaAdapter(Process,Magick);var trusted=Trusted();var config=D("Config",trusted);
        Check("Class.Construct.Identity",()=>{var s=adapter.Construct(config);Need(!s.Failure()&&ReferenceEquals(((Signal)adapter.Signal.GetJacket()).GetResult(),config),"Construct exact config reference");});
        Check("Class.NullConstruct",()=>Failure(new MediaAdapter(Process,Magick).Construct(null)));
        Check("Class.Unknown.SourceOutcome",()=>{var plan=D("Path","@.Body","Config",D());var s=adapter.Invoke("Media","Unknown",Conduction,plan,Item);Observe("Class.Unknown.SourceOutcome",s,plan);Failure(s);Need(System.Linq.Enumerable.Any(s.Entries,e=>e.Message.Contains("null-valued expression")),"Source null-result caught Critical message");});
        Check("Class.Inspect.TrustedLimits",()=>{var path=P("class.png");Process.Tool("-size","2x2","xc:red",path);var cfg=D("InputFullPath",path);var plan=D("Path","@.Body","Config",cfg);var s=adapter.Invoke("Media","Inspect",Conduction,plan,Item);Observe("Class.Inspect.TrustedLimits",s,plan);Need(!s.Failure()&&s.HasResult()&&ReferenceEquals(Get(plan,"Config"),cfg)&&cfg.Count==1,"Original plan identity/no config mutation");});
        Check("Class.Raster.ConfigAppend",()=>{var cfg=D("Config",D("TargetWidth",1));var other=new MediaAdapter(Process,Magick);Need(!other.Construct(cfg).Failure(),"Construct raster config");var path=P("class-source.png");Process.Tool("-size","2x2","xc:red",path);var planConfig=D("InputFullPath",path,"OutputFullPath",P("class-resize.png"));var plan=D("Path","@.Body","Config",planConfig);var s=other.Invoke("Media","Resize",Conduction,plan,Item);Observe("Class.Raster.ConfigAppend",s,plan);SuccessBool(s,true);Need(planConfig.Count==2&&!planConfig.ContainsKey("TargetWidth"),"Clone leaves original untouched");});
        foreach(var activity in new[]{"MaterializeGeneratedImage","FinalizeGeneratedImage"})Check("Class.Unsupported."+activity,()=>{Process.Calls.Clear();Failure(adapter.Invoke("Media",activity,Conduction,D("Path","@.Body","Config",D()),Item));Need(Process.Calls.Count==0,"No process/storage dispatch for unimplemented ownership capability");});
    }
}
