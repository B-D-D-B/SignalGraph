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

    public sealed class MissingFilterArrayContext
    {
        public string CandidatePath { get; }
        public string Segment { get; }
        public string ArrayKey { get; }
        internal MissingFilterArrayContext(string candidatePath, string segment, string arrayKey)
        { CandidatePath = candidatePath; Segment = segment; ArrayKey = arrayKey; }
    }

    public sealed class PathResolution
    {
        public PathResolutionStatus Status { get; }
        public object Value { get; }
        public Signal Signal { get; }
        public IReadOnlyList<MissingFilterArrayContext> MissingFilterArrays { get; }
        internal PathResolution(PathResolutionStatus status, object value, Signal signal,
            IEnumerable<MissingFilterArrayContext> missingFilterArrays = null)
        {
            Status = status; Value = value; Signal = signal;
            MissingFilterArrays = Array.AsReadOnly((missingFilterArrays ?? Enumerable.Empty<MissingFilterArrayContext>()).ToArray());
        }
        bool IsError => Status == PathResolutionStatus.InvalidPath ||
            Status == PathResolutionStatus.AccessFailure || Signal.Entries.Any(entry => entry.Level == SignalLevel.Critical);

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
            Status == PathMutationStatus.InvalidPath || Status == PathMutationStatus.AccessFailure || Signal.Entries.Any(entry => entry.Level == SignalLevel.Critical);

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
        public static PathResolution Resolve(object source, string path,
            PathDefault defaultValue = default(PathDefault), SignalLevel missingSeverity = SignalLevel.NotSpecified,
            string[] signalTags = null)
        {
            Severity.Validate(missingSeverity);
            if (missingSeverity == SignalLevel.NotSpecified) missingSeverity = SignalLevel.Critical;
            var signal = Signal.Start("SignalPath.Resolve", source);
            List<PathEngine.ParsedCandidate> candidates;
            try { candidates = PathEngine.ParseResolution(path); }
            catch (Exception error)
            {
                signal.LogMessage(SignalLevel.Critical, "Invalid path '" + path + "': " + error.Message, signalTags, error);
                return new PathResolution(PathResolutionStatus.InvalidPath, null, signal);
            }
            var missingFilterArrays = new List<MissingFilterArrayContext>();
            foreach (var candidate in candidates)
            {
                var result = PathEngine.Resolve(source, candidate);
                if (result.MissingFilterArrayKey != null)
                    missingFilterArrays.Add(new MissingFilterArrayContext(candidate.Path,
                        result.MissingFilterArraySegment, result.MissingFilterArrayKey));
                if (result.Error != null)
                {
                    var error = result.Error;
                    signal.LogMessage(SignalLevel.Critical, "Path access failed '" + candidate.Path + "': " + error.Message, signalTags, error);
                    return new PathResolution(PathResolutionStatus.AccessFailure, null, signal, missingFilterArrays);
                }
                if (!result.Found) continue;
                signal.Result = result.Value;
                return new PathResolution(PathResolutionStatus.Found, result.Value, signal, missingFilterArrays);
            }
            if (defaultValue.IsSupplied) signal.Result = defaultValue.Value;
            signal.LogMessage(missingSeverity, "No supplied path resolved: " + path, signalTags);
            return new PathResolution(defaultValue.IsSupplied ? PathResolutionStatus.Defaulted : PathResolutionStatus.Missing,
                defaultValue.IsSupplied ? defaultValue.Value : null, signal, missingFilterArrays);
        }

        public static PathMutation Set(object source, string path, object value,
            bool noReplace = false, bool createParents = true, string[] signalTags = null) =>
            Mutations.Apply(source, path, value, "Set", noReplace, createParents, null, SignalLevel.NotSpecified, signalTags);

        public static PathMutation Remove(object source, string path,
            SignalLevel missingSeverity = SignalLevel.NotSpecified, string[] signalTags = null) =>
            Mutations.Apply(source, path, null, "Remove", false, false, null, missingSeverity, signalTags);

        public static PathMutation Append(object source, string path, object value,
            string[] signalTags = null) =>
            Mutations.Apply(source, path, value, "Append", false, false, null, SignalLevel.NotSpecified, signalTags);

        public static PathMutation Move(object source, string sourcePath, string destinationPath,
            string[] signalTags = null) =>
            Mutations.Apply(source, sourcePath, null, "Move", false, true, destinationPath, SignalLevel.NotSpecified, signalTags);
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
