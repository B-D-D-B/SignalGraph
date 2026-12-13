using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SignalGraph
{
    public enum PathResolutionStatus { Found, Missing, Defaulted, InvalidPath, AccessFailure }
    public enum PathMutationStatus
    {
        Added, Replaced, Removed, Appended, Moved, UnchangedSamePath,
        UnchangedMissing, Conflict, InvalidPath, AccessFailure
    }

    public sealed class MissingFilterArrayContext
    {
        public string CandidatePath { get; }
        public string Segment { get; }
        public string ArrayKey { get; }
        internal MissingFilterArrayContext(string candidatePath, string segment, string arrayKey)
        { CandidatePath = candidatePath; Segment = segment; ArrayKey = arrayKey; }
    }

    public sealed class PathOutcomeData
    {
        public PathResolutionStatus? ResolutionStatus { get; }
        public PathMutationStatus? MutationStatus { get; }
        public bool? Changed { get; }
        public IReadOnlyList<MissingFilterArrayContext> MissingFilterArrays { get; }
        internal PathOutcomeData(PathResolutionStatus status, IEnumerable<MissingFilterArrayContext> contexts = null)
        {
            ResolutionStatus = status;
            MissingFilterArrays = Array.AsReadOnly((contexts ?? Enumerable.Empty<MissingFilterArrayContext>()).ToArray());
        }
        internal PathOutcomeData(PathMutationStatus status, bool changed)
        {
            MutationStatus = status; Changed = changed;
            MissingFilterArrays = Array.AsReadOnly(Array.Empty<MissingFilterArrayContext>());
        }
    }

    public partial class Signal
    {
        private PathOutcomeData pathOutcome;
        [Newtonsoft.Json.JsonIgnore]
        public PathOutcomeData PathOutcome => pathOutcome;
        internal Signal CompletePath(PathOutcomeData outcome)
        {
            if (pathOutcome != null) throw new InvalidOperationException("Path outcome already assigned.");
            pathOutcome = outcome;
            return this;
        }
    }
    public static class SignalPath
    {
        public static Signal Resolve(object source, string path,
            object defaultValue = null, SignalLevel missingSeverity = SignalLevel.Unspecified,
            string[] signalTags = null)
        {
            Severity.Validate(missingSeverity);
            if (missingSeverity == SignalLevel.Unspecified) missingSeverity = SignalLevel.Critical;
            var signal = Signal.Start("SignalPath.Resolve", source);
            List<PathEngine.ParsedCandidate> candidates;
            try { candidates = PathEngine.ParseResolution(path); }
            catch (Exception error)
            {
                signal.LogMessage(SignalLevel.Critical, "Invalid path '" + path + "': " + error.Message, signalTags, error);
                return signal.CompletePath(new PathOutcomeData(PathResolutionStatus.InvalidPath));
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
                    return signal.CompletePath(new PathOutcomeData(PathResolutionStatus.AccessFailure, missingFilterArrays));
                }
                if (!result.Found) continue;
                signal.Result = result.Value;
                return signal.CompletePath(new PathOutcomeData(PathResolutionStatus.Found, missingFilterArrays));
            }
            if (defaultValue != null) signal.Result = defaultValue;
            signal.LogMessage(missingSeverity, "No supplied path resolved: " + path, signalTags);
            return signal.CompletePath(new PathOutcomeData(defaultValue != null ? PathResolutionStatus.Defaulted : PathResolutionStatus.Missing, missingFilterArrays));
        }

        public static Signal Set(object source, string path, object value,
            bool noReplace = false, bool createParents = true, string[] signalTags = null) =>
            Mutations.Apply(source, path, value, "Set", noReplace, createParents, null, SignalLevel.Unspecified, signalTags);

        public static Signal Remove(object source, string path,
            SignalLevel missingSeverity = SignalLevel.Unspecified, string[] signalTags = null) =>
            Mutations.Apply(source, path, null, "Remove", false, false, null, missingSeverity, signalTags);

        public static Signal Append(object source, string path, object value,
            string[] signalTags = null) =>
            Mutations.Apply(source, path, value, "Append", false, false, null, SignalLevel.Unspecified, signalTags);

        public static Signal Move(object source, string sourcePath, string destinationPath,
            string[] signalTags = null) =>
            Mutations.Apply(source, sourcePath, null, "Move", false, true, destinationPath, SignalLevel.Unspecified, signalTags);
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
