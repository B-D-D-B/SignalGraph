using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using V = SignalGraph.ValueData;
using static SovereignTrust.Adapters.Data.DataValues;

namespace SovereignTrust.Adapters.Data;

internal static class AdxContracts
{
    static readonly string[] Overrides = "Uri Url RequestUri Address Addresses Host Bearer BearerToken AccessToken Token Authorization Database Db Method HttpMethod ExpectedClusterUri ExpectedDatabase".Split(' ');
    internal static (string Uri, string Database, string Command) Input(object target, object plan, string activity)
    {
        var config = Get(plan, "Config");
        if (config == null || config is string || Overrides.Any(n => Has(config, n)) || Has(config, "CommandText"))
        {
            throw new ArgumentException("InvalidConfig");
        }
        config = Get(config, "ADX");
        if (config == null || config is string || Overrides.Any(n => Has(config, n)))
        {
            throw new ArgumentException("InvalidConfig");
        }
        if (Get(config, "CommandText") is not string command || string.IsNullOrWhiteSpace(command))
        {
            throw new ArgumentException("InvalidCommand");
        }
        if (activity == "Admin")
        {
            if (!command.TrimStart().StartsWith('.'))
            {
                throw new ArgumentException("InvalidCommand");
            }
        }
        else
        {
            if (command.Length > 16384)
            {
                throw new ArgumentException("InvalidCommand");
            }
            command = command.Trim();
            if (activity == "Query" && (command.StartsWith('.') || command.Contains(';') || Regex.IsMatch(command, @"(?m)^\s*\.")))
            {
                throw new ArgumentException("InvalidCommand");
            }
            if (activity == "Write" && !Regex.IsMatch(command, @"^\.ingest inline into table [A-Za-z_][A-Za-z0-9_]* <\|\r?\n[^\r\n;]+$"))
            {
                throw new ArgumentException("InvalidCommand");
            }
            if (activity == "Delete" && !Regex.IsMatch(command, "^\\.delete table ([A-Za-z_][A-Za-z0-9_]*) records <\\| \\1 \\| where [A-Za-z_][A-Za-z0-9_]* == \"[^\"\\r\\n;]+\"$"))
            {
                throw new ArgumentException("InvalidCommand");
            }
        }
        var addresses = Get(target, "Addresses");
        var array = A(addresses);
        if (addresses is not Array || array.Length != 1 || array[0] is not string address || !System.Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || !Regex.IsMatch(uri.Host, @"^[a-z0-9][a-z0-9-]*\.[a-z0-9-]+\.kusto\.windows\.net$", RegexOptions.IgnoreCase) || uri.Host.StartsWith("ingest-", StringComparison.OrdinalIgnoreCase) || Get(target, "Resource") is not string database || string.IsNullOrWhiteSpace(database) || database != database.Trim())
        {
            throw new ArgumentException("InvalidTarget");
        }
        return (uri.GetLeftPart(UriPartial.Authority) + (activity == "Query" ? "/v1/rest/query" : "/v1/rest/mgmt"), database, command);
    }
    internal static HttpRequestMessage Request(string uri, string db, string command, string token, string requestId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, uri);
        try
        {
            request.Content = new StringContent(V.Json(D("db", db, "csl", command)), Encoding.UTF8, "application/json");
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("x-ms-client-request-id", requestId);
            return request;
        }
        catch
        {
            request.Dispose(); throw;
        }
    }
    static bool Errors(object value) => V.Members(value).Any(p => new[] { "error", "errors", "partialErrors", "oneApiErrors", "exceptions" }.Contains(p.Key, StringComparer.OrdinalIgnoreCase) && p.Value != null);
    internal static string Response(string content, string activity)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > 2097152)
        {
            throw new ArgumentException("MalformedResponse");
        }
        var root = V.Parse(content);
        if (!Structured(root) || Errors(root) || Get(root, "Tables") is not Array)
        {
            throw new ArgumentException("MalformedResponse");
        }
        var tables = A(Get(root, "Tables"));
        var sets = new List<object>();
        foreach (var table in tables)
        {
            if (!Structured(table) || Errors(table) || Get(table, "TableName") is not string tableName || string.IsNullOrWhiteSpace(tableName) || Get(table, "Columns") is not Array || Get(table, "Rows") is not Array)
            {
                throw new ArgumentException("MalformedResponse");
            }
            var columns = A(Get(table, "Columns"));
            var rows = A(Get(table, "Rows"));
            int severityColumnIndex = -1;
            for (int columnIndex = 0; columnIndex < columns.Length; columnIndex++)
            {
                var column = columns[columnIndex];
                if (!Structured(column) || Get(column, "ColumnName") is not string name || string.IsNullOrWhiteSpace(name) || Get(column, "DataType") is not string type || string.IsNullOrWhiteSpace(type))
                {
                    throw new ArgumentException("MalformedResponse");
                }
                if (tableName.Equals("QueryStatus", StringComparison.OrdinalIgnoreCase) && name.Equals("Severity", StringComparison.OrdinalIgnoreCase) && severityColumnIndex < 0)
                {
                    severityColumnIndex = columnIndex;
                }
            }
            bool isStatusTable = tableName.Equals("QueryStatus", StringComparison.OrdinalIgnoreCase);
            if (isStatusTable && severityColumnIndex < 0)
            {
                throw new ArgumentException("MalformedResponse");
            }
            var resultRows = new List<object>();
            foreach (var row in rows)
            {
                if (row is not Array || A(row).Length != columns.Length)
                {
                    throw new ArgumentException("MalformedResponse");
                }
                var cells = A(row);
                if (severityColumnIndex >= 0 && Int(cells[severityColumnIndex], int.MinValue, int.MaxValue) <= 2)
                {
                    throw new ArgumentException("PartialFailure");
                }
                if (activity == "Query" && !isStatusTable)
                {
                    var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    for (int columnIndex = 0; columnIndex < columns.Length; columnIndex++)
                    if (!result.TryAdd(S(columns[columnIndex], "ColumnName"), cells[columnIndex]))
                    {
                        throw new ArgumentException("MalformedResponse");
                    }
                    resultRows.Add(result);
                }
            }
            if (activity == "Query" && !isStatusTable)
            {
                sets.Add(D("Rows", resultRows.ToArray()));
            }
        }
        return V.Json(activity == "Query" ? D("Operation", activity, "ResultSets", sets.ToArray()) : D("Operation", activity, "Tables", tables));
    }
}
