using System;
using System.Net;
using SignalGraph;
using SovereignTrust.Adapters.Data;
using V = SignalGraph.ValueData;
using static DataChecks;

public static class AdxCases
{
    public static object Config=>D("Addresses",new object[]{"https://free-test.westus3.kusto.windows.net"},"Resource","testdb");
    public static object Plan(string command)=>D("Config",D("ADX",D("CommandText",command)));
    public static AzureDataExplorerAdapter Adapter(RecordingAdxHandler handler,Action<object,string> onToken=null,MappedDataInvocation mapped=null)
    {
        var a=new AzureDataExplorerAdapter((plan,audience)=>{onToken?.Invoke(plan,audience);Need(audience=="https://api.kusto.windows.net");var s=Signal.Start("SyntheticToken");s.SetResult("synthetic-token");return s;},()=>handler,mapped);Need(a.Construct(Config).Success());return a;
    }
    public static void Run()
    {
        foreach(var pair in new[]{("Query","SyntheticTable | count","query"),("Write",".ingest inline into table SyntheticTable <|\nabc,7,\"Records\"","mgmt"),("Delete",".delete table SyntheticTable records <| SyntheticTable | where RunId == \"abc\"","mgmt"),("Admin",".show tables","mgmt")})Check("Request"+pair.Item1,()=>{
            var h=new RecordingAdxHandler();int tokens=0;var context=Signal.Start("context");var plan=Plan(pair.Item2);var before=V.Json(plan);var a=Adapter(h,(p,u)=>{tokens++;Need(ReferenceEquals(plan,p));});var s=a.Invoke("ADX",pair.Item1,context,plan,context);
            Need(s.Success(),Entries(s));Need(s.HasResult()&&tokens==1&&h.Calls==1&&h.Method=="POST"&&h.Uri.EndsWith("/v1/rest/"+pair.Item3)&&h.AuthorizationScheme=="Bearer"&&h.RequestId.StartsWith("ADX"+pair.Item1+";"));Need((string)Read(V.Parse(h.Body),"csl")==pair.Item2&&V.Json(plan)==before);Need(h.Disposed==1&&h.LastContent.Disposed&&ReferenceEquals(s.GetJacket(),context));
            var result=V.Parse((string)s.GetResult());Need((string)Read(result,"Operation")==pair.Item1);if(pair.Item1=="Query")Need(Convert.ToInt64(Read(result,"ResultSets.0.Rows.0.Id"))==7);
        });
        foreach(var pair in new[]{("Query",".show tables"),("Query","T; print 1"),("Write",".set table T <| print 1"),("Write",".INGEST inline into table T <|\nx"),("Delete",".delete table T records <| T"),("Delete",".delete table T records <| U | where Id == \"a\"")})Check("RejectGrammar"+pair.Item1+pair.Item2,()=>{var h=new RecordingAdxHandler();int tokens=0;var s=Adapter(h,(p,u)=>tokens++).Invoke("ADX",pair.Item1,Signal.Start("c"),Plan(pair.Item2),Signal.Start("i"));Need(s.Failure()&&!s.HasResult()&&tokens==0&&h.Calls==0);});
        Check("TokenOverrideBeforeToken",()=>{var h=new RecordingAdxHandler();int tokens=0;var s=Adapter(h,(p,u)=>tokens++).Invoke("ADX","Query",Signal.Start("c"),D("Config",D("ADX",D("CommandText","T | count","AccessToken","caller-token"))),Signal.Start("i"));Need(s.Failure()&&tokens==0&&h.Calls==0);});
        Check("WrongTargetBeforeToken",()=>{var h=new RecordingAdxHandler();int tokens=0;var a=Adapter(h,(p,u)=>tokens++);Need(a.Construct(D("Addresses",new object[]{"https://ingest-test.westus3.kusto.windows.net"},"Resource","testdb")).Success());var s=a.Invoke("ADX","Query",Signal.Start("c"),Plan("T | count"),Signal.Start("i"));Need(s.Failure()&&tokens==0&&h.Calls==0);});
        Check("NullResolverFailClosedBeforeTransport",()=>{var h=new RecordingAdxHandler();var a=new AzureDataExplorerAdapter(null,()=>h,null);a.Construct(Config);var s=a.Invoke("ADX","Query",Signal.Start("c"),Plan("T | count"),Signal.Start("i"));Need(s.Failure()&&!s.HasResult()&&Entries(s).Contains("TokenUnavailable")&&h.Calls==0);});
        foreach(string response in new[]{"{\"Tables\":[{\"TableName\":\"QueryStatus\",\"Columns\":[{\"ColumnName\":\"Severity\",\"DataType\":\"Int32\"}],\"Rows\":[[2]]}]}","{\"Tables\":[{\"TableName\":\"X\",\"Columns\":[],\"Rows\":[[1]]}]}","{\"error\":{},\"Tables\":[]}","{}","not-json"})Check("ResponseReject"+response,()=>{var h=new RecordingAdxHandler{Response=response};var s=Adapter(h).Invoke("ADX","Query",Signal.Start("c"),Plan("T | count"),Signal.Start("i"));Need(s.Failure()&&!s.HasResult()&&Entries(s).Contains("ResponseFailure")&&h.Disposed==1&&h.LastContent.Disposed);});
        Check("QueryDuplicateColumnsRejected",()=>{var h=new RecordingAdxHandler{Response="{\"Tables\":[{\"TableName\":\"T\",\"Columns\":[{\"ColumnName\":\"Id\",\"DataType\":\"Int32\"},{\"ColumnName\":\"id\",\"DataType\":\"Int32\"}],\"Rows\":[[1,2]]}]}"};var s=Adapter(h).Invoke("ADX","Query",Signal.Start("c"),Plan("T | count"),Signal.Start("i"));Need(s.Failure());});
        Check("HttpFailureRedaction",()=>{var h=new RecordingAdxHandler{Status=HttpStatusCode.Forbidden,Response="synthetic-secret-response"};var s=Adapter(h).Invoke("ADX","Query",Signal.Start("c"),Plan("T | count"),Signal.Start("i"));Need(s.Failure()&&Entries(s).Contains("HttpFailure")&&!Entries(s).Contains("synthetic-secret-response")&&h.Calls==1&&h.Disposed==1&&h.LastContent.Disposed);});
        Check("CancellationUnknownNoRetryCleanup",()=>{var h=new RecordingAdxHandler{Throw=true};var s=Adapter(h).Invoke("ADX","Delete",Signal.Start("c"),Plan(".delete table T records <| T | where Id == \"a\""),Signal.Start("i"));Need(s.Failure()&&!s.HasResult()&&Entries(s).Contains("OutcomeUnknown")&&!Entries(s).Contains("secret")&&h.Calls==1&&h.Disposed==1);});
        Check("UnsupportedActivityNoDispatch",()=>{var h=new RecordingAdxHandler();int tokens=0;var s=Adapter(h,(p,u)=>tokens++).Invoke("ADX","Unknown",Signal.Start("c"),Plan("T | count"),Signal.Start("i"));Need(s.Failure()&&tokens==0&&h.Calls==0);});
        Check("NullConductionNoDispatch",()=>{var h=new RecordingAdxHandler();var s=Adapter(h).Invoke("ADX","Query",null,Plan("T | count"),Signal.Start("i"));Need(s.Failure()&&h.Calls==0);});
    }
}
