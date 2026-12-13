using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using System.Data.SqlTypes;
using System.Linq;
using Microsoft.Data.SqlClient;

public sealed class RecordingSqlConnection : DbConnection
{
    public readonly List<string> Events=new();
    public string Server="reviewed.database.windows.net",Db="reviewed_db";
    public bool ThrowOpen,ThrowBegin,ThrowCommit,ThrowRollback,ThrowDispose,ThrowExecute,ThrowReaderDispose,ThrowCommandDispose;
    public int Affected=2;
    public RecordingSqlCommand Command;
    public RecordingSqlTransaction Transaction;
    public Action<RecordingSqlCommand> AfterReaderClose;
    public Column[][] Columns={new[]{new Column("Id","int",typeof(int))}};
    public object[][][] Rows={new[]{new object[]{7}}};
    ConnectionState state;
    public override string ConnectionString{get;set;}="";
    public override string Database=>Db;
    public override string DataSource=>Server;
    public override string ServerVersion=>"synthetic";
    public override ConnectionState State=>state;
    public override void Open(){Events.Add("open");if(ThrowOpen)throw new InvalidOperationException("synthetic secret open");state=ConnectionState.Open;}
    public override void Close(){state=ConnectionState.Closed;Events.Add("close");}
    public override void ChangeDatabase(string value)=>throw new InvalidOperationException("Unexpected database mutation.");
    protected override DbTransaction BeginDbTransaction(IsolationLevel level){Events.Add("begin");if(ThrowBegin)throw new InvalidOperationException("synthetic begin");return Transaction=new RecordingSqlTransaction(this);}
    protected override DbCommand CreateDbCommand()=>Command=new RecordingSqlCommand(this);
    protected override void Dispose(bool disposing){if(disposing){Events.Add("session dispose");state=ConnectionState.Closed;if(ThrowDispose)throw new InvalidOperationException("synthetic secret cleanup");}}
}
public sealed class RecordingSqlTransaction : DbTransaction
{
    readonly RecordingSqlConnection c;
    public bool Committed,RolledBack;
    public RecordingSqlTransaction(RecordingSqlConnection connection){c=connection;}
    public override IsolationLevel IsolationLevel=>IsolationLevel.ReadCommitted;
    protected override DbConnection DbConnection=>c;
    public override void Commit(){c.Events.Add("commit");if(c.ThrowCommit)throw new InvalidOperationException("synthetic secret commit");Committed=true;}
    public override void Rollback(){c.Events.Add("rollback");if(c.ThrowRollback)throw new InvalidOperationException("synthetic secret rollback");RolledBack=true;}
    protected override void Dispose(bool disposing){if(disposing)c.Events.Add("transaction dispose");}
}
public sealed class RecordingSqlCommand : DbCommand
{
    public readonly RecordingSqlConnection Owner;
    readonly RecordingParameters parameters=new();
    public RecordingSqlCommand(RecordingSqlConnection owner){Owner=owner;}
    public override string CommandText{get;set;}="";
    public override int CommandTimeout{get;set;}
    public override CommandType CommandType{get;set;}
    public override bool DesignTimeVisible{get;set;}
    public override UpdateRowSource UpdatedRowSource{get;set;}
    protected override DbConnection DbConnection{get=>Owner;set=>throw new InvalidOperationException();}
    protected override DbTransaction DbTransaction{get;set;}
    protected override DbParameterCollection DbParameterCollection=>parameters;
    public override void Cancel(){Owner.Events.Add("cancel");}
    public override int ExecuteNonQuery(){Owner.Events.Add("execute nonquery");if(Owner.ThrowExecute)throw new InvalidOperationException("synthetic secret command");return Owner.Affected;}
    public override object ExecuteScalar()=>throw new InvalidOperationException("Unexpected scalar execution.");
    public override void Prepare()=>throw new InvalidOperationException("Unexpected prepare.");
    protected override DbParameter CreateDbParameter()=>new SqlParameter();
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior){Owner.Events.Add("execute reader");if(Owner.ThrowExecute)throw new InvalidOperationException("synthetic secret command");return new RecordingSqlReader(this);}
    protected override void Dispose(bool disposing){if(disposing){Owner.Events.Add("command dispose");if(Owner.ThrowCommandDispose)throw new InvalidOperationException("synthetic secret command cleanup");}}
}
public sealed class RecordingParameters : DbParameterCollection
{
    readonly List<DbParameter> items=new();
    public override int Count=>items.Count;public override object SyncRoot=>this;
    public override int Add(object value){if(value is not SqlParameter p)throw new ArgumentException("Real public SqlParameter required.");items.Add(p);return items.Count-1;}
    public override void AddRange(Array values){foreach(var p in values)Add(p);}
    public override void Clear()=>items.Clear();
    public override bool Contains(object value)=>items.Contains((DbParameter)value);
    public override bool Contains(string value)=>IndexOf(value)>=0;
    public override void CopyTo(Array array,int index)=>((ICollection)items).CopyTo(array,index);
    public override IEnumerator GetEnumerator()=>items.GetEnumerator();
    public override int IndexOf(object value)=>items.IndexOf((DbParameter)value);
    public override int IndexOf(string name)=>items.FindIndex(p=>p.ParameterName.Equals(name,StringComparison.OrdinalIgnoreCase));
    public override void Insert(int index,object value)=>items.Insert(index,(DbParameter)value);
    public override void Remove(object value)=>items.Remove((DbParameter)value);
    public override void RemoveAt(int index)=>items.RemoveAt(index);
    public override void RemoveAt(string name)=>RemoveAt(IndexOf(name));
    protected override DbParameter GetParameter(int index)=>items[index];
    protected override DbParameter GetParameter(string name)=>items[IndexOf(name)];
    protected override void SetParameter(int index,DbParameter value)=>items[index]=value;
    protected override void SetParameter(string name,DbParameter value)=>items[IndexOf(name)]=value;
}
public sealed class Column : DbColumn
{
    public Column(string name,string sqlType,Type type,int? precision=null,int? scale=null){ColumnName=name;DataTypeName=sqlType;DataType=type;AllowDBNull=true;NumericPrecision=precision;NumericScale=scale;}
}
public sealed class RecordingSqlReader : DbDataReader,IDbColumnSchemaGenerator
{
    readonly RecordingSqlCommand command;int set,row=-1;bool closed;
    RecordingSqlConnection C=>command.Owner;
    public int ProviderReads;
    public RecordingSqlReader(RecordingSqlCommand cmd){command=cmd;}
    public ReadOnlyCollection<DbColumn> GetColumnSchema()=>Array.AsReadOnly(C.Columns[set].Cast<DbColumn>().ToArray());
    public override int FieldCount=>C.Columns[set].Length;
    public override bool HasRows=>C.Rows[set].Length>0;
    public override bool IsClosed=>closed;
    public override int RecordsAffected=>C.Affected;
    public override int Depth=>0;
    public override object this[int ordinal]=>GetValue(ordinal);
    public override object this[string name]=>GetValue(GetOrdinal(name));
    public override bool Read()=>++row<C.Rows[set].Length;
    public override bool NextResult(){set++;row=-1;return set<C.Rows.Length;}
    public override string GetName(int ordinal)=>C.Columns[set][ordinal].ColumnName;
    public override string GetDataTypeName(int ordinal)=>C.Columns[set][ordinal].DataTypeName;
    public override Type GetFieldType(int ordinal)=>C.Columns[set][ordinal].DataType;
    public override int GetOrdinal(string name)=>Array.FindIndex(C.Columns[set],c=>c.ColumnName==name);
    object Cell(int ordinal)=>C.Rows[set][row][ordinal];
    public override object GetValue(int ordinal){var value=Cell(ordinal);if(value is SqlDecimal)throw new OverflowException("Use provider-specific SQL decimal getter.");return value;}
    public override object GetProviderSpecificValue(int ordinal){ProviderReads++;return Cell(ordinal);}
    public SqlDecimal GetSqlDecimal(int ordinal){ProviderReads++;return (SqlDecimal)Cell(ordinal);}
    public object GetSqlValue(int ordinal){ProviderReads++;return Cell(ordinal);}
    public override bool IsDBNull(int ordinal)=>Cell(ordinal)==null||Cell(ordinal) is DBNull||Cell(ordinal) is INullable n&&n.IsNull;
    public override int GetValues(object[] values){int n=Math.Min(values.Length,FieldCount);for(int i=0;i<n;i++)values[i]=GetValue(i);return n;}
    public override IEnumerator GetEnumerator()=>throw new NotSupportedException();
    public override bool GetBoolean(int i)=>(bool)GetValue(i);public override byte GetByte(int i)=>(byte)GetValue(i);public override char GetChar(int i)=>(char)GetValue(i);
    public override DateTime GetDateTime(int i)=>(DateTime)GetValue(i);public override decimal GetDecimal(int i)=>(decimal)GetValue(i);public override double GetDouble(int i)=>(double)GetValue(i);public override float GetFloat(int i)=>(float)GetValue(i);public override Guid GetGuid(int i)=>(Guid)GetValue(i);public override short GetInt16(int i)=>(short)GetValue(i);public override int GetInt32(int i)=>(int)GetValue(i);public override long GetInt64(int i)=>(long)GetValue(i);public override string GetString(int i)=>(string)GetValue(i);
    public override long GetBytes(int i,long offset,byte[] buffer,int bufferOffset,int length)=>throw new NotSupportedException();public override long GetChars(int i,long offset,char[] buffer,int bufferOffset,int length)=>throw new NotSupportedException();
    public override void Close()=>Dispose();
    protected override void Dispose(bool disposing){if(disposing&&!closed){closed=true;C.Events.Add("reader dispose");C.AfterReaderClose?.Invoke(command);if(C.ThrowReaderDispose)throw new InvalidOperationException("synthetic secret reader cleanup");}}
}
