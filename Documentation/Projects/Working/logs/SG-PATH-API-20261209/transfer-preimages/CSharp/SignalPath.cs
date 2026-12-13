using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SignalGraph
{
    public readonly struct PathDefault
    {
        internal bool IsSupplied { get; }
        internal object Value { get; }
        private PathDefault(object value) { IsSupplied = true; Value = value; }
        public static PathDefault Supplied(object value) => new PathDefault(value);
    }

    public enum PathResolutionStatus { Found, Missing, Defaulted, InvalidPath, AccessFailure }
    public enum PathMutationStatus
    {
        Added, Replaced, Removed, Appended, Moved, UnchangedSamePath,
        UnchangedMissing, Conflict, InvalidPath, AccessFailure
    }

    public sealed class PathOperationException : InvalidOperationException
    {
        public Signal Signal { get; }
        public string Status { get; }
        internal PathOperationException(Signal signal, string status)
            : base("Path operation " + status + ": " + signal.Entries.LastOrDefault()?.Message,
                signal.Entries.LastOrDefault()?.Exception)
        { Signal = signal; Status = status; }

        public void MergeInto(Signal owner)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (ReferenceEquals(owner, Signal)) return;
            var remaining = Signal.Entries.Where(entry => !owner.Entries.Contains(entry)).ToArray();
            if (remaining.Length == 0) return;
            var pending = SignalGraph.Signal.Start("PathDiagnostics");
            foreach (var entry in remaining) pending.Entries.Add(entry);
            owner.MergeSignal(pending);
        }

        public static bool TryMerge(Exception error, Signal owner)
        {
            for (var current = error; current != null; current = current.InnerException)
                if (current is PathOperationException pathError)
                { pathError.MergeInto(owner: owner); return true; }
            return false;
        }
    }

    public sealed class PathResolution
    {
        public PathResolutionStatus Status { get; }
        public object Value { get; }
        public Signal Signal { get; }
        internal PathResolution(PathResolutionStatus status, object value, Signal signal)
        { Status = status; Value = value; Signal = signal; }
        bool IsError => Status == PathResolutionStatus.InvalidPath ||
            Status == PathResolutionStatus.AccessFailure || Signal.Failure();

        public object GetValue(Signal owner)
        {
            var carrier = new PathOperationException(Signal, Status.ToString());
            carrier.MergeInto(owner: owner);
            if (IsError) throw carrier;
            return Value;
        }

        public object GetValueOrThrow()
        {
            if (IsError || Signal.Entries.Count > 0)
                throw new PathOperationException(Signal, Status.ToString());
            return Value;
        }
    }

    public sealed class PathMutation
    {
        public PathMutationStatus Status { get; }
        public bool Changed { get; }
        public Signal Signal { get; }
        internal PathMutation(PathMutationStatus status, bool changed, Signal signal)
        { Status = status; Changed = changed; Signal = signal; }
        bool IsError => Status == PathMutationStatus.Conflict ||
            Status == PathMutationStatus.InvalidPath || Status == PathMutationStatus.AccessFailure || Signal.Failure();

        public PathMutation EnsureSuccess(Signal owner)
        {
            var carrier = new PathOperationException(Signal, Status.ToString());
            carrier.MergeInto(owner: owner);
            if (IsError) throw carrier;
            return this;
        }

        public PathMutation EnsureSuccessOrThrow()
        {
            if (IsError || Signal.Entries.Count > 0)
                throw new PathOperationException(Signal, Status.ToString());
            return this;
        }
    }

    public static class SignalPath
    {
        internal static void ValidateSegment(string segment)
        {
            if (string.IsNullOrWhiteSpace(segment)) throw new FormatException("Empty path segment.");
            if (segment[0] == '\'' || segment[0] == '"')
            {
                char quote = segment[0];
                for (int i = 1; i < segment.Length; i++)
                    if (segment[i] == quote)
                    {
                        if (i + 1 < segment.Length && segment[i + 1] == quote) { i++; continue; }
                        if (i != segment.Length - 1) throw new FormatException("Text after quoted segment.");
                        return;
                    }
                throw new FormatException("Unclosed quoted segment.");
            }
            PathEngine.Symbol(segment);
            if (segment.IndexOf('[') >= 0) PathEngine.InvokeParseFilterSegment(segment);
        }

        static List<string> Parse(string path)
        {
            if (path == null) throw new FormatException("Path cannot be null.");
            if (path.Length == 0) return new List<string> { "" };
            var candidates = PathEngine.Split(path, ',');
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) throw new FormatException("Empty alternative path.");
                var tails = PathEngine.Split(candidate, '^');
                if (tails.Count > 2) throw new FormatException("Only one XPath tail is supported.");
                foreach (var segment in PathEngine.Split(tails[0], '.')) ValidateSegment(segment);
                if (tails.Count == 2)
                {
                    if (string.IsNullOrWhiteSpace(tails[1])) throw new FormatException("Empty XPath tail.");
                    // Validate XPath without accessing source data. Dotted XPath expansion is
                    // performed by the shared engine; malformed native XPath fails here.
                    if (tails[1].StartsWith("/"))
                        System.Xml.XPath.XPathExpression.Compile(tails[1]);
                }
            }
            return candidates;
        }

        public static PathResolution Resolve(object source, string path,
            PathDefault defaultValue = default(PathDefault), string missingSeverity = null,
            string[] signalTags = null)
        {
            if (missingSeverity != null) Severity.Validate(missingSeverity);
            var signal = Signal.Start("SignalPath.Resolve", source);
            List<string> candidates;
            try { candidates = Parse(path); }
            catch (Exception error)
            {
                signal.LogMessage("Critical", "Invalid path '" + path + "': " + error.Message, signalTags, error);
                return new PathResolution(PathResolutionStatus.InvalidPath, null, signal);
            }
            foreach (var candidate in candidates)
                try
                {
                    if (!PathEngine.ResolveOne(source, candidate, out var value)) continue;
                    signal.Result = value;
                    return new PathResolution(PathResolutionStatus.Found, value, signal);
                }
                catch (Exception error)
                {
                    signal.LogMessage("Critical", "Path access failed '" + candidate + "': " + error.Message, signalTags, error);
                    return new PathResolution(PathResolutionStatus.AccessFailure, null, signal);
                }
            if (defaultValue.IsSupplied) signal.Result = defaultValue.Value;
            if (missingSeverity != null)
                signal.LogMessage(missingSeverity, "No supplied path resolved: " + path, signalTags);
            return new PathResolution(defaultValue.IsSupplied ? PathResolutionStatus.Defaulted : PathResolutionStatus.Missing,
                defaultValue.IsSupplied ? defaultValue.Value : null, signal);
        }

        public static PathMutation Set(object source, string path, object value,
            bool noReplace = false, bool createParents = true, string[] signalTags = null) =>
            Mutations.Apply(source, path, value, "Set", noReplace, createParents, null, null, signalTags);

        public static PathMutation Remove(object source, string path,
            string missingSeverity = null, string[] signalTags = null) =>
            Mutations.Apply(source, path, null, "Remove", false, false, null, missingSeverity, signalTags);

        public static PathMutation Append(object source, string path, object value,
            string[] signalTags = null) =>
            Mutations.Apply(source, path, value, "Append", false, false, null, null, signalTags);

        public static PathMutation Move(object source, string sourcePath, string destinationPath,
            string[] signalTags = null) =>
            Mutations.Apply(source, sourcePath, null, "Move", false, true, destinationPath, null, signalTags);
    }

    public static class PathSyntax
    {
        public static List<string> Split(string text, char separator) => PathEngine.Split(text, separator);
        public static string Quote(string value) => PathEngine.Quote(value);
        public static string Symbol(string key) => PathEngine.Symbol(key);
        public static FilterSegment ParseFilterSegment(string segment) => PathEngine.InvokeParseFilterSegment(segment);
    }

    public static class PathMembers
    {
        public static bool TryGet(object source, string key, out object value) => PathEngine.TryMember(source, key, out value);
        public static void Set(object source, string key, object value) => PathEngine.WriteMember(source, key, value);
    }

    public static class HydrationPath
    {
        public static Signal Expand(string compactPath, bool signalFirst = true) =>
            PathEngine.ResolvePathHydration(compactPath, signalFirst);
    }
}
