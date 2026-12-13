using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Reflection;
using System.Data.SqlTypes;
using System.Numerics;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Data.DataValues;

namespace SovereignTrust.Adapters.Data;

// Row and reader execution share native scalar/type conversion;
// this class owns the result-envelope shapes.
public static class AzureSqlJsonResult
{
    public static string Convert(string operation, object value,
        int? defaultRowsAffected = null, object outputParameters = null)
    {
        if (!new[] { "Write", "Query", "Delete", "Admin" }.Contains(operation, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Unsupported Azure SQL result operation.");
        object originalValue = value;
        
        object affected = defaultRowsAffected;
        var inputSets = new List<object>();
        if (value != null && Has(originalValue, "ResultSets"))
        {
            if (Has(originalValue, "RowsAffected")) affected = Get(originalValue, "RowsAffected");
            if (Has(originalValue, "OutputParameters")) outputParameters = Get(originalValue, "OutputParameters");
            var declared = Get(originalValue, "ResultSets");
            inputSets.AddRange(DeclaredSets(declared));
        }
        else if (value is DataSet dataSet)
            foreach (DataTable table in dataSet.Tables) inputSets.Add(table);
        else if (value is DataTable || value is DataRow)
            inputSets.Add(originalValue);
        else if (value is object[] array && array.Length > 0 && array[0] is DataRow)
            inputSets.Add(array);
        else if (operation.Equals("Delete", StringComparison.OrdinalIgnoreCase) && value is ValueType)
            affected = System.Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        else if (value != null)
            inputSets.Add(originalValue);

        var sets = new List<object>();
        for (int i = 0; i < inputSets.Count; i++)
        {
            var table = inputSets[i] as DataTable;
            var defaultName = table != null && !string.IsNullOrWhiteSpace(table.TableName)
                ? table.TableName : i == 0 ? "Table" : "Table" + (i + 1);
            sets.Add(ResultSet(inputSets[i], defaultName));
        }
        return V.Json(D("Operation", operation,
            "RowsAffected", SqlResults.Value(affected),
            "OutputParameters", SqlResults.Value(outputParameters ?? D()),
            "ResultSets", sets.ToArray()));
    }

    static object Column(DataColumn column) => D(
        "Name", column.ColumnName, "SourceName", column.ColumnName,
        "Type", SqlResults.TypeName(column.DataType), "Ordinal", column.Ordinal,
        "AllowDBNull", column.AllowDBNull, "Precision", null, "Scale", null);

    // The source assigns an if-statement's pipeline output, then either keeps
    // an assigned DataTable or foreach-enumerates that assignment. Singleton
    // null therefore disappears, while null slots in multi-output arrays stay.
    // A directly returned DataTable emits its rows before this assignment.
    static object[] DeclaredSets(object declared)
    {
        var emitted = DeclarationOutput(declared);
        if (emitted.Length == 0) return emitted;
        object assigned = emitted.Length == 1 ? emitted[0] : emitted;
        return assigned is DataTable ? new[] { assigned } : DeclarationOutput(assigned);
    }

    static object[] DeclarationOutput(object value)
    {
        var basis = value;
        if (basis == null) return Array.Empty<object>();
        if (basis is DataTable table) return table.Rows.Cast<object>().ToArray();
        return basis is IEnumerable sequence && basis is not string && basis is not IDictionary
            ? sequence.Cast<object>().ToArray() : new[] { value };
    }

    // The source's @($Value) / pipeline-returned explicit null is one item.
    // This is intentionally separate from foreach over null ResultSets (zero).
    static object[] PipelineItems(object value)
    {
        var basis = value;
        return basis is IEnumerable sequence && basis is not string && basis is not IDictionary
            ? sequence.Cast<object>().ToArray() : new[] { value };
    }

    // SQL rows also expose ordinary CLR properties and fields, whereas
    // ValueData.Members enumerates dictionary data only.
    static IEnumerable<(string Name, Func<object> Read)> RowProperties(object row)
    {
        var basis = row;
        if (basis == null) yield break;
        if (basis is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
                yield return (Text(entry.Key), () => entry.Value);
            yield break;
        }

        // Retain the established native scalar extensions and CLR members.
        if (basis is DateTime date)
            yield return ("DateTime", () => date.ToLongDateString() + " " + date.ToLongTimeString());
        if (basis is Guid id) yield return ("Guid", () => id.ToString());
        foreach (var property in basis.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
            if (property.GetMethod != null && property.GetIndexParameters().Length == 0)
                yield return (property.Name, () => ReadProperty(property, basis));
        foreach (var field in basis.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public))
            yield return (field.Name, () => field.GetValue(basis));
    }

    // Native row getter failures produce null. Metadata lookup, conversion,
    // enumeration and caller failures remain outside this narrow boundary.
    static object ReadProperty(PropertyInfo property, object owner)
    {
        try { return property.GetValue(owner); }
        catch (TargetInvocationException reflection) when (reflection.InnerException != null)
        {
            return null;
        }
    }

    // Keep each dictionary's comparer and case-insensitive CLR member lookup
    // local to this result helper.
    static bool Has(object host, string name)
    {
        if (host is IDictionary dictionary) return dictionary.Contains(name);
        return RowProperties(host).Any(property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
    static object Get(object host, string name, object fallback = null)
    {
        if (host is IDictionary dictionary)
            return dictionary.Contains(name) ? dictionary[name] : fallback;
        foreach (var property in RowProperties(host))
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return property.Read();
        return fallback;
    }
    static string S(object host, string name, string fallback = "") => Text(Get(host, name, fallback));

    // Generic/explicit Rows values traverse the source pipeline's object-row
    // branch. Preserve its earlier scalar/container cases, then adapt only row
    // properties. Ordinary DataTable cells and reader values keep SqlResults.Value.
    static object PipelineRowValue(object row)
    {
        var basis = row;
        if (basis == null || basis is DBNull || basis is INullable nullable && nullable.IsNull ||
            basis is SqlDecimal or byte[] or DateTime or DateTimeOffset or decimal or BigInteger or
                long or ulong or int or uint or short or ushort or byte or sbyte or
                Guid or TimeSpan or DateOnly or TimeOnly ||
            basis is double number && !double.IsFinite(number) ||
            basis is float single && !float.IsFinite(single) ||
            basis is IDictionary || basis is IEnumerable && basis is not string)
            return SqlResults.Value(row);
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in RowProperties(row))
            result[property.Name] = SqlResults.Value(property.Read());
        return result;
    }

    static object[] DataRows(IEnumerable<DataRow> rows, DataTable table) => rows.Select(row =>
    {
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (DataColumn column in table.Columns)
            result[column.ColumnName] = SqlResults.Value(row[column]);
        return (object)result;
    }).ToArray();

    static object ResultSet(object value, string defaultName)
    {
        object originalValue = value;
        
        if (value is DataTable table)
            return D("Name", string.IsNullOrEmpty(table.TableName) ? defaultName : table.TableName,
                "Columns", table.Columns.Cast<DataColumn>().Select(Column).ToArray(),
                "Rows", DataRows(table.Rows.Cast<DataRow>(), table));

        object[] rows = PipelineItems(originalValue);
        if (rows.Length > 0 && rows[0] is DataRow firstRow)
        {
            table = firstRow.Table;
            return D("Name", string.IsNullOrEmpty(table.TableName) ? defaultName : table.TableName,
                "Columns", table.Columns.Cast<DataColumn>().Select(Column).ToArray(),
                "Rows", DataRows(rows.Cast<DataRow>(), table));
        }
        if (Has(originalValue, "Columns") && Has(originalValue, "Rows"))
        {
            var columns = PipelineItems(Get(originalValue, "Columns")).Select(column => (object)D(
                "Name", S(column, "Name"),
                "SourceName", SqlResults.Value(Get(column, "SourceName")),
                "Type", S(column, "Type", "nvarchar"),
                "Ordinal", SqlResults.Value(Get(column, "Ordinal")),
                "AllowDBNull", SqlResults.Value(Get(column, "AllowDBNull")),
                "Precision", SqlResults.Value(Get(column, "Precision")),
                "Scale", SqlResults.Value(Get(column, "Scale")))).ToArray();
            return D("Name", S(originalValue, "Name", defaultName), "Columns", columns,
                "Rows", PipelineItems(Get(originalValue, "Rows")).Select(PipelineRowValue).ToArray());
        }

        var columnTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
            foreach (var property in RowProperties(row))
                if (!columnTypes.ContainsKey(property.Name))
                    columnTypes.Add(property.Name, SqlResults.TypeName(property.Read()?.GetType() ?? typeof(string)));
        int ordinal = 0;
        var inferred = columnTypes.Select(pair => (object)D("Name", pair.Key,
            "SourceName", pair.Key, "Type", pair.Value, "Ordinal", ordinal++,
            "AllowDBNull", null, "Precision", null, "Scale", null)).ToArray();
        return D("Name", defaultName, "Columns", inferred,
            "Rows", rows.Select(PipelineRowValue).ToArray());
    }
}
