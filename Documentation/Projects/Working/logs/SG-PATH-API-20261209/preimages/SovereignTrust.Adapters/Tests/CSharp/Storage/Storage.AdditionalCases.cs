using System;
using System.IO;
using System.Linq;
using System.Collections;
using SignalGraph;
using SovereignTrust.Adapters.Storage;
using V = SignalGraph.ValueData;
using static Program;
public static class AdditionalCases
{
    static object D(params object[] pairs)=>V.Dictionary(pairs);
    static object G(object value,string path)=>Paths.Read(value,path);
    static void Good(Signal s)=>Need(s.Success(),string.Join(";",s.Entries.Select(e=>e.Message)));
    static void Bad(Signal s)=>Need(s.Failure(),"Expected failure");
    public static void Run(string root)
    {
        var local=new LocalFileSystemAdapter();
        foreach(var input in new[]{("empty","[]",0),("one","[1]",1),("many","[1,2]",2),("null","null",0),("singleton-null","[null]",0),("nested","[[1]]",3)})
            Check("Additional.Local.JSON."+input.Item1,()=>{var file=input.Item1+".json";File.WriteAllText(Path.Combine(root,file),input.Item2);var s=local.ReadObjectAsJson(root,file);Good(s);var v=s.GetResult(true);Need(s.HasResult()==(input.Item3!=0),"Result presence");if(input.Item3==0)Need(v==null,"No result value");if(input.Item3==1)Need(v is long l&&l==1,"Source singleton Int64");if(input.Item3==2)Need(v is object[] a&&a.Length==2&&a[0] is long&&Convert.ToInt64(a[1])==2,"Source many array");if(input.Item3==3)Need(v is object[] a&&a.Length==1&&a[0] is long,"Source nested singleton outer pipeline shape");});
        var dir=Path.Combine(root,"additional-list");Directory.CreateDirectory(dir);
        Check("Additional.Local.Class-list-cardinality",()=>{var empty=local.ListDirectoryObjects(dir);Good(empty);Need(!empty.HasResult(),"Empty list presence");File.WriteAllText(Path.Combine(dir,"visible-a.txt"),"PUBLIC");var one=local.ListDirectoryObjects(dir);Good(one);Need(one.GetResult(true) is string text&&text=="visible-a.txt","One string");File.WriteAllText(Path.Combine(dir,"visible-b.txt"),"PUBLIC");var many=local.ListDirectoryObjects(dir);Good(many);Need(many.GetResult(true) is object[] arr&&arr.Length==2,"Many source object[]");});
        Check("Additional.Local.Class-hidden-system-file-glob",()=>{var hidden=Path.Combine(dir,"hidden.txt");File.WriteAllText(hidden,"PUBLIC");File.SetAttributes(hidden,FileAttributes.Hidden);var system=Path.Combine(dir,"system.txt");File.WriteAllText(system,"PUBLIC");File.SetAttributes(system,FileAttributes.System);var hiddenDir=Path.Combine(dir,"hidden-dir");Directory.CreateDirectory(hiddenDir);File.SetAttributes(hiddenDir,FileAttributes.Hidden|FileAttributes.Directory);var systemDir=Path.Combine(dir,"system-dir");Directory.CreateDirectory(systemDir);File.SetAttributes(systemDir,FileAttributes.System|FileAttributes.Directory);var s=local.ListDirectoryObjects(dir);Good(s);var names=V.Items(s.GetResult(true)).Select(V.Text).ToArray();Need(names.SequenceEqual(new[]{"system-dir","system.txt","visible-a.txt","visible-b.txt"}),"Source noForce includes System-only/excludes Hidden and directory-first name order");foreach(var pattern in new[]{"visible-*.txt","visible-?.txt","visible-[ab].txt"}){var list=local.ListDirectoryObjects(Path.Combine(dir,pattern));Good(list);Need(V.Items(list.GetResult(true)).Select(V.Text).SequenceEqual(new[]{"visible-a.txt","visible-b.txt"}),"Wildcard source match");}var file=local.ListDirectoryObjects(Path.Combine(dir,"visible-a.txt"));Good(file);Need((string)file.GetResult(true)=="visible-a.txt","Existing file source success");File.WriteAllText(Path.Combine(dir,"[literal].txt"),"PUBLIC");var escaped=local.ListDirectoryObjects(Path.Combine(dir,"`[literal`].txt"));Good(escaped);Need((string)escaped.GetResult(true)=="[literal].txt","Backtick literal");Bad(local.ListDirectoryObjects(Path.Combine(dir,"no-*.txt")));Bad(local.ListDirectoryObjects(Path.Combine(dir,"[a")));});
        var rt=new FixtureRuntime();var blob=new AzureStorageAccountAdapter(rt.Mapped);Good(blob.Construct(D("Addresses",new object[]{"https://storage.invalid"},"Resource","test")));
        foreach(var failWrite in new[]{false,true})
            Check("Additional.Blob.SaveIfNew."+failWrite,()=>{rt.Rest.Calls.Clear();var config=D("VirtualPath","new.txt","Content",false,"SaveIfNew",true);var plan=D("Config",config);var before=V.Json(plan);var n=0;rt.Rest.Reply=_=>{n++;return n==1||failWrite?Signal.Start("SyntheticFailure").LogMessage("Critical","PUBLIC missing/write failure"):"ok";};var s=blob.Invoke("Test","Read",rt.Context,plan,rt.Context);if(failWrite)Bad(s);else{Good(s);Need(s.HasResult()&&s.GetResult(true) is false,"False default recovered");}Need(rt.Rest.Calls.Count==2&&rt.Rest.Calls[0].Activity.Equals("Get",StringComparison.OrdinalIgnoreCase)&&rt.Rest.Calls[1].Activity.Equals("Put",StringComparison.OrdinalIgnoreCase),"One Read then one Write");Need(V.Json(plan)==before,"Caller input mutated");Need(!ReferenceEquals(rt.Rest.Calls[1].Plan,plan),"Follow-on uses derived plan");Need((string)G(rt.Rest.Calls[1].Plan,"Config.Body")=="False","Follow-on content");rt.AssertContexts();});
        Check("Additional.Blob.SourthPath-and-singleton-priority",()=>{var source=Path.Combine(root,"legacy.bin");File.WriteAllBytes(source,new byte[]{1,0,255});foreach(var config in new[]{D("VirtualPath","legacy.bin","SourthPath",source),D("VirtualPath","legacy.bin","SourthPath",source,"SourcePath",null),D("VirtualPath","legacy.bin","SourthPath",source,"Content",new object[]{1L})}){rt.Rest.Calls.Clear();var before=V.Json(config);rt.Rest.Reply=_=>"ok";Good(blob.Invoke("Test","Write",rt.Context,D("Config",config),rt.Context));var request=rt.Rest.Calls.Single().Plan;Need(V.Json(config)==before,"Input mutation");if(G(config,"Content")!=null){Need((string)G(request,"Config.SourcePath")=="provided content","Content priority");Need(V.Items(V.Parse((string)G(request,"Config.Body"))).Length==1,"Singleton serialized array");}else Need((string)G(request,"Config.SourcePath")==Path.GetFullPath(source),"Legacy path fallback");rt.AssertContexts();}});
        Check("Additional.Blob.List-wildcards-null-ties",()=>{var xml="<EnumerationResults><Blobs><Blob><Name>Case/A</Name><Properties /></Blob><Blob><Name>case/a</Name><Properties /></Blob><Blob><Name>Case/star*name</Name><Properties><Content-Length>2</Content-Length></Properties></Blob></Blobs><NextMarker /></EnumerationResults>";foreach(var filter in new[]{"a","star`*name","*"}){rt.Rest.Reply=_=>xml;var s=blob.Invoke("Test","List",rt.Context,D("Config",D("Filter",filter,"SortBy","Size","SortDirection","Ascending")),rt.Context);Good(s);var items=V.Items(G(s.GetResult(true),"Items"));Need(items.Length==(filter=="a"?2:filter=="*"?3:1),"Filter cardinality");if(filter=="a")Need((string)G(items[0],"VirtualPath")=="Case/A"&&(string)G(items[1],"VirtualPath")=="case/a"&&G(items[0],"Size")==null,"Null/tie ordinal order");}rt.Rest.Reply=_=>xml;Bad(blob.Invoke("Test","List",rt.Context,D("Config",D("Filter","[a")),rt.Context));});
    }
}
public static class DeleteCases
{
    public static void Run(string root)
    {
        var safe=true;
        foreach(var kind in new[]{"empty-directory","regular-and-missing","readonly-file"})
            Check("Delete.Class.SourcePaired."+kind,()=>
            {
                Need(safe,"UNSTARTED after unsafe delete control");
                try
                {
                    var parent=Path.GetFullPath(Path.Combine(root,"delete-"+Guid.NewGuid().ToString("N")));
                    Directory.CreateDirectory(parent);
                    for(var ancestor=new DirectoryInfo(parent);ancestor!=null;ancestor=ancestor.Parent) Need((ancestor.Attributes&FileAttributes.ReparsePoint)==0,"Reparse ancestor");
                    var sentinel=Path.Combine(parent,"sibling.txt");File.WriteAllText(sentinel,"PUBLIC sibling unchanged");
                    var before=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sentinel)));
                    var target=Path.Combine(parent,"target");
                    Need(target.StartsWith(parent+Path.DirectorySeparatorChar,StringComparison.Ordinal)&&target.IndexOfAny(new[]{'*','?','[',']','`'})<0,"Owned literal child");
                    if(kind=="empty-directory")Directory.CreateDirectory(target);else{File.WriteAllText(target,"PUBLIC target");if(kind=="readonly-file")File.SetAttributes(target,FileAttributes.ReadOnly);}
                    var adapter=new LocalFileSystemAdapter();var config=V.Dictionary("Addresses",new object[]{parent},"Marker","PUBLIC");var input=V.Json(config);Need(adapter.Construct(config).Success(),"Construct");var jacket=adapter.Jacket;
                    var signal=adapter.DeleteFile(parent,"target");
                    Need(signal.Success()&&!signal.HasResult()&&signal.GetResult(true)==null&&signal.Level=="Information","Source successful delete/noresult/Information");
                    Need(!File.Exists(target)&&!Directory.Exists(target)&&Directory.Exists(parent),"Target actual absence/parent retained");
                    Need(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sentinel)))==before,"Sibling mutated");
                    Need(V.Json(config)==input&&ReferenceEquals(jacket,adapter.Jacket),"Input/jacket mutated");
                    if(kind=="regular-and-missing"){var absent=adapter.DeleteFile(parent,"missing");Need(absent.Success()&&!absent.HasResult()&&absent.Level=="Warning"&&!File.Exists(Path.Combine(parent,"missing")),"Source missingfileWarning/noresult");}
                }
                catch{safe=false;throw;}
            });
    }
}
