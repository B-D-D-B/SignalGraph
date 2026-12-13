using System;
using System.Collections;
using System.Collections.Generic;
using System.Data.Common;
using System.Data.SqlTypes;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Microsoft.Data.SqlClient;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Data.DataValues;

namespace SovereignTrust.Adapters.Data;

internal static class SqlResults
{
    internal static object Value(object value)
    {

        if (value == null || value is DBNull || value is INullable n && n.IsNull)
        {
            return null;
        }
        if (value is SqlDecimal sd)
        {
            return sd.ToString();
        }
        if (value is byte[] bytes)
        {
            return Convert.ToBase64String(bytes);
        }
        if (value is DateTime dt)
        {
            return (dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime()).ToString("o", CultureInfo.InvariantCulture);
        }
        if (value is DateTimeOffset offset)
        {
            return offset.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        }
        if (value is decimal dec)
        {
            return dec.ToString(CultureInfo.InvariantCulture);
        }
        if (value is BigInteger big)
        {
            return big > 9007199254740991L || big < -9007199254740991L ? big.ToString(CultureInfo.InvariantCulture) : (object)(long)big;
        }
        if (value is long or ulong or int or uint or short or ushort or byte or sbyte)
        {
            decimal num = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            return num > 9007199254740991L || num < -9007199254740991L ? Convert.ToString(value, CultureInfo.InvariantCulture) : value;
        }
        if (value is Guid id)
        {
            return id.ToString("D").ToLowerInvariant();
        }
        if (value is TimeSpan span)
        {
            return System.Xml.XmlConvert.ToString(span);
        }
        if (value is DateOnly date)
        {
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        if (value is TimeOnly time)
        {
            return time.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
        }
        if (value is double d && !double.IsFinite(d))
        {
            return d.ToString(CultureInfo.InvariantCulture);
        }
        if (value is float f && !float.IsFinite(f))
        {
            return f.ToString(CultureInfo.InvariantCulture);
        }
        if (Structured(value))
        {
            return V.Members(value).ToDictionary(p => p.Key, p => Value(p.Value), StringComparer.Ordinal);
        }
        if (value is IEnumerable sequence && value is not string)
        {
            return sequence.Cast<object>().Select(Value).ToArray();
        }
        if (value is string or bool or double or float or char)
        {
            return value;
        }
        throw new ArgumentException("Azure SQL result contains an unsupported value type.");
    }
    internal static object Output(DbCommand command)
    {
        var output = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (SqlParameter p in command.Parameters)
        {
            if (p.Direction != System.Data.ParameterDirection.Input)
            {
                output.Add(p.ParameterName, Value(p.SqlDbType == System.Data.SqlDbType.Decimal ? p.SqlValue : p.Value));
            }
        }
        return output;
    }
    internal static string TypeName(Type type)
    {
        if (type == typeof(short))
        {
            return "smallint";
        }
        if (type == typeof(int))
        {
            return "int";
        }
        if (type == typeof(long))
        {
            return "bigint";
        }
        if (type == typeof(ushort))
        {
            return "int";
        }
        if (type == typeof(uint))
        {
            return "bigint";
        }
        if (type == typeof(ulong))
        {
            return "decimal";
        }
        if (type == typeof(bool))
        {
            return "bit";
        }
        if (type == typeof(byte))
        {
            return "tinyint";
        }
        if (type == typeof(decimal))
        {
            return "decimal";
        }
        if (type == typeof(double))
        {
            return "float";
        }
        if (type == typeof(float))
        {
            return "real";
        }
        if (type == typeof(DateTime))
        {
            return "datetime2";
        }
        if (type == typeof(DateTimeOffset))
        {
            return "datetimeoffset";
        }
        if (type == typeof(Guid))
        {
            return "uniqueidentifier";
        }
        if (type == typeof(byte[]))
        {
            return "varbinary";
        }
        return "nvarchar";
    }
    static object[] Read(DbDataReader reader)
    {
        var sets = new List<object>();
        int index = 0;
        do
        {
            var schema = reader.GetColumnSchema();
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new string[reader.FieldCount];
            var types = new string[reader.FieldCount];
            var columns = new List<object>();
            for (int columnIndex = 0; columnIndex < reader.FieldCount; columnIndex++)
            {
                var s = reader.GetName(columnIndex);
                if (!string.IsNullOrWhiteSpace(s))
                {
                    reserved.Add(s);
                }
            }
            for (int columnIndex = 0; columnIndex < reader.FieldCount; columnIndex++)
            {
                var source = reader.GetName(columnIndex);
                string name = source;
                if (string.IsNullOrWhiteSpace(source) || !assigned.Add(source))
                {
                    string basis = string.IsNullOrWhiteSpace(source) ? "Column" + (columnIndex + 1) : source;
                    name = basis;
                    int suffix = 2;
                    while (reserved.Contains(name) || assigned.Contains(name))
                    {
                        name = basis + "_" + suffix++;
                    }
                    assigned.Add(name);
                }
                names[columnIndex] = name;
                var columnSchema = schema[columnIndex];
                types[columnIndex] = string.IsNullOrWhiteSpace(columnSchema.DataTypeName) ? TypeName(reader.GetFieldType(columnIndex)) : columnSchema.DataTypeName;
                columns.Add(D("Name", name, "SourceName", source, "Type", types[columnIndex], "Ordinal", columnIndex, "AllowDBNull", columnSchema.AllowDBNull, "Precision", columnSchema.NumericPrecision, "Scale", columnSchema.NumericScale));
            }
            var rows = new List<object>();
            while (reader.Read())
            {
                var row = new Dictionary<string, object>(StringComparer.Ordinal);
                for (int columnIndex = 0; columnIndex < reader.FieldCount; columnIndex++)
                {
                    object value;
                    if (types[columnIndex].Equals("decimal", StringComparison.OrdinalIgnoreCase) || types[columnIndex].Equals("numeric", StringComparison.OrdinalIgnoreCase))
                    {
                        value = reader.IsDBNull(columnIndex) ? DBNull.Value : reader is SqlDataReader sql ? sql.GetSqlDecimal(columnIndex) : reader.GetProviderSpecificValue(columnIndex);
                    }
                    else if (types[columnIndex].Equals("sql_variant", StringComparison.OrdinalIgnoreCase))
                    {
                        var pv = reader.IsDBNull(columnIndex) ? DBNull.Value : reader.GetProviderSpecificValue(columnIndex);
                        value = pv is SqlDecimal || pv is DBNull ? pv : reader.GetValue(columnIndex);
                    }
                    else
                    {
                        value = reader.GetValue(columnIndex);
                    }
                    row.Add(names[columnIndex], Value(value));
                }
                rows.Add(row);
            }
            sets.Add(D("Name", index++ == 0 ? "Table" : "Table" + index, "Columns", columns.ToArray(), "Rows", rows.ToArray()));
        } while (reader.NextResult());
        return sets.ToArray();
    }
    internal static string Reader(DbCommand command, string operation)
    {
        DbDataReader reader = null;
        Exception failure = null;
        object[] sets = null;
        int affected = -1;
        try
        {
            reader = command.ExecuteReader() ?? throw new InvalidOperationException("No reader.");
            sets = Read(reader);
            affected = reader.RecordsAffected;
        }
        catch (Exception e) { failure = e; throw; }
        finally
        {
            if (reader != null)
            {
                try
                {
                    reader.Dispose();
                }
                catch
                {
                    if (failure == null)
                    {
                        throw;
                    }
                }
            }
        }
        return Envelope(operation, affected, Output(command), sets);
    }
    internal static string Envelope(string operation, int affected, object output, object[] sets) => AzureSqlJsonResult.Convert(operation, D("RowsAffected", affected == -1 ? null : (object)affected, "OutputParameters", output, "ResultSets", sets));
}
