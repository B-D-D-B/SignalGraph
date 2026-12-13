using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using SignalGraph;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Data.DataValues;

namespace SovereignTrust.Adapters.Data;

internal static class SqlInput
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;
    internal static object ConvertColumn(object value, string type)
    {
        if (value == null)
        {
            return null;
        }
        string text = value is IFormattable f ? f.ToString(null, C) : Text(value);
        return type.ToLowerInvariant() switch
        {
            "string" or "nvarchar" or "varchar" or "text" => Text(value),
            "int" or "int32" => int.Parse(text, NumberStyles.Integer, C),
            "long" or "int64" or "bigint" => long.Parse(text, NumberStyles.Integer, C),
            "decimal" or "numeric" => decimal.Parse(text, NumberStyles.Number, C),
            "double" or "float" => double.Parse(text, NumberStyles.Float, C),
            "bool" or "boolean" or "bit" => value is bool b ? b : text == "1" ? true : text == "0" ? false : bool.Parse(text),
            "date" or "datetime" or "datetime2" or "datetimeoffset" => value is DateTimeOffset d ? d : DateTimeOffset.Parse(text, C),
            _ => throw new ArgumentException("Unsupported ColumnSchema type.")
        };
    }
    internal static string Normalize(object config, Signal item, Signal op)
    {
        bool has = Has(config, "Content"), path = Has(config, "ContentPath");
        if (has == path)
        {
            throw new ArgumentException("Exactly one content source required.");
        }
        object content = Get(config, "Content");
        if (path)
        {
            if (Get(config, "ContentPath") is not string p || string.IsNullOrWhiteSpace(p) || !Paths.TryRead(item, p, out content))
            {
                throw new ArgumentException("ContentPath failed.");
            }
        }
        string format = S(config, "InputFormat", "Object"), mode = S(config, "PayloadMode", "Records");
        if (!new[] { "Object", "Json", "Csv" }.Contains(format, StringComparer.OrdinalIgnoreCase) || !new[] { "Records", "Document" }.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid write format.");
        }
        var delimiter = Get(config, "Delimiter", ",");
        if (delimiter is not string delim || delim.Length != 1)
        {
            throw new ArgumentException("Invalid delimiter.");
        }
        if (format.Equals("Json", StringComparison.OrdinalIgnoreCase) && content is string json)
        {
            content = V.Parse(json);
        }
        if (format.Equals("Csv", StringComparison.OrdinalIgnoreCase))
        {
            if (mode.Equals("Document", StringComparison.OrdinalIgnoreCase) || content is not string csv)
            {
                throw new ArgumentException("Invalid CSV.");
            }
            content = Csv(csv, delim[0]);
        }
        if (mode.Equals("Document", StringComparison.OrdinalIgnoreCase))
        {
            return V.Json(content);
        }
        if (content == null)
        {
            throw new ArgumentException("Records content cannot be null.");
        }
        var schema = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var raw = Get(config, "ColumnSchema");
        if (raw != null)
        {
            if (Structured(raw))
            {
                foreach (var pair in V.Members(raw))
                {
                    if (pair.Value is not string t || string.IsNullOrWhiteSpace(t))
                    {
                        throw new ArgumentException("Invalid schema.");
                    }
                    schema.Add(pair.Key, t);
                }
            }
            else if (raw is IEnumerable && raw is not string)
            {
                foreach (var d in A(raw))
                {
                    if (Get(d, "Name") is not string n || string.IsNullOrWhiteSpace(n) || Get(d, "Type") is not string t)
                    {
                        throw new ArgumentException("Invalid schema descriptor.");
                    }
                    schema.Add(n, t);
                }
            }
            else
            {
                throw new ArgumentException("Invalid schema.");
            }
            var allowed = "string nvarchar varchar text int int32 long int64 bigint decimal numeric double float bool boolean bit date datetime datetime2 datetimeoffset".Split(' ');
            if (schema.Values.Any(t => !allowed.Contains(t, StringComparer.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Invalid schema type.");
            }
        }
        var rows = new List<object>();
        var items = content is IEnumerable && content is not string && !Structured(content) ? A(content) : new[] { content };
        foreach (var row in items)
        {
            if (!Structured(row))
            {
                throw new ArgumentException("Records require object rows.");
            }
            var prepared = V.Members(row).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var col in schema)
            {
                if (prepared.ContainsKey(col.Key))
                {
                    prepared[col.Key] = ConvertColumn(prepared[col.Key], col.Value);
                }
            }
            rows.Add(prepared);
        }
        return V.Json(rows.ToArray());
    }
    // RFC-style quoted fields, including embedded delimiters, quotes and line breaks.
    static object[] Csv(string text, char delimiter)
    {
        var records = new List<string[]>();
        var cells = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (character == '"')
            {
                if (quoted && index + 1 < text.Length && text[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (!quoted && character == delimiter)
            {
                cells.Add(field.ToString());
                field.Clear();
            }
            else if (!quoted && (character == '\r' || character == '\n'))
            {
                if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                }
                cells.Add(field.ToString());
                field.Clear();
                records.Add(cells.ToArray());
                cells.Clear();
            }
            else
            {
                field.Append(character);
            }
        }
        if (quoted)
        {
            throw new ArgumentException("Unclosed CSV quote.");
        }
        if (field.Length > 0 || cells.Count > 0)
        {
            cells.Add(field.ToString());
            records.Add(cells.ToArray());
        }
        if (records.Count == 0)
        {
            return Array.Empty<object>();
        }
        var headers = records[0];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < headers.Length; index++)
        {
            if (headers[index].Length == 0)
            {
                headers[index] = "H" + (index + 1);
            }
            if (!names.Add(headers[index]))
            {
                throw new ArgumentException("Duplicate CSV header.");
            }
        }
        return records.Skip(1).Select(r => (object)headers.Select((h, index) => (h, v: index < r.Length ? (object)r[index] : null)).ToDictionary(p => p.h, p => p.v, StringComparer.OrdinalIgnoreCase)).ToArray();
    }
    internal static object ParameterValue(object value, SqlDbType type)
    {
        if (value == null || value is DBNull)
        {
            return DBNull.Value;
        }
        try
        {
            if (type is SqlDbType.Binary or SqlDbType.VarBinary or SqlDbType.Image or SqlDbType.Timestamp)
            {
                return value is byte[] bytes ? bytes : value is string str ? Convert.FromBase64String(str) : throw new ArgumentException();
            }
            if (Structured(value) || value is IEnumerable && value is not string)
            {
                throw new ArgumentException();
            }
            string s = value is IFormattable f ? f.ToString(null, C) : Text(value);
            return type switch
            {
                SqlDbType.NVarChar or SqlDbType.VarChar or SqlDbType.NChar or SqlDbType.Char or SqlDbType.Text or SqlDbType.NText or SqlDbType.Xml => Text(value),
                SqlDbType.Bit => value is bool b ? b : s == "1" ? true : s == "0" ? false : bool.Parse(s),
                SqlDbType.TinyInt => byte.Parse(s, NumberStyles.Integer, C),
                SqlDbType.SmallInt => short.Parse(s, NumberStyles.Integer, C),
                SqlDbType.Int => int.Parse(s, NumberStyles.Integer, C),
                SqlDbType.BigInt => long.Parse(s, NumberStyles.Integer, C),
                SqlDbType.Decimal or SqlDbType.Money or SqlDbType.SmallMoney => decimal.Parse(s, NumberStyles.Number, C),
                SqlDbType.Real => float.Parse(s, NumberStyles.Float, C),
                SqlDbType.Float => double.Parse(s, NumberStyles.Float, C),
                SqlDbType.UniqueIdentifier => Guid.Parse(s),
                SqlDbType.Date or SqlDbType.DateTime or SqlDbType.DateTime2 or SqlDbType.SmallDateTime => value is DateTime date ? date : DateTime.Parse(s, C, DateTimeStyles.RoundtripKind),
                SqlDbType.DateTimeOffset => value is DateTimeOffset offset ? offset : DateTimeOffset.Parse(s, C, DateTimeStyles.RoundtripKind),
                SqlDbType.Time => value is TimeSpan time ? time : TimeSpan.Parse(s, C),
                _ => throw new ArgumentException()
            };
        }
        catch { throw new ArgumentException("Azure SQL parameter value cannot be converted to " + type + "."); }
    }
    internal static SqlParameter Parameter(object d)
    {
        var supported = new[] { "BigInt", "Binary", "Bit", "Char", "Date", "DateTime", "DateTime2", "DateTimeOffset", "Decimal", "Float", "Image", "Int", "Money", "NChar", "NText", "NVarChar", "Real", "SmallDateTime", "SmallInt", "SmallMoney", "Text", "Time", "Timestamp", "TinyInt", "UniqueIdentifier", "VarBinary", "VarChar", "Xml" };
        if (Get(d, "Name") is not string name || !Regex.IsMatch(name, @"^@[A-Za-z_][A-Za-z0-9_]*$") || Get(d, "SqlDbType") is not string type || !supported.Contains(type, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid SQL parameter descriptor.");
        }
        var sql = Enum.Parse<SqlDbType>(type, true);
        string dir = S(d, "Direction", "Input");
        if (!new[] { "Input", "Output", "InputOutput", "ReturnValue" }.Contains(dir, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid parameter direction.");
        }
        var direction = Enum.Parse<ParameterDirection>(dir, true);
        if (direction is ParameterDirection.Input or ParameterDirection.InputOutput && !Has(d, "Value"))
        {
            throw new ArgumentException("Value required.");
        }
        var p = new SqlParameter(name, sql) { Direction = direction };
        if (Has(d, "Size"))
        {
            p.Size = Int(Get(d, "Size"), -1, int.MaxValue);
            if (p.Size == 0 || p.Size == -1 && sql is not (SqlDbType.NVarChar or SqlDbType.VarChar or SqlDbType.VarBinary))
            {
                throw new ArgumentException("Invalid size.");
            }
        }
        if (Has(d, "Precision"))
        {
            p.Precision = (byte)Int(Get(d, "Precision"), 1, 38);
        }
        if (Has(d, "Scale"))
        {
            p.Scale = (byte)Int(Get(d, "Scale"), 0, 38);
        }
        if (p.Precision != 0 && p.Scale > p.Precision)
        {
            throw new ArgumentException("Invalid scale.");
        }
        if (direction != ParameterDirection.Input && sql is SqlDbType.NVarChar or SqlDbType.VarChar or SqlDbType.VarBinary or SqlDbType.NChar or SqlDbType.Char or SqlDbType.Binary && p.Size == 0)
        {
            throw new ArgumentException("Output size required.");
        }
        p.Value = ParameterValue(Get(d, "Value"), sql);
        return p;
    }
    internal static void Parameters(System.Data.Common.DbCommand command, object value)
    {
        if (value == null)
        {
            return;
        }
        var ds = new List<object>();
        if (Structured(value) && !(Has(value, "Name") && Has(value, "SqlDbType")))
        {
            foreach (var kv in V.Members(value))
            {
                object v = kv.Value;
                string t = v switch
                {
                    string => "NVarChar",
                    bool => "Bit",
                    byte => "TinyInt",
                    short => "SmallInt",
                    int => "Int",
                    long => "BigInt",
                    decimal => "Decimal",
                    float => "Real",
                    double => "Float",
                    Guid => "UniqueIdentifier",
                    DateTime => "DateTime2",
                    DateTimeOffset => "DateTimeOffset",
                    TimeSpan => "Time",
                    byte[] => "VarBinary",
                    _ => throw new ArgumentException("Scalar parameter shorthand requires nonnull supported value.")
                };
                ds.Add(D("Name", kv.Key, "SqlDbType", t, "Value", v));
            }
        }
        else if (Structured(value))
        {
            ds.Add(value);
        }
        else if (value is IEnumerable && value is not string)
        {
            ds.AddRange(A(value));
        }
        else
        {
            throw new ArgumentException("Invalid parameters.");
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in ds)
        {
            var p = Parameter(d);
            if (!names.Add(p.ParameterName))
            {
                throw new ArgumentException("Duplicate parameter.");
            }
            command.Parameters.Add(p);
        }
    }
}
