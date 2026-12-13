using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace SignalGraph
{
    public static class Mutations
    {
        static DictionaryEntry[] DictionaryEntries(IDictionary dictionary)
        {
            var entries = new List<DictionaryEntry>();
            var enumerator = dictionary.GetEnumerator();
            try
            {
                while (enumerator.MoveNext())
                    entries.Add(enumerator.Entry);
            }
            finally
            {
                (enumerator as IDisposable)?.Dispose();
            }
            return entries.ToArray();
        }

        sealed class Journal
        {
            readonly List<Action> undo = new List<Action>();
            readonly HashSet<object> seen = new HashSet<object>(ReferenceComparer.Instance);
            readonly List<Func<bool>> residualChecks = new List<Func<bool>>();

            internal bool HasResidualChanges() => residualChecks.Any(check => check());

            internal void Capture(object value, bool rejectPoco = false)
            {
                if (
                    value == null
                    || value is string
                    || value.GetType().IsValueType
                    || !seen.Add(value)
                )
                    return;
                if (value is Signal)
                {
                    CaptureMembers(value, typeof(Signal), rejectPoco);
                }
                else if (value is Graph graph)
                {
                    CaptureMembers(value, typeof(Graph), rejectPoco);
                    Capture(graph.Grid, rejectPoco);
                }
                else if (value is SignalEntry)
                {
                    CaptureMembers(value, typeof(SignalEntry), rejectPoco);
                }
                else if (value is IDictionary d)
                {
                    var values = DictionaryEntries(d);
                    if (!d.IsReadOnly && !d.IsFixedSize)
                        undo.Add(() =>
                        {
                            d.Clear();
                            foreach (var item in values)
                                d.Add(item.Key, item.Value);
                        });
                    foreach (var item in values)
                        Capture(item.Value, rejectPoco);
                }
                else if (value is IList l)
                {
                    var values = l.Cast<object>().ToArray();
                    if (!l.IsReadOnly)
                        undo.Add(() =>
                        {
                            if (l.IsFixedSize)
                            {
                                for (int i = 0; i < values.Length; i++)
                                    l[i] = values[i];
                            }
                            else
                            {
                                l.Clear();
                                foreach (var item in values)
                                    l.Add(item);
                            }
                        });
                    foreach (var item in values)
                        Capture(item, rejectPoco);
                }
                else if (rejectPoco)
                    throw new InvalidOperationException(
                        "Transactional moves require dictionary, list, Signal or Graph containers."
                    );
                else
                {
                    // Ordinary setters are not journalled. Observe readable properties so
                    // a setter that changes state and then throws cannot claim rollback.
                    foreach (var property in value.GetType().GetProperties().Where(p =>
                        p.CanRead && p.GetIndexParameters().Length == 0))
                    {
                        object before;
                        try { before = property.GetValue(value); }
                        catch { continue; }
                        residualChecks.Add(() =>
                        {
                            try { return !Equals(before, property.GetValue(value)); }
                            catch { return true; }
                        });
                    }
                }
            }

            private void CaptureMembers(object host, Type contract, bool rejectPoco)
            {
                // Snapshot the complete built-in writable contract, including scalar
                // fields and property references, rather than a hand-picked slot list.
                var members = contract
                    .GetProperties(
                        System.Reflection.BindingFlags.Public
                            | System.Reflection.BindingFlags.Instance
                    )
                    .Where(property =>
                        property.CanRead
                        && property.CanWrite
                        && property.GetIndexParameters().Length == 0
                    )
                    .Select(property => new
                    {
                        Property = property,
                        Value = property.GetValue(host),
                    })
                    .ToArray();
                undo.Add(() =>
                {
                    foreach (var member in members)
                        member.Property.SetValue(host, member.Value);
                });
                foreach (var member in members)
                {
                    // Exceptions are opaque feedback values, not mutable path containers.
                    // Their reference is restored above without traversing framework state.
                    if (!(member.Value is Exception))
                        Capture(member.Value, rejectPoco);
                }
            }

            internal void Rollback()
            {
                for (int i = undo.Count - 1; i >= 0; i--)
                    undo[i]();
            }
        }

        static List<string> Segments(string path)
        {
            if (PathEngine.Split(path, ',').Count != 1 || PathEngine.Split(path, '^').Count != 1)
                throw new FormatException("Mutation paths cannot have fallbacks or XPath tails.");
            var result = PathEngine.Split(path, '.');
            if (result.Any(string.IsNullOrWhiteSpace))
                throw new FormatException("Empty path segment.");
            foreach (var segment in result)
            {
                if (segment[0] != '\'' && segment[0] != '"')
                    continue;
                char delimiter = segment[0];
                bool closed = false;
                for (int i = 1; i < segment.Length; i++)
                {
                    if (segment[i] != delimiter)
                        continue;
                    if (i + 1 < segment.Length && segment[i + 1] == delimiter)
                    {
                        i++;
                        continue;
                    }
                    if (i != segment.Length - 1)
                        throw new FormatException("Text after a quoted path segment.");
                    closed = true;
                }
                if (!closed || segment.Length == 2)
                    throw new FormatException("Unclosed or empty quoted path segment.");
            }
            return result;
        }

        static string Member(string segment)
        {
            switch (segment)
            {
                case "@":
                    return "Result";
                case "*":
                    return "Pointer";
                case "%":
                    return "Jacket";
                case "!":
                    return "ReversePointer";
                case "~":
                    return "Control";
                case "$":
                    return "Signal";
                case "#":
                    return "Grid";
                default:
                    if (
                        (segment.StartsWith("'") && segment.EndsWith("'"))
                        || (segment.StartsWith("\"") && segment.EndsWith("\""))
                    )
                        return segment
                            .Substring(1, segment.Length - 2)
                            .Replace(new string(segment[0], 2), segment[0].ToString());
                    if (segment.Contains("[") || segment == ":" || segment == "&" || segment == "|")
                        throw new FormatException(
                            "Mutation targets must be members or dot indexes."
                        );
                    return segment;
            }
        }

        static object Parent(object root, List<string> segments, bool create)
        {
            object current = root;
            for (int i = 0; i < segments.Count - 1; i++)
            {
                string segment = segments[i];
                if (!PathEngine.Step(current, segment, out var next) || next == null)
                {
                    if (!create)
                        throw new InvalidOperationException("Missing parent: " + segment);
                    next =
                        current is SignalGrid ? (object)Signal.Start(Member(segment))
                        : current is Signal
                        && (
                            segment == "*"
                            || segment.Equals("Pointer", StringComparison.OrdinalIgnoreCase)
                        )
                            ? (object)new Graph()
                        : ValueData.NewDictionary();
                    Write(current, segment, next);
                }
                current = next;
            }
            return current;
        }

        static void Write(object parent, string segment, object value)
        {
            if (parent is IList list)
            {
                string key = Member(segment);
                if (
                    !int.TryParse(key, out int index)
                    || index < 0
                    || index > list.Count
                    || list.IsReadOnly
                )
                    throw new InvalidOperationException("Invalid or immutable list index.");
                if (index == list.Count)
                {
                    if (list.IsFixedSize)
                        throw new InvalidOperationException("Fixed-size list.");
                    list.Add(value);
                }
                else
                    list[index] = value;
            }
            else
                PathMembers.Set(source: parent, key: Member(segment), value: value);
        }

        static void Delete(object parent, string segment)
        {
            if (parent is IDictionary dictionary)
            {
                if (dictionary.IsReadOnly || dictionary.IsFixedSize)
                    throw new InvalidOperationException("Immutable dictionary.");
                var key = dictionary
                    .Keys.Cast<object>()
                    .FirstOrDefault(k =>
                        string.Equals(
                            Convert.ToString(k),
                            Member(segment),
                            StringComparison.OrdinalIgnoreCase
                        )
                    );
                if (key != null)
                    dictionary.Remove(key);
            }
            else if (parent is IList list)
            {
                if (
                    list.IsReadOnly
                    || list.IsFixedSize
                    || !int.TryParse(Member(segment), out int index)
                    || index < 0
                    || index >= list.Count
                )
                    throw new InvalidOperationException("Invalid or immutable list removal.");
                list.RemoveAt(index);
            }
            else if (parent is Signal || parent is SignalEntry || parent is Graph)
                PathMembers.Set(source: parent, key: Member(segment), value: null);
            else
                throw new InvalidOperationException("Properties cannot be removed from this type.");
        }

        static void Add(object root, List<string> segments, object value, string style)
        {
            var parent = Parent(root, segments, true);
            var target = segments.Last();
            if (string.Equals(style, "Append", StringComparison.OrdinalIgnoreCase))
            {
                if (
                    !PathEngine.Step(parent, target, out var existing)
                    || existing == null
                    || value == null
                    || existing is string
                    || existing.GetType().IsValueType
                    || existing is IEnumerable && !(existing is IDictionary)
                )
                    throw new InvalidOperationException(
                        "Append requires an existing object or mutable dictionary host."
                    );
                var pairs = value is IDictionary incoming
                    ? DictionaryEntries(incoming)
                        .Select(e => new KeyValuePair<string, object>(
                            Convert.ToString(e.Key),
                            e.Value
                        ))
                        .ToArray()
                    : value
                        .GetType()
                        .GetProperties()
                        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
                        .Select(p => new KeyValuePair<string, object>(p.Name, p.GetValue(value)))
                        .ToArray();
                if (pairs.Length == 0)
                    throw new InvalidOperationException("Append requires properties.");
                if (existing is IDictionary dictionary)
                {
                    if (dictionary.IsReadOnly)
                        throw new InvalidOperationException("Read-only append host.");
                }
                else
                {
                    // Ordinary object setters cannot be rolled back reliably. Validate every
                    // member and assignment before invoking any setter.
                    foreach (var pair in pairs)
                    {
                        var property = existing
                            .GetType()
                            .GetProperties()
                            .FirstOrDefault(p =>
                                string.Equals(p.Name, pair.Key, StringComparison.OrdinalIgnoreCase)
                                && p.GetIndexParameters().Length == 0
                            );
                        if (
                            property == null
                            || !property.CanWrite
                            || pair.Value != null
                                && !property.PropertyType.IsInstanceOfType(pair.Value)
                            || pair.Value == null
                                && property != null
                                && property.PropertyType.IsValueType
                                && Nullable.GetUnderlyingType(property.PropertyType) == null
                        )
                            throw new InvalidOperationException(
                                "Append property is not writable or has an incompatible type: "
                                    + pair.Key
                            );
                    }
                }
                foreach (var pair in pairs)
                    PathMembers.Set(source: existing, key: pair.Key, value: pair.Value);
            }
            else
            {
                if (
                    style != null
                    && style != ""
                    && !string.Equals(style, "Replace", StringComparison.OrdinalIgnoreCase)
                )
                    throw new ArgumentException("Unknown AddStyle.");
                Write(parent, target, value);
            }
        }

        static Signal Run(object root, Action action, Journal journal)
        {
            var op = Signal.Start("PathMutation", root);
            try
            {
                action();
                op.Result = root;
            }
            catch (Exception ex)
            {
                journal.Rollback();
                op.LogCritical(ex.Message, null, ex);
            }
            return op;
        }

        public static Signal AddPathToDictionary(
            object dictionary,
            string path,
            object value,
            string addStyle = null
        )
        {
            var journal = new Journal();
            return Run(
                dictionary,
                () =>
                {
                    var segments = Segments(path);
                    journal.Capture(dictionary);
                    Add(dictionary, segments, value, addStyle);
                },
                journal
            );
        }

        public static Signal RemovePathFromDictionary(object dictionary, string path)
        {
            var journal = new Journal();
            return Run(
                dictionary,
                () =>
                {
                    var segments = Segments(path);
                    journal.Capture(dictionary);
                    var parent = Parent(dictionary, segments, false);
                    if (!PathEngine.Step(parent, segments.Last(), out _))
                        return;
                    Delete(parent, segments.Last());
                },
                journal
            );
        }

        public static Signal MovePathInDictionary(
            object dictionary,
            string sourcePath,
            string destinationPath
        )
        {
            var journal = new Journal();
            return Run(
                dictionary,
                () =>
                {
                    MoveCore(dictionary, sourcePath, destinationPath, journal);
                },
                journal
            );
        }

        internal static Signal Apply(object source, string path, object value, string action,
            bool noReplace, bool createParents, string destinationPath, SignalLevel missingSeverity, string[] tags)
        {
            Severity.Validate(missingSeverity);
            if (action == "Remove" && missingSeverity == SignalLevel.Unspecified) missingSeverity = SignalLevel.Critical;
            var op = Signal.Start("SignalPath." + action, source);
            var journal = new Journal();
            bool attempted = false;
            List<string> segments;
            try
            {
                segments = Segments(path);
                foreach (var segment in segments) { PathEngine.ValidateSegment(segment); Member(segment); }
                if (action == "Move")
                    foreach (var segment in Segments(destinationPath)) { PathEngine.ValidateSegment(segment); Member(segment); }
            }
            catch (Exception error)
            {
                op.LogMessage(SignalLevel.Critical, "Invalid path '" + path + "': " + error.Message, tags, error);
                return op.CompletePath(new PathOutcomeData(PathMutationStatus.InvalidPath, false));
            }
            try
            {
                if (action == "Move")
                {
                    ValidateFacadeTargets(source, segments);
                    ValidateFacadeTargets(source, Segments(destinationPath));
                    if (segments.SequenceEqual(Segments(destinationPath), StringComparer.OrdinalIgnoreCase))
                    { op.Result = source; return op.CompletePath(new PathOutcomeData(PathMutationStatus.UnchangedSamePath, false)); }
                    attempted = true;
                    MoveCore(source, path, destinationPath, journal);
                    op.Result = source;
                    return op.CompletePath(new PathOutcomeData(PathMutationStatus.Moved, true));
                }
                journal.Capture(source);
                object parent = source;
                for (int i = 0; i < segments.Count - 1; i++)
                {
                    ValidateFacadeHost(parent);
                    if (parent is IList && !int.TryParse(Member(segments[i]), out _))
                        throw new FormatException("List name selection is not a mutation target.");
                    bool present = PathEngine.Step(parent, segments[i], out var next);
                    if (!present)
                    {
                        if (action == "Remove") return MissingMutation(op, path, missingSeverity, tags);
                        if (!createParents) throw new InvalidOperationException("Missing parent: " + segments[i]);
                        next = parent is SignalGrid ? (object)Signal.Start(Member(segments[i]))
                            : parent is Signal && Member(segments[i]).Equals("Pointer", StringComparison.OrdinalIgnoreCase)
                                ? new Graph() : (object)ValueData.NewDictionary();
                        if (parent is IList) throw new InvalidOperationException("Implicit list growth is unsupported.");
                        attempted = true;
                        Write(parent, segments[i], next);
                    }
                    if (next == null)
                    {
                        if (action == "Remove") return MissingMutation(op, path, missingSeverity, tags);
                        throw new InvalidOperationException("Null parent: " + segments[i]);
                    }
                    parent = next;
                }
                string target = segments.Last();
                if (parent == null)
                {
                    if (action == "Remove") return MissingMutation(op, path, missingSeverity, tags);
                    throw new InvalidOperationException("Null mutation host.");
                }
                ValidateFacadeHost(parent);
                if (parent is IList && !int.TryParse(Member(target), out _))
                    throw new FormatException("List name selection is not a mutation target.");
                bool exists = PathEngine.Step(parent, target, out var old);
                if (action == "Remove")
                {
                    if (!exists) return MissingMutation(op, path, missingSeverity, tags);
                    attempted = true; Delete(parent, target); op.Result = source;
                    return op.CompletePath(new PathOutcomeData(PathMutationStatus.Removed, true));
                }
                if (action == "Append")
                {
                    attempted = true; Add(source, segments, value, "Append"); op.Result = source;
                    return op.CompletePath(new PathOutcomeData(PathMutationStatus.Appended, true));
                }
                if (noReplace && exists)
                {
                    journal.Rollback();
                    op.LogMessage(SignalLevel.Critical, "Path conflict: " + path, tags);
                    return op.CompletePath(new PathOutcomeData(PathMutationStatus.Conflict, false));
                }
                if (parent is IList && !exists) throw new InvalidOperationException("Implicit list growth is unsupported.");
                attempted = true; Write(parent, target, value); op.Result = source;
                return op.CompletePath(new PathOutcomeData(exists ? PathMutationStatus.Replaced : PathMutationStatus.Added, true));
            }
            catch (Exception error)
            {
                bool residual = attempted;
                try { journal.Rollback(); residual = attempted && journal.HasResidualChanges(); }
                catch (Exception rollback) { error = new AggregateException(error, rollback); }
                op.LogMessage(SignalLevel.Critical, "Path mutation failed '" + path + "': " + error.Message, tags, error);
                return op.CompletePath(new PathOutcomeData(error is FormatException ? PathMutationStatus.InvalidPath : PathMutationStatus.AccessFailure, residual));
            }
        }

        static Signal MissingMutation(Signal op, string path, SignalLevel severity, string[] tags)
        {
            if (severity != SignalLevel.Unspecified) op.LogMessage(severity, "Missing path: " + path, tags);
            return op.CompletePath(new PathOutcomeData(PathMutationStatus.UnchangedMissing, false));
        }

        static void ValidateFacadeTargets(object root, List<string> segments)
        {
            object current = root;
            foreach (var segment in segments)
            {
                ValidateFacadeHost(current);
                if (current is IList && !int.TryParse(Member(segment), out _))
                    throw new FormatException("List name selection is not a mutation target.");
                if (!PathEngine.Step(current, segment, out current) || current == null) break;
            }
        }

        static void ValidateFacadeHost(object host)
        {
            if (host is string || host != null && host.GetType().IsValueType)
                throw new InvalidOperationException("Mutation host must be a mutable container.");
        }

        static void MoveCore(object dictionary, string sourcePath, string destinationPath, Journal journal)
        {
                    var source = Segments(sourcePath);
                    var destination = Segments(destinationPath);
                    if (source.SequenceEqual(destination, StringComparer.OrdinalIgnoreCase))
                        return;
                    if (
                        destination.Count > source.Count
                        && destination
                            .Take(source.Count)
                            .SequenceEqual(source, StringComparer.OrdinalIgnoreCase)
                    )
                        throw new InvalidOperationException(
                            "Cannot move an ancestor into its descendant."
                        );
                    ValidateMoveMembers(dictionary, source);
                    ValidateMoveMembers(dictionary, destination);
                    journal.Capture(dictionary, true);
                    var parent = Parent(dictionary, source, false);
                    if (!PathEngine.Step(parent, source.Last(), out var value))
                        throw new InvalidOperationException("Missing source.");
                    // A second path can alias the source container, so comparing path
                    // text alone is insufficient for ancestor protection.
                    object destinationAncestor = dictionary;
                    foreach (var segment in destination.Take(destination.Count - 1))
                    {
                        if (ReferenceEquals(destinationAncestor, value))
                            throw new InvalidOperationException(
                                "Cannot move an ancestor into its descendant."
                            );
                        if (!PathEngine.Step(destinationAncestor, segment, out destinationAncestor))
                            break;
                    }
                    if (ReferenceEquals(destinationAncestor, value))
                        throw new InvalidOperationException(
                            "Cannot move an ancestor into its descendant."
                        );
                    // Remove first so destination indexes refer to the final list.
                    Delete(parent, source.Last());
                    Add(dictionary, destination, value, null);
        }

        private static void ValidateMoveMembers(object root, List<string> segments)
        {
            object current = root;
            foreach (var segment in segments)
            {
                var contract =
                    current is Signal ? typeof(Signal)
                    : current is SignalEntry ? typeof(SignalEntry)
                    : current is Graph ? typeof(Graph)
                    : null;
                if (contract != null && !(current is Signal && segment == "$"))
                {
                    var property = contract.GetProperty(
                        Member(segment),
                        System.Reflection.BindingFlags.Public
                            | System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.IgnoreCase
                    );
                    if (property == null)
                        throw new InvalidOperationException(
                            "Transactional moves support only built-in Signal, entry and Graph members."
                        );
                }
                if (!PathEngine.Step(current, segment, out current))
                    break;
            }
        }
    }

    internal sealed class ReferenceComparer : IEqualityComparer<object>
    {
        internal static readonly ReferenceComparer Instance = new ReferenceComparer();

        public new bool Equals(object x, object y) => ReferenceEquals(x, y);

        public int GetHashCode(object obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
