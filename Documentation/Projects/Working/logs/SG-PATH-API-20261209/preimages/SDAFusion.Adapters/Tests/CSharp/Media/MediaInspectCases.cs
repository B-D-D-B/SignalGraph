using System;
using System.IO;
using System.Collections;
partial class Cases
{
    internal static object Trusted(int bytes=8388608,int pixels=4194304,int samples=64,int timeout=5000)=>D("InspectMaxInputBytes",bytes,"InspectMaxDecodedPixels",pixels,"InspectMaxSamples",samples,"InspectTimeoutMilliseconds",timeout);
    static void Inspect(){var source=P("inspect.png");Process.Tool("-size","2x2","xc:red",source);var trusted=Trusted();
        Check("Inspect.Metadata",()=>{var s=Call("Inspect.Metadata","Inspect",D("InputFullPath",source),trusted);Need(!s.Failure()&&s.HasResult(),"Inspect metadata successful");var result=s.GetResult();Need(Get(result,"ByteLength") is long l&&l==new FileInfo(source).Length&&Get(result,"Sha256").Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source))))&&Process.Calls.Count==0,"Metadata type/hash/no child");});
        Check("Inspect.Decode.Sample",()=>{var s=Call("Inspect.Decode.Sample","Inspect",D("InputFullPath",source,"DecodePixels",true,"SamplePoints",new object[]{D("X",0,"Y",0)}),trusted);Need(!s.Failure()&&s.HasResult(),"Decode successful");var r=s.GetResult();var sample=((Array)Get(r,"Samples")).GetValue(0);Need((int)Get(r,"Width")==2&&(int)Get(sample,"R")==255&&(int)Get(sample,"A")==255,"Fixed native red RGBA");});
        foreach(var entry in new[]{("DecodeString",D("InputFullPath",source,"DecodePixels","true")),("PointBounds",D("InputFullPath",source,"DecodePixels",true,"SamplePoints",new[]{D("X",5,"Y",0)})),("PointScalar",D("InputFullPath",source,"DecodePixels",true,"SamplePoints",D("X",0,"Y",0)))})Check("Inspect."+entry.Item1,()=>Failure(Call("Inspect."+entry.Item1,"Inspect",entry.Item2,trusted)));
        Check("Inspect.BadSignature",()=>{var path=P("bad.png");File.WriteAllBytes(path,new byte[]{0,1,2,3,4,5,6,7});Failure(Call("Inspect.BadSignature","Inspect",D("InputFullPath",path,"DecodePixels",true),trusted));});
        Check("Inspect.PixelLimit",()=>Failure(Call("Inspect.PixelLimit","Inspect",D("InputFullPath",source,"DecodePixels",true),Trusted(pixels:1))));
        Check("Inspect.SampleLimit",()=>Failure(Call("Inspect.SampleLimit","Inspect",D("InputFullPath",source,"DecodePixels",true,"SamplePoints",new[]{D("X",0,"Y",0),D("X",1,"Y",1)}),Trusted(samples:1))));
        Check("Inspect.Multiframe",()=>{var path=P("multi.gif");Process.Tool(source,source,path);Failure(Call("Inspect.Multiframe","Inspect",D("InputFullPath",path,"DecodePixels",true),trusted));});
        foreach(var mode in new[]{"Oversize","Timeout","SharedDeadline","ChangedFile"})Check("Inspect.Fault."+mode,()=>{Process.Mode=mode;Environment.SetEnvironmentVariable("MEDIA_SHIM_INSPECT",mode);Environment.SetEnvironmentVariable("MEDIA_SHIM_INPUT_PATH",source);Failure(Call("Inspect.Fault."+mode,"Inspect",D("InputFullPath",source,"DecodePixels",true),Trusted(timeout:mode=="Timeout"?1000:5000)));Process.Mode="";Environment.SetEnvironmentVariable("MEDIA_SHIM_INSPECT",null);Environment.SetEnvironmentVariable("MEDIA_SHIM_INPUT_PATH",null);});
    }
}
