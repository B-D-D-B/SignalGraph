using System;
using System.Data;
using System.Data.SqlTypes;
using System.Linq;
using Microsoft.Data.SqlClient;
using SignalGraph;
using SovereignTrust.Adapters.Data;
using V = SignalGraph.ValueData;
using static DataChecks;

public static class SqlCases
{
    public static object Config=>D("Resource","reviewed_db","Addresses",new object[]{"reviewed.database.windows.net"},"CommandTimeoutSeconds",41);
    public static object Plan(object sql)=>D("Config",D("Sql",sql));
    public static AzureSqlAdapter Adapter(RecordingSqlConnection connection){var a=new AzureSqlAdapter(b=>{Need(b.DataSource=="reviewed.database.windows.net"&&b.InitialCatalog=="reviewed_db"&&!b.TrustServerCertificate);return connection;});Need(a.Construct(Config).Success());return a;}
    public static Signal Invoke(RecordingSqlConnection c,string activity,object sql)=>Adapter(c).Invoke("SQL",activity,Signal.Start("context"),Plan(sql),Signal.Start("item"));
    static string Json(Signal s){Need(s.Success(),Entries(s));Need(s.HasResult());return (string)s.GetResult();}
    public static void Run(string mode)
    {
        if(mode=="SqlFailureLifecycle"){Failures();return;}
        Check("WritePayloadAndClone",()=>{var c=new RecordingSqlConnection();var content=D("Id","1");var cfg=D("Procedure","dbo.Ingest","Content",new object[]{content},"ColumnSchema",D("Id","int"),"PayloadParameter","@Json","CommandTimeoutSeconds",12);var before=V.Json(cfg);var s=Invoke(c,"Write",cfg);Json(s);var p=(SqlParameter)c.Command.Parameters[0];Need(p.ParameterName=="@Json"&&p.Size==-1&&p.SqlDbType==SqlDbType.NVarChar&&(string)p.Value=="[{\"Id\":1}]");Need(c.Command.CommandTimeout==12&&c.Command.CommandType==CommandType.StoredProcedure&&V.Json(cfg)==before);Need(string.Join(',',c.Events)=="open,begin,execute reader,reader dispose,command dispose,commit,transaction dispose,session dispose");});
        Check("QueryNoTransactionTypedRows",()=>{var c=new RecordingSqlConnection();var json=V.Parse(Json(Invoke(c,"Query",D("CommandText","select synthetic"))));Need((string)Read(json,"Operation")=="Query"&&Convert.ToInt64(Read(json,"ResultSets.0.Rows.0.Id"))==7);Need(c.Transaction==null);});
        Check("AdminOpaqueBatchAndEmptySets",()=>{var c=new RecordingSqlConnection();string sql="SELECT 1\nGO\nSELECT 2";var json=V.Parse(Json(Invoke(c,"Admin",D("CommandText",sql))));Need(c.Command.CommandText==sql&&c.Command.CommandType==CommandType.Text&&c.Transaction.Committed);Need(V.Items(Read(json,"ResultSets")).Length==0);});
        Check("DeleteAffectedZero",()=>{var c=new RecordingSqlConnection{Affected=0};Need(Convert.ToInt64(Read(V.Parse(Json(Invoke(c,"Delete",D("CommandText","delete synthetic")))),"RowsAffected"))==0);});
        Check("DeleteUnknownCountNull",()=>{var c=new RecordingSqlConnection{Affected=-1};Need(Read(V.Parse(Json(Invoke(c,"Delete",D("CommandText","delete synthetic")))),"RowsAffected")==null);});
        Check("WriteNonePermitted",()=>{var c=new RecordingSqlConnection();Json(Invoke(c,"Write",D("Procedure","dbo.Ingest","Content",Array.Empty<object>(),"TransactionMode","None")));Need(c.Transaction==null);});
        Check("AdminNonePermitted",()=>{var c=new RecordingSqlConnection();Json(Invoke(c,"Admin",D("CommandText","DDL opaque fixture","TransactionMode","None")));Need(c.Transaction==null);});
        foreach(string activity in new[]{"Query","Delete"})Check(activity+"TransactionNoneRejected",()=>{var c=new RecordingSqlConnection();Need(Invoke(c,activity,D("CommandText","synthetic","TransactionMode","None")).Failure()&&c.Events.Count==0);});
        Check("TargetOverridesRejectedBeforeOpen",()=>{var c=new RecordingSqlConnection();Need(Invoke(c,"Admin",D("CommandText","synthetic","ExpectedDatabase","evil")).Failure()&&c.Events.Count==0);});
        Check("FlatConfigRejectedBeforeFactory",()=>{var c=new RecordingSqlConnection();var a=Adapter(c);Need(a.Invoke("SQL","Query",Signal.Start("c"),D("Config",D("CommandText","bad")),Signal.Start("i")).Failure()&&c.Events.Count==0);});
        Check("RegisteredTargetMismatch",()=>{var c=new RecordingSqlConnection{Db="other"};Need(Invoke(c,"Admin",D("CommandText","synthetic")).Failure());Need(string.Join(',',c.Events)=="open,session dispose");});
        Check("OutputAfterReaderDispose",()=>{var c=new RecordingSqlConnection();c.AfterReaderClose=cmd=>((SqlParameter)cmd.Parameters["@Out"]).Value=7;var cfg=D("CommandText","synthetic","Parameters",new object[]{D("Name","@Out","SqlDbType","Int","Direction","Output")});var result=V.Parse(Json(Invoke(c,"Query",cfg)));Need(Convert.ToInt64(Read(result,"OutputParameters.'@Out'"))==7);});
        Check("Decimal38ProviderRead",()=>{var c=new RecordingSqlConnection{Columns=new[]{new[]{new Column("Amount","decimal",typeof(decimal),38,0)}},Rows=new[]{new[]{new object[]{SqlDecimal.Parse("12345678901234567890123456789012345678")},new object[]{DBNull.Value}}}};var result=V.Parse(Json(Invoke(c,"Query",D("CommandText","synthetic"))));Need((string)Read(result,"ResultSets.0.Rows.0.Amount")=="12345678901234567890123456789012345678"&&Read(result,"ResultSets.0.Rows.1.Amount")==null);});
        Check("DuplicateColumnNamesReserved",()=>{var c=new RecordingSqlConnection{Columns=new[]{new[]{new Column("Id","int",typeof(int)),new Column("id","int",typeof(int)),new Column("id_2","int",typeof(int)),new Column("","int",typeof(int))}},Rows=new[]{new[]{new object[]{1,2,3,4}}}};var result=V.Parse(Json(Invoke(c,"Query",D("CommandText","synthetic"))));Need(V.Members(Read(result,"ResultSets.0.Rows.0")).Select(p=>p.Key).SequenceEqual(new[]{"Id","id_3","id_2","Column4"}));});
        Check("MultipleEmptyResultSets",()=>{var c=new RecordingSqlConnection{Columns=new[]{new[]{new Column("Id","int",typeof(int))},new[]{new Column("Name","nvarchar",typeof(string))}},Rows=new[]{Array.Empty<object[]>(),new[]{new object[]{"Museum"}}}};var result=V.Parse(Json(Invoke(c,"Query",D("CommandText","synthetic"))));Need(V.Items(Read(result,"ResultSets")).Length==2&&V.Items(Read(result,"ResultSets.0.Rows")).Length==0);});
        foreach(var sample in new[]{("Object","Document",(object)null,"null"),("Json","Document",(object)"[1]","[1]"),("Object","Records",(object)new object[]{D("Id",false)},"[{\"Id\":false}]")})Check("Normalize"+sample.Item1+sample.Item2+sample.Item4,()=>{var c=new RecordingSqlConnection();Json(Invoke(c,"Write",D("Procedure","dbo.Ingest","Content",sample.Item3,"InputFormat",sample.Item1,"PayloadMode",sample.Item2)));Need((string)((SqlParameter)c.Command.Parameters[0]).Value==sample.Item4);});
        Check("CsvQuotedPayload",()=>{var c=new RecordingSqlConnection();Json(Invoke(c,"Write",D("Procedure","dbo.Ingest","Content","Id,Name\n1,\"A,B\"","InputFormat","Csv","ColumnSchema",D("Id","int"))));Need((string)((SqlParameter)c.Command.Parameters[0]).Value=="[{\"Id\":1,\"Name\":\"A,B\"}]");});
        Check("RecordsNullRejectedBeforeOpen",()=>{var c=new RecordingSqlConnection();Need(Invoke(c,"Write",D("Procedure","dbo.Ingest","Content",null)).Failure()&&c.Events.Count==0);});
        Check("DescriptorNullIsDbNull",()=>{var c=new RecordingSqlConnection();Json(Invoke(c,"Admin",D("CommandText","synthetic","Parameters",new object[]{D("Name","@P","SqlDbType","Int","Value",null)})));Need(((SqlParameter)c.Command.Parameters[0]).Value is DBNull);});
        Check("ScalarShorthandNullRejected",()=>{var c=new RecordingSqlConnection();Need(Invoke(c,"Admin",D("CommandText","synthetic","Parameters",D("@P",null))).Failure()&&!c.Events.Contains("execute nonquery"));});
        Check("DuplicateParameterNamesRejected",()=>{var c=new RecordingSqlConnection();Need(Invoke(c,"Admin",D("CommandText","synthetic","Parameters",new object[]{D("Name","@P","SqlDbType","Int","Value",1),D("Name","@p","SqlDbType","Int","Value",2)})).Failure()&&!c.Events.Contains("execute nonquery"));});
        Check("OutputStringRequiresSize",()=>{var c=new RecordingSqlConnection();Need(Invoke(c,"Admin",D("CommandText","synthetic","Parameters",new object[]{D("Name","@P","SqlDbType","NVarChar","Direction","Output")})).Failure());});
        Check("UnsupportedActivityNoFactory",()=>{var c=new RecordingSqlConnection();Need(Invoke(c,"Unknown",D()).Failure()&&c.Events.Count==0);});
    }
    static void Failures()
    {
        Check("WriteRollbackProof",()=>{var c=new RecordingSqlConnection{ThrowExecute=true};var s=Invoke(c,"Write",D("Procedure","dbo.Ingest","Content",new object[]{D("Id",1)}));Need(s.Failure()&&s.HasResult()&&c.Transaction.RolledBack);var proof=V.Parse((string)s.GetResult());Need((string)Read(proof,"Outcome")=="RolledBack"&&((string)Read(proof,"PayloadSha256")).Length==64&&Guid.TryParse((string)Read(proof,"InvocationId"),out _));Need(!Entries(s).Contains("secret"));});
        Check("RollbackUnknownNoProof",()=>{var c=new RecordingSqlConnection{ThrowExecute=true,ThrowRollback=true};var s=Invoke(c,"Write",D("Procedure","dbo.Ingest","Content",Array.Empty<object>()));Need(s.Failure()&&!s.HasResult()&&!c.Transaction.RolledBack);});
        Check("CommitUncertainNoRollbackSuccess",()=>{var c=new RecordingSqlConnection{ThrowCommit=true};var s=Invoke(c,"Write",D("Procedure","dbo.Ingest","Content",Array.Empty<object>()));Need(s.Failure()&&!s.HasResult()&&Entries(s).Contains("outcome is uncertain")&&c.Transaction.RolledBack);});
        Check("CommittedCleanupFailure",()=>{var c=new RecordingSqlConnection{ThrowDispose=true};var s=Invoke(c,"Admin",D("CommandText","synthetic"));Need(s.Failure()&&c.Transaction.Committed&&Entries(s).Contains("committed, but cleanup failed"));});
        Check("ReaderFailureCleanup",()=>{var c=new RecordingSqlConnection{ThrowReaderDispose=true};var s=Invoke(c,"Delete",D("CommandText","synthetic","ExpectResultSets",true));Need(s.Failure()&&c.Events.Contains("reader dispose")&&c.Events.Contains("command dispose")&&c.Events.Contains("session dispose")&&c.Transaction.RolledBack);});
        Check("OpenFailureRedactedAndDisposed",()=>{var c=new RecordingSqlConnection{ThrowOpen=true};var s=Invoke(c,"Query",D("CommandText","synthetic secret"));Need(s.Failure()&&!Entries(s).Contains("secret")&&string.Join(',',c.Events)=="open,session dispose");});
        Check("CommandFailurePrimaryPreserved",()=>{var c=new RecordingSqlConnection{ThrowExecute=true,ThrowCommandDispose=true};var s=Invoke(c,"Write",D("Procedure","dbo.Ingest","Content",Array.Empty<object>()));Need(s.Failure()&&s.HasResult()&&c.Events.Contains("rollback")&&c.Events.Contains("session dispose"));});
    }
}
