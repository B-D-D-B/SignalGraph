using System;
using System.Data;
using System.Data.SqlTypes;
using System.Linq;
using Microsoft.Data.SqlClient;
using SignalGraph;
using SovereignTrust.Adapters.Data;
using V = SignalGraph.ValueData;
using static DataChecks;

public static class HelperCases
{
    public static string Convert(object value,string operation="Query",int? affected=null,object output=null)=>AzureSqlJsonResult.Convert(operation,value,affected,output);
    public static void NativeRowMetadata()
    {
        Check("NoSmaClrThrowGetterNullAndTwoReads",()=>{var row=new NativeGetterRow(true);var parsed=V.Parse(Convert(row));Need(row.ReadCount()==2&&Read(parsed,"ResultSets.0.Rows.0.OwnedValue")==null);});
        Check("NoSmaChangingGetterSecondRead",()=>{var row=new NativeGetterRow(false);var parsed=V.Parse(Convert(row));Need(row.ReadCount()==2&&System.Convert.ToInt32(Read(parsed,"ResultSets.0.Rows.0.OwnedValue"))==2);});
        Check("NoSmaOwnReflectionEnvelopeOnly",()=>{var row=new NativeEnvelopeGetterRow();var parsed=V.Parse(Convert(row));Need(row.ReadCount()==2&&Read(parsed,"ResultSets.0.Rows.0.OwnedValue")==null);});
        Check("NoSmaRowVersusUnsupportedTableCell",()=>{var version=new Version(1,2);var parsed=V.Parse(Convert(version));Need(System.Convert.ToInt32(Read(parsed,"ResultSets.0.Rows.0.Major"))==1);var table=new DataTable("Cell");table.Columns.Add("Value",typeof(object));table.Rows.Add(new object[]{version});bool failed=false;try{Convert(table);}catch(ArgumentException){failed=true;}Need(failed);});
        Check("NoSmaAfterGetterMetadata",()=>Need(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name=="System.Management.Automation")));
    }
    public static void Focused()
    {
        NativeRowMetadata();
        foreach(string field in new[]{"Server","Database"})Check("FactoryMutation"+field+"Rejected",()=>{
            var connection=new RecordingSqlConnection();int calls=0;
            var adapter=new AzureSqlAdapter(builder=>{calls++;if(field=="Server"){builder.DataSource="wrong.database.windows.net";connection.Server=builder.DataSource;}else{builder.InitialCatalog="wrong_db";connection.Db=builder.InitialCatalog;}return connection;});
            Need(adapter.Construct(SqlCases.Config).Success());var result=adapter.Invoke("SQL","Admin",Signal.Start("c"),SqlCases.Plan(D("CommandText","synthetic")),Signal.Start("i"));
            Need(result.Failure()&&calls==1&&connection.Transaction==null&&connection.Command==null&&string.Join(',',connection.Events)=="open,session dispose");
        });
        Check("ServerCaseEquivalent",()=>{var c=new RecordingSqlConnection{Server="REVIEWED.DATABASE.WINDOWS.NET"};Need(SqlCases.Invoke(c,"Query",D("CommandText","synthetic")).Success());});
        Check("DatabaseCaseRejected",()=>{var c=new RecordingSqlConnection{Db="REVIEWED_DB"};Need(SqlCases.Invoke(c,"Query",D("CommandText","synthetic")).Failure()&&c.Transaction==null&&c.Command==null&&c.Events.Last()=="session dispose");});
        Check("ConfigurationReadPerInvocation",()=>{
            var config=D("Resource","first_db","Addresses",new object[]{"reviewed.database.windows.net"});int count=0;var a=new AzureSqlAdapter(b=>{count++;return new RecordingSqlConnection{Db=b.InitialCatalog,Server=b.DataSource};});Need(a.Construct(config).Success());
            foreach(string db in new[]{"first_db","next_db"}){config["Resource"]=db;Need(a.Invoke("SQL","Query",Signal.Start("c"),SqlCases.Plan(D("CommandText","synthetic")),Signal.Start("i")).Success());}Need(count==2);
        });
        string[] names={"BigInt","Binary","Bit","Char","Date","DateTime","DateTime2","DateTimeOffset","Decimal","Float","Image","Int","Money","NChar","NText","NVarChar","Real","SmallDateTime","SmallInt","SmallMoney","Text","Time","Timestamp","TinyInt","UniqueIdentifier","VarBinary","VarChar","Xml"};
        foreach(string name in names.Concat(new[]{"int","INT"}))Check("NamedType_"+name,()=>{var c=new RecordingSqlConnection();var result=SqlCases.Invoke(c,"Admin",D("CommandText","synthetic","Parameters",new object[]{D("Name","@P","SqlDbType",name,"Value",null)}));Need(result.Success(),Entries(result));Need(c.Command.Parameters.Count==1&&((SqlParameter)c.Command.Parameters[0]).SqlDbType==Enum.Parse<SqlDbType>(name,true));});
        foreach(object invalid in new object[]{"8","999",true,null,"Unknown","Structured","Udt","Variant"})Check("RejectType_"+(invalid?.ToString()??"null"),()=>{var c=new RecordingSqlConnection();var s=SqlCases.Invoke(c,"Admin",D("CommandText","synthetic","Parameters",new object[]{D("Name","@P","SqlDbType",invalid,"Value",1)}));Need(s.Failure()&&!c.Events.Any(x=>x.StartsWith("execute")));});
        Check("DuplicateNamesRejected",()=>{var c=new RecordingSqlConnection();Need(SqlCases.Invoke(c,"Admin",D("CommandText","synthetic","Parameters",new object[]{D("Name","@P","SqlDbType","Int","Value",1),D("Name","@p","SqlDbType","Int","Value",2)})).Failure()&&!c.Events.Any(x=>x.StartsWith("execute")));});
        Check("HelperHasNoSmaReferenceOrLoad",()=>{Need(!typeof(AzureSqlJsonResult).Assembly.GetReferencedAssemblies().Any(a=>a.Name=="System.Management.Automation"));Need(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name=="System.Management.Automation"));});
        Check("PureNativeScalarMetadataAndRows",()=>{var result=V.Parse(Convert("PUBLIC"));Need((string)Read(result,"ResultSets.0.Columns.0.Name")=="Length"&&System.Convert.ToInt32(Read(result,"ResultSets.0.Rows.0.Length"))==6);foreach(object v in new object[]{false,3.25,(char)'Q'}){var parsed=V.Parse(Convert(v));Need(V.Items(Read(parsed,"ResultSets.0.Columns")).Length==0&&V.Members(Read(parsed,"ResultSets.0.Rows.0")).Count()==0);}});
        Check("TableCellsKeepScalarValues",()=>{var t=new DataTable("Cells");t.Columns.Add("Text",typeof(string));t.Columns.Add("Flag",typeof(bool));t.Columns.Add("Number",typeof(double));t.Columns.Add("Character",typeof(char));t.Rows.Add("PUBLIC",false,3.25,'Q');var p=V.Parse(Convert(t));Need((string)Read(p,"ResultSets.0.Rows.0.Text")=="PUBLIC"&&(bool)Read(p,"ResultSets.0.Rows.0.Flag")==false&&System.Convert.ToDouble(Read(p,"ResultSets.0.Rows.0.Number"))==3.25&&(string)Read(p,"ResultSets.0.Rows.0.Character")=="Q");});
        Check("PureNativeGuidDefaultMetadata",()=>{var p=V.Parse(Convert(Guid.Parse("01234567-89ab-cdef-0123-456789abcdef")));Need((string)Read(p,"ResultSets.0.Columns.0.Name")=="Guid");});
        Check("PureNativeDateTimeDefaultMetadata",()=>{var p=V.Parse(Convert(new DateTime(2024,1,2,3,4,5,DateTimeKind.Utc)));Need((string)Read(p,"ResultSets.0.Columns.0.Name")=="DateTime");});
        Check("NoSmaAfterNativeConversion",()=>Need(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name=="System.Management.Automation")));
    }
}

public sealed class NativeGetterRow
{
    private int count;private readonly bool fail;
    public NativeGetterRow(bool fail){this.fail = fail;}
    public object OwnedValue {get{count++;if(fail)throw new InvalidOperationException("OwnedClrGetterFailure");return count;}}
    public int ReadCount()=>count;
}
public sealed class NativeEnvelopeGetterRow
{
    private int count;
    public object OwnedValue {get{count++;throw new System.Reflection.TargetInvocationException(new InvalidOperationException("OwnedNestedEnvelope"));}}
    public int ReadCount()=>count;
}