using System;
using System.Data.Common;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using SignalGraph;
using SovereignTrust.Foundation.Wrappers.Adapters;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Data.DataValues;

namespace SovereignTrust.Adapters.Data;

public sealed class AzureSqlAdapter : IAdapterInvoker
{
    readonly Func<SqlConnectionStringBuilder, DbConnection> factory;
    public object Configuration
    {
        get; private set;
    }
    public Signal Signal { get; } = SignalGraph.Signal.Start("Data_AzureSql");
    public AzureSqlAdapter() : this(b => new SqlConnection(b.ConnectionString)) { }
    public AzureSqlAdapter(Func<SqlConnectionStringBuilder, DbConnection> connectionFactory)
    {
        factory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }
    public Signal Construct(object configuration)
    {
        var operation = SignalGraph.Signal.Start("Data_AzureSql.Construct");
        try
        {
            Configuration = DataResourceRoutes.Normalize(configuration, "AzureSql");
            var jacket = SignalGraph.Signal.Start("Data_AzureSql.Configuration");
            jacket.SetResult(Configuration);
            Signal.SetJacket(jacket);
            operation.SetResult(this);
        }
        catch { Fail(operation, "Could not construct AzureSql adapter."); }
        return operation;
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operation = SignalGraph.Signal.Start("Data_AzureSql.Invoke:" + slot + "." + activity, item);
        string normalized = null;
        activity = new[] { "Write", "Query", "Delete", "Admin" }.FirstOrDefault(s => s.Equals(activity, StringComparison.OrdinalIgnoreCase)) ?? activity;
        try
        {
            if (!new[] { "Write", "Query", "Delete", "Admin" }.Contains(activity))
            {
                throw new ArgumentException("Unsupported activity.");
            }
            var config = Get(plan, "Config");
            if (config == null || Has(config, "ExpectedServer") || Has(config, "ExpectedDatabase"))
            {
                throw new ArgumentException("Invalid config.");
            }
            foreach (var field in "CommandText Procedure PayloadParameter Content ContentPath InputFormat PayloadMode Delimiter ColumnSchema Parameters CommandTimeoutSeconds TransactionMode ExpectResultSets".Split(' '))
            {
                if (Has(config, field))
                {
                    throw new ArgumentException("Nested Sql config required.");
                }
            }
            config = Get(config, "Sql");
            if (config == null || config is string)
            {
                throw new ArgumentException("Nested Sql config required.");
            }
            if (activity == "Write")
            {
                normalized = SqlInput.Normalize(config, item, operation);
            }
            operation.SetResult(SqlExecution.Execute(Configuration, config, activity, normalized, factory));
        }
        catch (Exception e)
        {
            string message = e.Message == "Azure SQL operation committed but cleanup failed." ? $"AzureSql {activity} committed, but cleanup failed." : e.Message == "Azure SQL transaction outcome is uncertain." ? $"AzureSql {activity} transaction outcome is uncertain." : $"AzureSql {activity} failed. Check adapter configuration and operation inputs.";
            Fail(operation, message);
            if (e.Data["SovereignTrust.Sql.RollbackConfirmed"] is true && normalized != null)
            {
                operation.SetResult(V.Json(D("Outcome", "RolledBack", "PayloadSha256", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))), "InvocationId", Guid.NewGuid().ToString())));
            }
        }
        return operation;
    }
}
