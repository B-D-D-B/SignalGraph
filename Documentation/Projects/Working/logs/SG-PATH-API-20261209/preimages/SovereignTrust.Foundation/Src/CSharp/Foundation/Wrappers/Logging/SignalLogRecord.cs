using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SovereignTrust.Foundation.Wrappers.Logging;

// Already filtered/redacted immutable transport data. No live Signal/graph or exception escapes.
public sealed record SignalLogRecord(DateTime Timestamp, int LevelNumber, string Level,
    string SessionId, int ScopeDepth, string Message = null, string ExceptionType = null,
    string SignalId = null, string SignalName = null, IReadOnlyList<string> Tags = null);

public interface ISignalLogSink
{
    // Validate/capture constructed host-owned resources; no send, logging or filesystem effects.
    bool PrepareLogging();
    ValueTask<bool> EmitBatchAsync(IReadOnlyList<SignalLogRecord> records, CancellationToken cancellationToken);
}
