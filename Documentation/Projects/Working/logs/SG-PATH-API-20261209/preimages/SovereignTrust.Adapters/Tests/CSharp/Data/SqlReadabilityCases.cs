using System;
using System.Linq;
using SignalGraph;
using V = SignalGraph.ValueData;
using static DataChecks;

public static class SqlReadabilityCases
{
    public static void Run()
    {
        Check("SqlReadability.ReaderSchemaFallbackClrTypes", () => {
            var types = new (Type Type, string Expected)[] {
                (typeof(short), "smallint"), (typeof(int), "int"), (typeof(long), "bigint"),
                (typeof(ushort), "int"), (typeof(uint), "bigint"), (typeof(ulong), "decimal"),
                (typeof(bool), "bit"), (typeof(byte), "tinyint"), (typeof(decimal), "decimal"),
                (typeof(double), "float"), (typeof(float), "real"), (typeof(DateTime), "datetime2"),
                (typeof(DateTimeOffset), "datetimeoffset"), (typeof(Guid), "uniqueidentifier"),
                (typeof(byte[]), "varbinary"), (typeof(string), "nvarchar"),
                (typeof(DateOnly), "nvarchar"), (typeof(object), "nvarchar")
            };
            var connection = new RecordingSqlConnection {
                Columns = new[] { types.Select((definition, index) => new Column("Type" + index, "", definition.Type)).ToArray() },
                Rows = new[] { Array.Empty<object[]>() }
            };
            var input = D("CommandText", "synthetic schema-only query"); var before = V.Json(input);
            var result = SqlCases.Invoke(connection, "Query", input); Need(result.Success(), Entries(result));
            var envelope = V.Parse((string)result.GetResult()); var columns = V.Items(Read(envelope, "ResultSets.0.Columns"));
            Need(columns.Length == types.Length && V.Items(Read(envelope, "ResultSets.0.Rows")).Length == 0 && V.Json(input) == before);
            for (int index = 0; index < types.Length; index++) {
                Need((string)Read(columns[index], "Type") == types[index].Expected, "Schema fallback for " + types[index].Type.FullName);
                Need((string)Read(columns[index], "Name") == "Type" + index && Convert.ToInt32(Read(columns[index], "Ordinal")) == index, "Column name/ordinal preserved");
            }
        });
    }
}
