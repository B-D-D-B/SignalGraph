using System;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Data.DataValues;

namespace SovereignTrust.Adapters.Data;

internal static class SqlExecution
{
    internal static SqlConnectionStringBuilder Target(object config)
    {
        if (Get(config, "Resource") is not string resource || string.IsNullOrWhiteSpace(resource))
        {
            throw new ArgumentException("Invalid SQL resource.");
        }
        SqlConnectionStringBuilder builder;
        if (!resource.Contains('=') && !resource.Contains(';'))
        {
            var addresses = A(Get(config, "Addresses"));
            if (!Regex.IsMatch(resource, @"^[A-Za-z0-9][A-Za-z0-9_-]{0,127}$") || addresses.Length != 1 || addresses[0] is not string host || !Regex.IsMatch(host, @"^[A-Za-z0-9][A-Za-z0-9.-]*\.database\.windows\.net$"))
            {
                throw new ArgumentException("Invalid SQL target.");
            }
            builder = new SqlConnectionStringBuilder { DataSource = host, InitialCatalog = resource, Authentication = SqlAuthenticationMethod.ActiveDirectoryDefault };
        }
        else
        {
            try
            {
                builder = new SqlConnectionStringBuilder(resource);
            }
            catch { throw new ArgumentException("Invalid SQL resource."); }
        }
        if (string.IsNullOrWhiteSpace(builder.DataSource) || string.IsNullOrWhiteSpace(builder.InitialCatalog) || Regex.IsMatch(builder.DataSource, @"^https?://", RegexOptions.IgnoreCase) || builder.Authentication is not (SqlAuthenticationMethod.ActiveDirectoryDefault or SqlAuthenticationMethod.ActiveDirectoryManagedIdentity) || builder.TrustServerCertificate || builder.Encrypt.ToString() is "False" or "Optional" || builder.IntegratedSecurity || builder.Password.Length != 0 || builder.Authentication == SqlAuthenticationMethod.ActiveDirectoryDefault && builder.UserID.Length != 0 || builder.ConnectTimeout < 1 || builder.ConnectTimeout > 300)
        {
            throw new ArgumentException("Invalid SQL resource.");
        }
        builder.Encrypt = SqlConnectionEncryptOption.Mandatory;
        builder.TrustServerCertificate = false;
        builder.PersistSecurityInfo = false;
        builder.ApplicationName = "SovereignTrust.Adapters.Data.AzureSql";
        return builder;
    }
    internal static string Execute(object configuration, object config, string activity, string normalized, Func<SqlConnectionStringBuilder, DbConnection> factory)
    {
        string mode = S(config, "TransactionMode", "Required");
        if (!new[] { "Required", "None" }.Contains(mode, StringComparer.OrdinalIgnoreCase) || mode.Equals("None", StringComparison.OrdinalIgnoreCase) && activity is not ("Write" or "Admin") || activity == "Query" && Has(config, "TransactionMode") || Has(config, "ExpectedServer") || Has(config, "ExpectedDatabase"))
        {
            throw new ArgumentException("Invalid transaction mode/target override.");
        }
        var target = Target(configuration);
        string expectedServer = target.DataSource, expectedDatabase = target.InitialCatalog;
        DbConnection session = null;
        DbTransaction transaction = null;
        Exception failure = null;
        string result = null;
        bool committed = false, commitAttempted = false, rollback = false;
        try
        {
            session = factory(target) ?? throw new InvalidOperationException("No connection.");
            session.Open();
            if (!session.DataSource.Equals(expectedServer, StringComparison.OrdinalIgnoreCase) || !session.Database.Equals(expectedDatabase, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Destination mismatch.");
            }
            if (activity is "Write" or "Delete" or "Admin" && mode.Equals("Required", StringComparison.OrdinalIgnoreCase))
            {
                transaction = session.BeginTransaction() ?? throw new InvalidOperationException("No transaction.");
            }
            result = Operation(session, transaction, configuration, config, activity, normalized);
            V.Parse(result);
            if (transaction != null)
            {
                commitAttempted = true;
                transaction.Commit();
                committed = true;
            }
        }
        catch (Exception e)
        {
            failure = e;
            if (transaction != null && !committed)
            {
                try
                {
                    transaction.Rollback();
                    rollback = true;
                }
                catch {/* Preserve original failure and uncertainty. */}
            }
        }
        finally
        {
            if (transaction != null)
            {
                try
                {
                    transaction.Dispose();
                }
                catch (Exception e) { failure ??= e; }
            }
            if (session != null)
            {
                try
                {
                    session.Dispose();
                }
                catch (Exception e) { failure ??= e; }
            }
        }
        if (failure != null)
        {
            if (committed)
            {
                throw new InvalidOperationException("Azure SQL operation committed but cleanup failed.");
            }
            if (commitAttempted)
            {
                throw new InvalidOperationException("Azure SQL transaction outcome is uncertain.");
            }
            if (rollback)
            {
                failure.Data["SovereignTrust.Sql.RollbackConfirmed"] = true;
            }
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result;
    }
    static string Operation(DbConnection session, DbTransaction transaction, object configuration, object config, string activity, string normalized)
    {
        if (Get(config, activity == "Write" ? "Procedure" : "CommandText") is not string text || string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Invalid command text.");
        }
        DbCommand command = session.CreateCommand() ?? throw new InvalidOperationException("No command.");
        Exception failure = null;
        try
        {
            if (transaction != null)
            {
                command.Transaction = transaction;
            }
            command.CommandType = activity == "Write" ? CommandType.StoredProcedure : CommandType.Text;
            command.CommandText = text;
            command.CommandTimeout = Int(Get(config, "CommandTimeoutSeconds", Get(configuration, "CommandTimeoutSeconds", 30)), 1, 86400);
            SqlInput.Parameters(command, Get(config, "Parameters"));
            if (activity == "Write")
            {
                if (Get(config, "PayloadParameter", "@Payload") is not string name || !Regex.IsMatch(name, @"^@[A-Za-z_][A-Za-z0-9_]*$") || command.Parameters.Cast<SqlParameter>().Any(p => p.ParameterName.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException("Invalid/conflicting payload parameter.");
                }
                command.Parameters.Add(new SqlParameter(name, SqlDbType.NVarChar, -1) { Value = normalized });
            }
            if (activity is "Write" or "Query" || activity == "Delete" && Truth(Get(config, "ExpectResultSets", false)))
            {
                return SqlResults.Reader(command, activity);
            }
            return SqlResults.Envelope(activity, command.ExecuteNonQuery(), SqlResults.Output(command), Array.Empty<object>());
        }
        catch (Exception e) { failure = e; throw; }
        finally
        {
            try
            {
                command.Dispose();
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
}
