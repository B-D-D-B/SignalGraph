using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace SignalGraph
{
    // Optional structured emission preserves origin without changing retained entry ownership.
    public interface ISignalEntryLogger : ILogger
    {
        void LogEntry(Signal signal, SignalEntry entry);
    }

    public enum SignalLevel
    {
        Unspecified = 0,
        Information = 1,
        Warning = 2,
        Critical = 3
    }

    public static class Severity
    {
        public static SignalLevel Validate(SignalLevel level)
        {
            switch (level)
            {
                case SignalLevel.Unspecified:
                case SignalLevel.Information:
                case SignalLevel.Warning:
                case SignalLevel.Critical: return level;
                default: throw new ArgumentException("Undefined signal level.", nameof(level));
            }
        }

        internal static SignalLevel Concrete(SignalLevel level)
        {
            Validate(level);

            return level;
        }

        public static SignalLevel ParseWireName(string level)
        {
            if (string.Equals(level, "Unspecified", StringComparison.OrdinalIgnoreCase)) return SignalLevel.Unspecified;
            if (string.Equals(level, "Information", StringComparison.OrdinalIgnoreCase)) return SignalLevel.Information;
            if (string.Equals(level, "Warning", StringComparison.OrdinalIgnoreCase)) return SignalLevel.Warning;
            if (string.Equals(level, "Critical", StringComparison.OrdinalIgnoreCase)) return SignalLevel.Critical;
            throw new ArgumentException("Severity must be Unspecified, Information, Warning or Critical.", nameof(level));
        }

        public static string ToWireName(SignalLevel level)
        {
            switch (Concrete(level))
            {
                case SignalLevel.Unspecified: return "Unspecified";
                case SignalLevel.Information: return "Information";
                case SignalLevel.Warning: return "Warning";
                case SignalLevel.Critical: return "Critical";
                default: throw new ArgumentException("Undefined signal level.", nameof(level));
            }
        }
        internal static int Rank(SignalLevel level)
        {
            switch (Concrete(level))
            {
                case SignalLevel.Unspecified: return 0;
                case SignalLevel.Information: return 1;
                case SignalLevel.Warning: return 2;
                default: return 3;
            }
        }
    }

    public partial class Signal : ISignal, ILogger
    {
        private SignalLevel level = SignalLevel.Information;
        public SignalLevel Level
        {
            get => level;
            set => level = Severity.Concrete(value);
        }
        private List<SignalEntry> entries = new List<SignalEntry>();

        public List<SignalEntry> Entries
        {
            get => entries;
            set => entries = value ?? new List<SignalEntry>();
        }
        public static ILogger Logger { get; set; }
        public static bool HasLogger => Logger != null;

        public static Signal Start(string name) => Start(name, null);

        public static Signal Start(string name, object reversePointer) =>
            new Signal { Name = name, ReversePointer = reversePointer };

        public bool Failure() => Level == SignalLevel.Critical;

        public bool Success() => !Failure();

        public void UpdateLevel(SignalLevel newLevel) => UpdateLevel(newLevel, null);

        public void UpdateLevel(SignalLevel newLevel, string[] tags)
        {
            newLevel = Severity.Concrete(newLevel);
            var set = new HashSet<string>(
                tags ?? Array.Empty<string>(),
                StringComparer.OrdinalIgnoreCase
            );
            if (set.Contains("Recovery") || set.Contains("Mute"))
            {
                if (Failure())
                    Level = SignalLevel.Warning;
            }
            else if (!set.Contains("Diagram") && Severity.Rank(newLevel) > Severity.Rank(Level))
                Level = newLevel;
        }

        public Signal LogMessage(SignalLevel level, string message) =>
            LogMessage(level, message, null, null);

        public Signal LogMessage(SignalLevel level, string message, string[] tags) =>
            LogMessage(level, message, tags, null);

        public Signal LogMessage(SignalLevel level, string message, string[] tags, Exception exception)
        {
            if (level == SignalLevel.Critical)
            {

            }
            level = Severity.Concrete(level);
            var entry = new SignalEntry(this, level, message, tags, exception, null);
            Entries.Add(entry);
            UpdateLevel(level, tags);
            if (Logger is ISignalEntryLogger structured)
            {
                try { structured.LogEntry(this, entry); } catch { }
            }
            else if (Logger != null && !ReferenceEquals(Logger, this))
                Logger.Log(
                    level == SignalLevel.Critical ? LogLevel.Critical
                        : level == SignalLevel.Warning ? LogLevel.Warning
                        : LogLevel.Information,
                    new EventId(),
                    entry.Message,
                    exception,
                    (text, error) => text
                );
            return this;
        }

        public Signal LogInformation(string message) => LogInformation(message, null);

        public Signal LogInformation(string message, string[] tags) =>
            LogMessage(SignalLevel.Information, message, tags);

        public Signal LogWarning(string message) => LogWarning(message, null);

        public Signal LogWarning(string message, string[] tags) =>
            LogMessage(SignalLevel.Warning, message, tags);

        public Signal LogCritical(string message) => LogCritical(message, null, null);

        public Signal LogCritical(string message, string[] tags) =>
            LogCritical(message, tags, null);

        public Signal LogCritical(string message, string[] tags, Exception exception) =>
            LogMessage(SignalLevel.Critical, message, tags, exception);

        public Signal LogVerbose(string message) => LogInformation(message, new[] { "Verbose" });

        public Signal LogRetry(string message) => LogInformation(message, new[] { "Retry" });

        public Signal LogDiagram(string message) => LogInformation(message, new[] { "Diagram" });

        public Signal LogRecovery(string message) => LogInformation(message, new[] { "Recovery" });

        public Signal LogMute(string message) => LogInformation(message, new[] { "Mute" });

        public Signal MergeSignal(params Signal[] signals) => MergeSignal(signals, null, null);

        public bool MergeSignalAndVerifySuccess(Signal[] signals) =>
            MergeSignalAndVerifySuccess(signals, false, null);

        public bool MergeSignalAndVerifySuccess(Signal[] signals, bool muteCritical) =>
            MergeSignalAndVerifySuccess(signals, muteCritical, null);

        public string ToJson() => SignalJson.Write(this);

        public static Signal FromJson(string json) => SignalJson.Read(json);

        IDisposable ILogger.BeginScope<TState>(TState state) =>
            Logger != null && !ReferenceEquals(Logger, this)
                ? Logger.BeginScope(state)
                : EmptyScope.Instance;

        bool ILogger.IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        void ILogger.Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        )
        {
            if (logLevel == LogLevel.Critical)
            {

            }
            if (logLevel == LogLevel.None)
                return;
            LogMessage(
                logLevel >= LogLevel.Error ? SignalLevel.Critical
                    : logLevel == LogLevel.Warning ? SignalLevel.Warning
                    : SignalLevel.Information,
                formatter(state, exception),
                logLevel <= LogLevel.Debug ? new[] { "Verbose" } : null,
                exception
            );
        }
    }
}
