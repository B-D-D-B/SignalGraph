#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.Json;

namespace SovereignTrust.Foundation.Utilities.Adapters.Condenser.Execution;

/// <summary>Strict, observable version-one policy. A missing policy is handled by the caller as bypass.</summary>
public sealed record ExecutionPolicy
{
    public int Version { get; private init; } = 1;
    public int MaxAttempts { get; private init; } = 1;
    public int TotalTimeoutMs { get; private init; } = 60000;
    public int AttemptTimeoutMs { get; private init; } = 30000;
    public int QueueTimeoutMs { get; private init; } = 10000;
    public int BaseDelayMs { get; private init; } = 250;
    public int MaxDelayMs { get; private init; } = 10000;
    public string Jitter { get; private init; } = "Full";
    public bool RespectRetryAfter { get; private init; } = true;
    public string? Service { get; private init; }

    public static ExecutionPolicy Parse(object value)
    {
        var members = ExecutionMembers.Read(value, "InvalidPolicy");
        ExecutionMembers.Only(members, "InvalidPolicy", "Version", "MaxAttempts", "TotalTimeoutMs", "AttemptTimeoutMs", "QueueTimeoutMs", "BaseDelayMs", "MaxDelayMs", "Jitter", "RespectRetryAfter", "Service");
        int totalTimeoutMs = ExecutionMembers.Integer(members, "TotalTimeoutMs", 60000, 1, 3600000);
        int baseDelayMs = ExecutionMembers.Integer(members, "BaseDelayMs", 250, 0, 60000);
        string jitter = ExecutionMembers.Text(members, "Jitter", "Full");
        if (jitter != "Full" && jitter != "None")
        {
            throw new ArgumentException("InvalidPolicy: Jitter must be Full or None.");
        }
        string? service = members.ContainsKey("Service") ? ExecutionMembers.Text(members, "Service", "") : null;
        if (service != null && (string.IsNullOrWhiteSpace(service) || service.Length > 128))
        {
            throw new ArgumentException("InvalidPolicy: Service must be a nonblank alias of at most 128 characters.");
        }
        return new ExecutionPolicy
        {
            Version = ExecutionMembers.Integer(members, "Version", 1, 1, 1),
            MaxAttempts = ExecutionMembers.Integer(members, "MaxAttempts", 1, 1, 20),
            TotalTimeoutMs = totalTimeoutMs,
            AttemptTimeoutMs = ExecutionMembers.Integer(members, "AttemptTimeoutMs", Math.Min(30000, totalTimeoutMs), 1, totalTimeoutMs),
            QueueTimeoutMs = ExecutionMembers.Integer(members, "QueueTimeoutMs", Math.Min(10000, totalTimeoutMs), 0, totalTimeoutMs),
            BaseDelayMs = baseDelayMs,
            MaxDelayMs = ExecutionMembers.Integer(members, "MaxDelayMs", 10000, baseDelayMs, 300000),
            Jitter = jitter,
            Service = service,
            RespectRetryAfter = ExecutionMembers.Boolean(members, "RespectRetryAfter", true)
        };
    }

    internal int DelayCap(int retry)
    {
        if (retry < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(retry));
        }
        long cap = BaseDelayMs;
        for (int retryNumber = 1; retryNumber < retry && cap < MaxDelayMs; retryNumber++)
        {
            cap = Math.Min(MaxDelayMs, cap * 2);
        }
        return (int)Math.Min(MaxDelayMs, cap);
    }
}

// No coercion of strings, floating numbers, nulls, or case-insensitive member names.
internal static class ExecutionMembers
{
    internal static Dictionary<string, object?> Read(object? value, string reason)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (value is JsonElement json && json.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in json.EnumerateObject())
            {
                if (!result.TryAdd(property.Name, Scalar(property.Value)))
                {
                    throw new ArgumentException(reason + ": duplicate member " + property.Name);
                }
            }
        }
        else if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                if (entry.Key is not string name || !result.TryAdd(name, entry.Value))
                {
                    throw new ArgumentException(reason + ": invalid member.");
                }
            }
        }
        else if (value is IReadOnlyDictionary<string, object?> typed)
        {
            foreach (var member in typed)
            {
                if (!result.TryAdd(member.Key, member.Value))
                {
                    throw new ArgumentException(reason + ": duplicate member.");
                }
            }
        }
        else
        {
            throw new ArgumentException(reason + ": an object is required.");
        }
        return result;
    }
    static object? Scalar(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when e.TryGetInt64(out long n) && !e.GetRawText().Contains('.') && !e.GetRawText().Contains('e') && !e.GetRawText().Contains('E') => n,
        JsonValueKind.Null => null,
        _ => e.Clone()
    };
    internal static void Only(Dictionary<string, object?> bag, string reason, params string[] names)
    {
        var allowed = new HashSet<string>(names, StringComparer.Ordinal);
        foreach (var member in bag)
        {
            if (!allowed.Contains(member.Key) || member.Value == null)
            {
                throw new ArgumentException(reason + ": unknown or null member " + member.Key);
            }
        }
    }
    internal static int Integer(Dictionary<string, object?> bag, string name, int fallback, int min, int max)
    {
        if (!bag.TryGetValue(name, out var value))
        {
            value = fallback;
        }
        long integerValue = value switch
        {
            byte v => v,
            sbyte v => v,
            short v => v,
            ushort v => v,
            int v => v,
            uint v => v,
            long v => v,
            ulong v when v <= long.MaxValue => (long)v,
            _ => long.MinValue
        };
        if (integerValue < min || integerValue > max)
        {
            throw new ArgumentException("InvalidPolicy/InvalidService: " + name + " must be an integer in range.");
        }
        return (int)integerValue;
    }
    internal static string Text(Dictionary<string, object?> bag, string name, string fallback)
        => !bag.TryGetValue(name, out var value) ? fallback : value is string text ? text : throw new ArgumentException("InvalidPolicy/InvalidService: " + name + " must be a string.");
    internal static bool Boolean(Dictionary<string, object?> bag, string name, bool fallback)
        => !bag.TryGetValue(name, out var value) ? fallback : value is bool b ? b : throw new ArgumentException("InvalidPolicy: " + name + " must be Boolean.");
}
