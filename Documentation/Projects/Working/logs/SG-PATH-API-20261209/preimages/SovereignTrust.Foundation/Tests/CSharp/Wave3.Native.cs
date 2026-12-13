using System.Collections;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Classes.Adapters;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
using SovereignTrust.Foundation.Wrappers.Adapters;
using SovereignTrust.Foundation.Utilities.Adapters.Token;
using SovereignTrust.Foundation.Utilities.Adapters.Condenser.Token;
using V=SignalGraph.ValueData;

public static class Wave3Suite
{
    static readonly List<object> checks=new();
    static int failures;
    static bool tokenExpansionOnly;
    static bool tokenFunctionsOnly;
    static bool NativeSelection => tokenExpansionOnly || tokenFunctionsOnly;
    static bool IsTokenExpansionCase(string id) => id.StartsWith("typed-token/", StringComparison.Ordinal) || id is
        "changed-replacement-recrawl" or "embedded-object-array-source-shape" or "custom-regex-selective" or
        "custom-regex-nomatch" or "custom-regex-invalid" or "deferred-overrides-regex" or
        "deferred-style-case-source" or "nested-token" or "embedded-bool";
    static bool IsTokenFunctionsCase(string id) => IsTokenExpansionCase(id) || id.StartsWith("typed-equality/", StringComparison.Ordinal) || id is
        "native-random-array-count" or "typed-null-missing-reference-rejected" or "reference-cache-once" or
        "typed-collection-equality-shape" or "quoted-reference-is-literal" or "plan-evaluation-rejected" or
        "canonical-xml-fallback" or "typed-text-helpers" or "source-initials-capitals-only" or
        "source-boolean-string-conversion" or "legacy-json-collection-helpers" or "source-localutc-string" or
        "source-literal-escaping-preserved" or "legacy-tail-keeps-inner-spaces" or "source-stub-explicit";
    static void Check(string id,Action test){if(tokenFunctionsOnly?!IsTokenFunctionsCase(id):tokenExpansionOnly&&!IsTokenExpansionCase(id))return;try{test();checks.Add(new{Id=id,Pass=true});}catch(Exception e){failures++;checks.Add(new{Id=id,Pass=false,Error=e.Message});Console.Error.WriteLine("W3_ASSERT "+id+": "+e.Message);}}
    static void Require(bool value,string message="Assertion failed"){if(!value)throw new Exception(message);}
    static void Same(object? a,object? b){Require(JToken.DeepEquals(JToken.Parse(V.Json(a)),JToken.Parse(V.Json(b))),V.Json(a)+" != "+V.Json(b));}
    static Signal S(object? value=null){var s=Signal.Start("Fixture");s.SetResult(value);return s;}
    public sealed class Fixture : IAdapterInvoker
    {public static Fixture Start(NativeMappedFamily mapped,Conductor conductor)=>new();public Signal Invoke(string s,string a,Signal c,object p,Signal i)=>S();}
    static Conductor Owner()
    {var c=new Conductor();c.MetadataConverter=o=>(IDictionary)o;c.InitializeMappedAdapters(_=>typeof(Fixture),null!,null!);return c;}
    static Signal Item(){var s=S();s.CreateGraph();return s;}
    public static int Run(string receipt,string source)
    {
        if(File.Exists(receipt))throw new Exception("Receipt already exists");
        var owner=Owner();var item=Item();var conduction=owner.Signal;
        Check("all-native-owner-types",()=>{
            foreach(var name in new[]{"Format","Map","Hydration","Token","Transform","Merge","Signal"})Require(owner.GetFamily("Condenser").Graph.Grid[name+"Condenser"].Result.GetType().Assembly==typeof(Conductor).Assembly);
            foreach(var name in new[]{"Dynamic","System","Memory","Storage","Environment","Navigator","Formatter","Conduction","Generator"})Require(owner.GetFamily("Token").Graph.Grid[name].Result.GetType().Namespace=="SovereignTrust.Foundation.Classes.Adapters.Token");
            Require(owner.GetFamily("Condenser").Graph.Grid["PlanCondenser"].Result is PlanCondenser);Require(owner.GetFamily("Condenser").Graph.Grid["MemoryCondenser"].Result is MemoryCondenser);
        });
        var sourceCases=NativeSelection ? Enumerable.Empty<JObject>() : JObject.Parse(File.ReadAllText(source))["Cases"]!.OfType<JObject>();
        foreach(var test in sourceCases.Where(t=>(string?)t["Kind"]=="Dynamic"))
        {var expression=(string)test["Expression"]!;Check("source-dynamic/"+expression,()=>{
            object? value=null;bool failed=false;try{value=TokenFunctions.Dynamic(expression);}catch{failed=true;}
            Require(failed==(bool)test["Failure"]!,"Source/native failure differs");if(failed)return;
            if(expression is "Guid()" or "NewGuid()")Require(value is string guid&&Guid.TryParse(guid,out _));
            else if(expression=="UtcNow()")Require(value is string utc&&DateTime.TryParse(utc,out _)&&utc.EndsWith('Z'));
            else Same(value,V.FromToken(test["Value"]!));
            if((string?)test["Type"]=="System.Boolean")Require(value is bool);
            if((string?)test["Type"]=="System.Int32")Require(value is int);
        });}
        var values=new[]{V.Dictionary("Value",false),V.Dictionary("Value",0),V.Dictionary("Value",""),V.Dictionary("Value",null),V.Dictionary("Value",1.25),V.Dictionary("Value",new object[0]),V.Dictionary("Value",new object[]{false}),V.Dictionary("Value",new object[]{new object[]{1,2},new object[]{3}})};
        int n=0;foreach(var value in values){var number=n++;Check("typed-token/"+number,()=>{((Graph)item.Pointer).RegisterResultAsSignal("Typed",value);var expanded=TokenExpansion.ExpandString("[Memory.Item.*.#.Typed.@.Value|]",owner,conduction,item,V.Dictionary(),true);Same(expanded,((IDictionary)value)["Value"]??"[Memory.Item.*.#.Typed.@.Value|]");});}
        Check("missing-and-null-distinct",()=>{var d=V.Dictionary("Null",null);Require(Paths.TryRead(d,"Null",out var v)&&v==null);Require(!Paths.TryRead(d,"Absent",out _));});
        Check("native-random-array-count",()=>{
            foreach(var array in new[]{Array.Empty<object>(),new object[]{false},new object[]{0,1,2}})
            {
                ((Graph)item.Pointer).RegisterResultAsSignal("Counted",array);
                Same(TokenFunctions.Dynamic("Count([Memory.Item.*.#.Counted.@~])",owner,conduction,item,V.Dictionary()),array.Length);
            }
            ((Graph)item.Pointer).RegisterResultAsSignal("Counted",1.25);
            bool rejected=false;try{TokenFunctions.Dynamic("Count([Memory.Item.*.#.Counted.@~])",owner,conduction,item,V.Dictionary());}catch(ArgumentException){rejected=true;}
            Require(rejected);
        });
        Check("typed-null-missing-reference-rejected",()=>{
            ((Graph)item.Pointer).RegisterResultAsSignal("Null",V.Dictionary("Value",null));
            foreach(var path in new[]{"Memory.Item.*.#.Null.@.Value","Memory.Item.*.#.Absent.@"})
            {bool rejected=false;try{TokenFunctions.Dynamic("IsNull(["+path+"~])",owner,conduction,item,V.Dictionary());}catch(ArgumentException){rejected=true;}Require(rejected);}
        });
        Check("reference-cache-once",()=>{
            ((Graph)item.Pointer).RegisterResultAsSignal("Cached",false);int before=owner.DispatchCount;
            Same(TokenFunctions.Dynamic("Equals([Memory.Item.*.#.Cached.@~],[memory.item.*.#.cached.@~])",owner,conduction,item,V.Dictionary()),true);
            Require(owner.DispatchCount-before==1,"Repeated source reference was resolved twice.");
        });
        Check("typed-collection-equality-shape",()=>{
            ((Graph)item.Pointer).RegisterResultAsSignal("Collection",new object[]{"one","TWO","two"});
            Same(TokenFunctions.Dynamic("Equals([Memory.Item.*.#.Collection.@~],two)",owner,conduction,item,V.Dictionary()),new object[]{"TWO","two"});
            Same(TokenFunctions.Dynamic("NotEquals([Memory.Item.*.#.Collection.@~],two)",owner,conduction,item,V.Dictionary()),new object[]{"one"});
        });
        Check("quoted-reference-is-literal",()=>Same(TokenFunctions.Dynamic("Equals('[Memory.Item.*.#.Cached.@~]','[Memory.Item.*.#.Cached.@~]')"),true));
        Check("plan-evaluation-rejected",()=>{foreach(var text in new[]{"NewGuid();System.IO.File.Delete('x')","[System.Environment]::Exit(0)","UnknownFunction(1)"}){bool rejected=false;try{TokenFunctions.Dynamic(text);}catch(ArgumentException){rejected=true;}catch(FormatException){rejected=true;}Require(rejected);}});
        Check("changed-replacement-recrawl",()=>{
            ((Graph)item.Pointer).RegisterResultAsSignal("Inner","ready");
            ((Graph)item.Pointer).RegisterResultAsSignal("Outer",V.Dictionary("Value","[Memory.Item.*.#.Inner.@|]"));
            var expanded=TokenExpansion.Crawl("[Memory.Item.*.#.Outer.@|]",owner,conduction,item,V.Dictionary(),true);
            Same(expanded,V.Dictionary("Value","ready"));
        });
        Check("embedded-object-array-source-shape",()=>{
            ((Graph)item.Pointer).RegisterResultAsSignal("Array",new object[]{false,0});
            Same(TokenExpansion.ExpandString("before[Memory.Item.*.#.Array.@|]after",owner,conduction,item,V.Dictionary(),true),new object[]{false,0});
        });
        var control=S();control.Jacket=owner.Signal;var patternConduction=S();patternConduction.Control=control;
        Signal Pattern(string pattern,bool deferred=false)
        {
            ((Graph)item.Pointer).RegisterResultAsSignal("One","ready");((Graph)item.Pointer).RegisterResultAsSignal("Two","untouched");
            var jacket=S(V.Dictionary("Text",deferred?"[Memory.Item.*.#.One.@|]":"[Memory.Item.*.#.One.@/] [Memory.Item.*.#.Two.@/]"));item.Jacket=jacket;
            return TokenExpansion.InvokeFromContext(patternConduction,V.Dictionary("Path","%.@","HydrationStyle",deferred?"Deferred":""),item,pattern);
        }
        Check("custom-regex-selective",()=>{var r=Pattern(@"\[Memory\.Item\.\*\.\#\.One\.@/\]");Require(!r.Failure());Same(Paths.Read(r.Result,"Text"),"ready [Memory.Item.*.#.Two.@/]");});
        Check("custom-regex-nomatch",()=>{var r=Pattern("(?!)");Require(!r.Failure());Same(Paths.Read(r.Result,"Text"),"[Memory.Item.*.#.One.@/] [Memory.Item.*.#.Two.@/]");});
        Check("custom-regex-invalid",()=>{var r=Pattern("[");Require(r.Failure()&&!r.HasResult());});
        Check("deferred-overrides-regex",()=>{var r=Pattern("[",true);Require(!r.Failure());Same(Paths.Read(r.Result,"Text"),"ready");});
        Check("canonical-xml-predicate-quoted-dot",()=>{
            var xml=FormatCondenser.Format("<root><item id='a.b'><value>one</value></item><item id='x'><value>two</value></item></root>","Xml");
            var d=V.Dictionary("Document",xml);Same(Paths.Read(d,"Document^root.item[id='a.b'].value"),"one");Same(Paths.Read(d,"Document^/root/item[@id='x']/value"),"two");
        });
        Check("canonical-xml-fallback",()=>{
            ((Graph)item.Pointer).RegisterResultAsSignal("Xml",FormatCondenser.Format("<root><item id='x'>two</item></root>","Xml"));
            Same(TokenFunctions.Memory("Memory.Item.*.#.Xml.@^root.item[id='x']",conduction,item,V.Dictionary(),out var found),Paths.Read(V.Dictionary("d",((Graph)item.Pointer).Grid["Xml"].Result),"d^root.item[id='x']"));Require(found);
            Same(TokenFunctions.Memory("Memory.Item.*.#.Xml.@^root.item[id='absent']=fallback",conduction,item,V.Dictionary(),out found),"fallback");Require(found);
        });
        Check("quoted-path-read-write",()=>{var d=V.Dictionary();Paths.Write(d,"'a.b'.\"c.d\"",false);Same(Paths.Required(d,"'a.b'.\"c.d\""),false);Require(!Paths.TryRead(d,"'missing.key'",out _));});
        Check("alternative-paths",()=>Same(Paths.Required(V.Dictionary("yes",false),"missing,yes"),false));
        Check("provisional-symbol-rejected",()=>{bool rejected=false;try{Paths.Read(V.Dictionary(":",true),":");}catch(FormatException){rejected=true;}Require(rejected);});
        Check("typed-text-helpers",()=>{
            ((Graph)item.Pointer).RegisterResultAsSignal("Helper",V.Dictionary("File","image.png","Display","AlphaBeta gamma","Quotes","'alpha,\"beta\"'","Object",V.Dictionary("First","A")));
            object D(string fn,string field)=>TokenFunctions.Dynamic(fn+"([Memory.Item.*.#.Helper.@."+field+"~])",owner,conduction,item,V.Dictionary());
            Same(D("GetFileExtension","File"),"png");Same(D("GetInitials","Display"),"AB");Same(D("RemoveQuotes","Quotes"),"alpha,beta");Same(D("FormatJsonAsText","Object"),"First: A");
        });
        Check("source-initials-capitals-only",()=>Same(TokenFunctions.Dynamic("GetInitials(lower case XY)"),"XY"));
        Check("source-boolean-string-conversion",()=>{Same(TokenFunctions.Dynamic("If(1,yes,no)"),"no");Same(TokenFunctions.Dynamic("If(anything,yes,no)"),"no");Same(TokenFunctions.Dynamic("If(' true ',yes,no)"),"yes");});
        Check("legacy-json-collection-helpers",()=>{Same(TokenFunctions.Dynamic("Join([1,2],';')"),"1;2");Same(TokenFunctions.Dynamic("JoinValues({\"First\":\"A\",\"Second\":\"B\"},';')"),"A;B");Same(TokenFunctions.Dynamic("In([1,2],[2,3])"),true);});
        Check("source-localutc-string",()=>Same(TokenFunctions.Dynamic("LocalToUtc(2024-12-01,17:30,UTC)"),"2024-12-01T17:30:00Z"));
        Check("source-literal-escaping-preserved",()=>Same(TokenFunctions.Dynamic("ToJson('a`nb')"),"\"a`nb\""));
        Check("legacy-tail-keeps-inner-spaces",()=>Same(TokenFunctions.Dynamic("Replace(alpha, beta,beta,gamma)"),"alpha, gamma"));
        Check("deferred-style-case-source",()=>{
            var jacket=S(V.Dictionary("Text","[Memory.Item.*.#.One.@|]"));item.Jacket=jacket;
            var r=TokenExpansion.InvokeFromContext(patternConduction,V.Dictionary("Path","%.@","HydrationStyle","deferred"),item,"[");Require(!r.Failure());Same(Paths.Read(r.Result,"Text"),"ready");
        });
        Check("map-return-item-live-identity",()=>{var r=new MapCondenser(owner).Invoke("Map","",conduction,V.Dictionary("ReturnItemSignal",true),item);Require(!r.Failure()&&ReferenceEquals(r.Result,item));});
        Check("null-source-adapter-failures",()=>{
            var local=Item();local.Jacket=S(null);((Graph)local.Pointer).RegisterResultAsSignal("Null",null);
            foreach(var r in new[]{new FormatCondenser(owner).Invoke("Format","Text",conduction,V.Dictionary(),local),new TransformCondenser(owner).Invoke("Transform","Clone",conduction,V.Dictionary("Path","*.#.Null.@"),local),new TransformCondenser(owner).Invoke("Transform","Select",conduction,V.Dictionary("Path",""),local),TokenExpansion.Invoke(owner,conduction,V.Dictionary("Path","%.@"),local)})Require(r.Failure()&&!r.HasResult());
        });
        Check("empty-hydration-terminates",()=>{
            var r=new HydrationCondenser(owner).Invoke("Hydration","Invoke",conduction,V.Dictionary("HydrationPlan",""),item);
            Require(!r.Failure()&&r.Result is false);
        });
        Check("nested-token",()=>{((Graph)item.Pointer).RegisterResultAsSignal("Name","Typed");Same(TokenExpansion.ExpandString("[Memory.Item.*.#.[Memory.Item.*.#.Name.@/].@.Value|]",owner,conduction,item,V.Dictionary(),true),((IDictionary)values[^1])["Value"]);});
        Check("embedded-bool",()=>{((Graph)item.Pointer).RegisterResultAsSignal("False",false);Same(TokenExpansion.ExpandString("x[Memory.Item.*.#.False.@|]y",owner,conduction,item,V.Dictionary(),true),"xFalsey");});
        foreach(var pair in new[]{("Equals([Memory.Item.*.#.False.@~],false)",(object)false),("Equals([Memory.Item.*.#.False.@~],[Memory.Item.*.#.False.@~])",(object)true)})
            Check("typed-equality/"+pair.Item1,()=>Same(TokenFunctions.Dynamic(pair.Item1,owner,conduction,item,V.Dictionary()),pair.Item2));
        Check("source-stub-explicit",()=>{foreach(var name in new[]{"Generator","Navigator","Conduction"}){var r=owner.InvokeFamily("Token",name,"Get",conduction,V.Dictionary("Path",name+".x"),item);Require(r.Failure()&&!r.HasResult());}});
        Check("json-native-values",()=>{var d=(IDictionary)FormatCondenser.Format("{\"b\":false,\"n\":1.25,\"a\":[]}","Json");Require(d["b"] is bool b&&!b);Require(d["n"] is double num&&num==1.25);Require(d["a"] is object[] a&&a.Length==0);});
        foreach(var test in new[]{
            (Id:"empty",Input:(object)"[]",Expected:Array.Empty<object>()),
            (Id:"null",Input:(object)"null",Expected:new object[]{null!}),
            (Id:"single-array",Input:(object)"[1]",Expected:new object[]{1}),
            (Id:"multiple-array",Input:(object)"[1,2]",Expected:new object[]{1,2}),
            (Id:"object",Input:(object)"{\"a\":true}",Expected:new object[]{V.Dictionary("a",true)}),
            (Id:"multiple-inputs",Input:(object)new[]{"[1,2]","{\"a\":true}","[]","[3]"},Expected:new object[]{1,2,V.Dictionary("a",true),3}),
            (Id:"nested-array-one-level",Input:(object)"[[1],[2,3]]",Expected:new object[]{new object[]{1},new object[]{2,3}})
        }) Check("registered-jsonarray/"+test.Id,()=>{
            var local=Item();local.Jacket=S(test.Input);
            var result=owner.InvokeFamily("Condenser","Format","JsonArray",conduction,V.Dictionary("Format","JsonArray"),local);
            Require(!result.Failure()&&result.HasResult());Require(result.Result is object[] array&&array.Length==test.Expected.Length,"Parsed array cardinality differs from source +=.");Same(result.Result,test.Expected);
        });
        Check("xml-native-and-predicate",()=>{var xml=FormatCondenser.Format("<root><item k='a'>one</item><item k='b'>two</item></root>","Xml");Same(TransformCondenser.Select(xml,"root.item[k=b]","Xml"),"two");Require(ReferenceEquals(xml,FormatCondenser.Format(xml,"Xml")));});
        Check("graph-register-remove-identity",()=>{var transform=new TransformCondenser(owner);var payload=V.Dictionary("n",1);var r=transform.Invoke("Transform","RegisterSignal",conduction,V.Dictionary("Config",V.Dictionary("Content",payload,"Key","Owned")),item);Require(!r.Failure());var node=((Graph)item.Pointer).Grid["Owned"];Require(ReferenceEquals(node.Result,payload));transform.Invoke("Transform","UnregisterSignalKeys",conduction,V.Dictionary("Config",V.Dictionary("Keys",new[]{"Owned"})),item);Require(!((Graph)item.Pointer).Grid.Contains("Owned"));});
        Check("memory-default-null-noresult-falsy",()=>{
            var graph=(Graph)item.Pointer;graph.RegisterSignal("NoResultDefault",Signal.Start("NoResultDefault"));
            graph.RegisterResultAsSignal("DefaultValues",V.Dictionary("Null",null,"False",false,"Zero",0,"Empty",""));
            Signal ReadDefault(string path,bool fallback=true)=>owner.InvokeFamily("Token","Memory","Get",conduction,V.Dictionary("Path","Memory.Item."+path+(fallback?"=fallback":"")),item);
            foreach(var path in new[]{"*.#.AbsentDefault.@","*.#.NoResultDefault.@","*.#.DefaultValues.@.Null"})
            {var r=ReadDefault(path);Require(!r.Failure()&&r.HasResult());Same(r.Result,"fallback");}
            foreach(var field in new[]{"False","Zero","Empty"})
            {var r=ReadDefault("*.#.DefaultValues.@."+field);Require(!r.Failure()&&r.HasResult());Same(r.Result,field=="False"?(object)false:field=="Zero"?0:"");if(field=="False")Require(r.Result is bool);if(field=="Zero")Require(r.Result is int);if(field=="Empty")Require(r.Result is string);}
            foreach(var path in new[]{"*.#.NoResultDefault.@","*.#.DefaultValues.@.Null"})
            {var r=ReadDefault(path,false);Require(!r.Failure()&&!r.HasResult());}
        });
        Check("clone-object-root-host-policy",()=>{
            var transform=new TransformCondenser(owner);var subject=Item();subject.SetResult(V.Dictionary("Value",1));
            var r=transform.Invoke("Transform","Clone",conduction,V.Dictionary("Path","@"),subject);Require(!r.Failure()&&r.HasResult());
            Require(r.Result is IDictionary,"Object clone host representation");
            foreach(var array in new object[][]{Array.Empty<object>(),new object[]{1,2}})
            {subject.SetResult(array);r=transform.Invoke("Transform","Clone",conduction,V.Dictionary("Path","@"),subject);Require(!r.Failure()&&r.HasResult()&&r.Result is object[] copy&&copy.Length==array.Length);}
            subject=Item();subject.SetResult(null);r=transform.Invoke("Transform","Clone",conduction,V.Dictionary("Path","@"),subject);Require(r.Failure()&&!r.HasResult());
        });
        Check("native-clone-append-provenance",()=>{
            var transform=new TransformCondenser(owner);var subject=Item();subject.SetResult(V.Dictionary("Child",V.Dictionary("Keep",1)));
            var cloned=transform.Invoke("Transform","Clone",conduction,V.Dictionary("Path","@"),subject);Require(!cloned.Failure());
            var incoming=Item();incoming.SetResult(V.Dictionary("Added",2));
            var content=transform.Invoke("Transform","Clone",conduction,V.Dictionary("Path","@"),incoming);Require(!content.Failure());
            subject.SetResult(cloned.Result);var prior=Paths.Read(cloned.Result,"Child");
            var injected=transform.Invoke("Transform","Inject",conduction,V.Dictionary("Path","@.Child","Config",V.Dictionary("Content",content.Result)),subject);
            Require(!injected.Failure());Require(ReferenceEquals(prior,Paths.Read(cloned.Result,"Child")));Same(Paths.Read(prior,"Keep"),1);Same(Paths.Read(prior,"Added"),2);
        });
        Check("native-dictionary-inject-replaces",()=>{
            var transform=new TransformCondenser(owner);var subject=Item();var old=V.Dictionary("Keep",1);var replacement=V.Dictionary("Added",2);subject.SetResult(V.Dictionary("Child",old));
            var injected=transform.Invoke("Transform","Inject",conduction,V.Dictionary("Path","@.Child","Config",V.Dictionary("Content",replacement)),subject);
            Require(!injected.Failure());Require(ReferenceEquals(replacement,Paths.Read(subject,"@.Child")));Require(!ReferenceEquals(old,Paths.Read(subject,"@.Child")));
        });
        Check("native-value-clone-scalars-and-live-rejection",()=>{Same(V.Clone(7),7);Same(V.Clone("text"),"text");Require(V.Clone(null)==null);bool rejected=false;try{V.Clone(item);}catch(ArgumentException){rejected=true;}Require(rejected);});
        Check("clone-immutable",()=>{var original=V.Dictionary("a",new object[]{1,2});((Graph)item.Pointer).RegisterResultAsSignal("Original",original);var result=new TransformCondenser(owner).Invoke("Transform","Clone",conduction,V.Dictionary("Path","*.#.Original.@"),item);Require(!result.Failure());Paths.Write(result.Result,"a.0",9);Same(original,V.Dictionary("a",new object[]{1,2}));});
        foreach(var arrays in new[]{"Replace","Union","Concat","Merge"})Check("merge-array/"+arrays,()=>{var basis=V.Dictionary("a",new object[]{1,2},"keep",true);var overlay=V.Dictionary("a",new object[]{2,3},"keep",null);var before=V.Json(basis);var result=(IDictionary)MergeCondenser.Merge(basis,overlay,arrays,"Ignore");Same(result["a"],arrays switch{"Replace"=>new object[]{2,3},"Union"=>new object[]{1,2,3},"Concat"=>new object[]{1,2,2,3},_=>new object[]{2,3}});Require((bool)result["keep"]!);Require(V.Json(basis)==before);});
        Check("merge-null",()=>{var r=(IDictionary)MergeCondenser.Merge(V.Dictionary("a",1),V.Dictionary("a",null),"Replace","Merge");Require(r.Contains("a")&&r["a"]==null);});
        Check("inject-collision-immutable",()=>{var input=V.Dictionary("a",false);((Graph)item.Pointer).RegisterResultAsSignal("Target",input);var r=new TransformCondenser(owner).Invoke("Transform","Inject",conduction,V.Dictionary("Path","*.#.Target.@.a","Config",V.Dictionary("Content",true,"IfPresent","Error")),item);Require(r.Failure()&&!r.HasResult());Require(((IDictionary)input)["a"] is false);});
        foreach(var test in sourceCases.Where(t=>(string?)t["Kind"]=="Signal"))
        {var local=test;Check("source-signal/"+(string)local["Activity"]!+"/"+checks.Count,()=>{var subject=Item();((Graph)subject.Pointer).RegisterResultAsSignal("Subject","ready");var r=new SignalCondenser(owner).Invoke("Signal",(string)local["Activity"]!,conduction,V.Dictionary("Config",V.FromToken(local["Config"]!)),subject);Require(r.Failure()==(bool)local["Failure"]!&&r.HasResult()==(bool)local["HasResult"]!);Same(r.Result,V.FromToken(local["Value"]!));});}
        Check("critical-no-sentinel",()=>{var r=new SignalCondenser(owner).Invoke("Signal","Log",conduction,V.Dictionary("Config",V.Dictionary("Level","Critical","Message","stop")),item);int sentinel=0;if(!r.Failure())sentinel++;Require(r.Failure()&&!r.HasResult()&&sentinel==0);});
        Check("recursive-hydration-bounded",()=>{var r=new HydrationCondenser(owner).Invoke("Hydration","Invoke",conduction,V.Dictionary("HydrationPlan","^"),item);Require(r.Failure()&&!r.HasResult());});
        if(checks.Count==0)throw new InvalidOperationException("No matching Wave3 cases.");
        var report=new{Pass=checks.Count-failures,Fail=failures,Total=checks.Count,Cases=checks,Selection=tokenFunctionsOnly?"token-functions":tokenExpansionOnly?"token-expansion":"full",Native=new{Path=typeof(Conductor).Assembly.Location,Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(Conductor).Assembly.Location))),Identity=typeof(Conductor).Assembly.FullName,SignalGraph=typeof(Signal).Assembly.FullName},SourceOracle=NativeSelection?null:new{Path=source,Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)))}};
        File.WriteAllText(receipt,Newtonsoft.Json.JsonConvert.SerializeObject(report,Newtonsoft.Json.Formatting.Indented));Console.WriteLine($"W3 {checks.Count-failures}/{failures}/{checks.Count}");return failures==0?0:1;
    }
    public static int Main(string[] args)
    {
        tokenExpansionOnly=args.Contains("--token-expansion",StringComparer.Ordinal);
        tokenFunctionsOnly=args.Contains("--token-functions",StringComparer.Ordinal);
        return Run(args[Array.IndexOf(args,"--receipt")+1],NativeSelection?"":args[Array.IndexOf(args,"--source")+1]);
    }
}
