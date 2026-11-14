using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Newtonsoft.Json;

namespace SignalGraph
{
    public partial class Signal
    {
        [DataMember]
        public string Name { get; set; }

        [DataMember]
        public string Id { get; set; } = Guid.NewGuid().ToString();

        [DataMember]
        public DateTime CreatedDate { get; set; } = DateTime.UtcNow;

        [DataMember]
        public DateTime ModifiedDate { get; set; } = DateTime.UtcNow;

        [DataMember]
        public List<string> Tags { get; set; } = new List<string>();

        [DataMember]
        public object Meta { get; set; } = Paths.NewDictionary();

        [DataMember]
        public object Result
        {
            get => result;
            set => result = NormalizeResult(value);
        }

        private object result;

        protected virtual object NormalizeResult(object value) => value;

        [JsonIgnore]
        public object Pointer { get; set; }

        [JsonIgnore]
        public object ReversePointer { get; set; }

        [JsonIgnore]
        public object Jacket { get; set; }

        [JsonIgnore]
        public object Control { get; set; }

        public static Signal Named(string name, object reversePointer = null) =>
            new Signal { Name = name, ReversePointer = reversePointer };

        public static Signal StartSignal(string name, object reversePointer = null) =>
            Named(name, reversePointer);

        public void AddTag(string tag)
        {
            if (!Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                Tags.Add(tag);
            AddProperty("Tags", Tags);
        }

        public bool ContainsTag(string tag) => Tags.Contains(tag, StringComparer.OrdinalIgnoreCase);

        public string[] GetTags() => Tags.ToArray();

        public object AddProperty(string key, object value)
        {
            Paths.WriteMember(Meta, key, value);
            return value;
        }

        public object GetProperty(string key) =>
            Paths.TryMember(Meta, key, out var value) ? value : null;

        public string MetaContent => JsonConvert.SerializeObject(Meta);
        public string EmojiTag => "⭐" + Emoji.For(Level);

        public void SetMeta(object value) => Meta = value;

        public void SetResult(object value, bool unwrap = false) =>
            Result = unwrap ? Unwrap(value) : value;

        public object GetResult(bool unwrap = false) => unwrap ? Unwrap(Result) : Result;

        public bool HasResult() => Result != null;

        public static object Unwrap(object value)
        {
            var seen = new HashSet<Signal>();
            while (value is Signal signal)
            {
                if (!seen.Add(signal))
                    throw new InvalidOperationException("Signal result cycle.");
                value = signal.Result;
            }
            return value;
        }

        public bool HasPointer() => Pointer != null;

        public bool HasJacket() => Jacket != null;

        public bool HasControl() => Control != null;

        public object GetPointer() => Pointer;

        public object GetReversePointer() => ReversePointer;

        public object GetJacket() => Jacket;

        public object GetControl(bool returnSelfForNullControl = false) =>
            Control ?? (returnSelfForNullControl ? this : null);

        public void SetControl(object value) => Control = value;

        public Signal SetPointer(object value)
        {
            Pointer = Unwrap(value);
            return Wrap(this);
        }

        public Signal SetReversePointer(object value)
        {
            ReversePointer = value;
            return Wrap(this);
        }

        public Signal SetJacket(object value)
        {
            if (value != null)
                Jacket = value;
            return Wrap(this);
        }

        internal static Signal Wrap(object value)
        {
            var op = Named("Operation");
            op.Result = value;
            return op;
        }

        Signal Access(object value, string slot)
        {
            var op = Named("Get" + slot + "Signal:" + Name);
            if (value == null)
                op.LogCritical(slot + " is missing.");
            else if (slot == "Pointer")
                op.Pointer = value;
            else if (slot == "ReversePointer")
                op.ReversePointer = value;
            else
                op.Result = value;
            return op;
        }

        public Signal GetResultSignal() => Access(Result, "Result");

        public Signal GetPointerSignal() => Access(Pointer, "Pointer");

        public Signal GetReversePointerSignal() => Access(ReversePointer, "ReversePointer");

        public Signal GetJacketSignal() => Access(Jacket, "Jacket");

        public bool HasJacketResult() => Jacket is Signal signal && signal.HasResult();

        public object GetJacketResult(bool unwrap = false) => (Jacket as Signal)?.GetResult(unwrap);

        public Signal SetJacketResult(object value)
        {
            var jacket = Jacket as Signal ?? Named(Name + " Jacket");
            Jacket = jacket;
            jacket.SetResult(value);
            return jacket;
        }

        public List<SignalFeedbackEntry> GetEntries() => Entries;

        public Graph CreateGraph() => Graph.ResolveGraph(this);

        public Signal[] GetLineage()
        {
            var found = new HashSet<object>(ReferenceComparer.Instance) { this };
            var output = new List<Signal>();
            var pending = new Stack<object>();
            pending.Push(Pointer);
            while (pending.Count > 0)
            {
                var value = pending.Pop();
                if (value == null || value is string || !found.Add(value))
                    continue;
                if (value is Signal s)
                {
                    output.Add(s);
                    pending.Push(s.Pointer);
                }
                else if (value is IEnumerable items)
                {
                    // Reverse push order preserves the source depth-first enumeration order.
                    var children = items.Cast<object>().ToArray();
                    for (int i = children.Length - 1; i >= 0; i--)
                        pending.Push(children[i]);
                }
            }
            return output.ToArray();
        }

        public void UpdateLevel(SignalFeedbackLevel level, IEnumerable<string> tags = null)
        {
            var set = new HashSet<string>(tags ?? new string[0], StringComparer.OrdinalIgnoreCase);
            if (set.Contains("Recovery") || set.Contains("Mute"))
            {
                if (Level == SignalFeedbackLevel.Critical)
                    Level = SignalFeedbackLevel.Warning;
            }
            else if (!set.Contains("Diagram"))
                SetFeedbackLevel(level);
        }

        public Signal LogParity(
            string level,
            string message,
            string[] tags = null,
            Exception exception = null
        )
        {
            if (
                !Enum.TryParse(level, true, out SignalFeedbackLevel severity)
                || !Enum.IsDefined(typeof(SignalFeedbackLevel), severity)
            )
                throw new ArgumentException("Unknown severity.");
            var entry = new SignalFeedbackEntry(
                severity,
                SignalFeedbackEntry.RemoveLeadingEmoji(
                    message?.Replace("\r", "\\r").Replace("\n", "\\n")
                ),
                exception
            )
            {
                Signal = this,
                Tags = new List<string>(tags ?? new string[0]),
            };
            entry.ProcessException(exception);
            Entries.Add(entry);
            UpdateLevel(severity, tags);
            CreateFeedbackEntry(severity, message, exception);
            return this;
        }

        public Signal LogDiagram(string message) =>
            LogParity("Information", message, new[] { "Diagram" });

        public Signal LogRecovery(string message) =>
            LogParity("Information", message, new[] { "Recovery" });

        public Signal LogMute(string message) =>
            LogParity("Information", message, new[] { "Mute" });

        public Signal MergeSignal(Signal[] signals, string includeFilter, string excludeFilter)
        {
            foreach (var s in signals ?? new Signal[0])
                if (s != null && s != this)
                    foreach (var e in s.Entries.ToArray())
                        if (
                            (includeFilter == null || e.ContainsTag(includeFilter))
                            && (excludeFilter == null || !e.ContainsTag(excludeFilter))
                        )
                        {
                            Entries.Add(e);
                            UpdateLevel(e.Level, e.Tags);
                        }
            return this;
        }

        public bool MergeSignalAndVerifyFailure(params Signal[] signals)
        {
            MergeSignal(signals);
            return Failure;
        }

        public bool MergeSignalAndVerifySuccess(
            Signal[] signals,
            bool muteCritical,
            string muteMessage = null
        )
        {
            MergeSignal(signals);
            bool success = Success;
            if (!success && muteCritical)
                LogMute(muteMessage ?? "Critical operation muted.");
            return success;
        }

        public string ToGraphJson() => GraphJson.Write(this);

        sealed class EmptyScope : IDisposable
        {
            internal static readonly EmptyScope Instance = new EmptyScope();

            public void Dispose() { }
        }
    }

    public partial class SignalFeedbackEntry
    {
        [JsonIgnore]
        public Signal Signal { get; set; }

        [DataMember]
        public List<string> Tags { get; set; } = new List<string>();

        [DataMember]
        public object Meta { get; set; } = Paths.NewDictionary();

        [DataMember]
        public DateTime ModifiedDate { get; set; } = DateTime.UtcNow;

        public bool ContainsTag(string tag) => Tags.Contains(tag, StringComparer.OrdinalIgnoreCase);

        public void AddTag(string tag)
        {
            if (!ContainsTag(tag))
                Tags.Add(tag);
            AddProperty("Tags", Tags);
        }

        public object AddProperty(string key, object value)
        {
            Paths.WriteMember(Meta, key, value);
            return value;
        }

        public string MetaContent => JsonConvert.SerializeObject(Meta);
        public string EmojiTag => "✨" + (Exception == null ? Emoji.For(Level) : "🔥");
        public int LevelValue =>
            Level == SignalFeedbackLevel.Critical ? 3
            : Level == SignalFeedbackLevel.Warning ? 2
            : Level == SignalFeedbackLevel.Information ? 1
            : 0;

        public void ProcessException(Exception exception)
        {
            if (exception != null)
            {
                AddProperty("ExceptionMessage", exception.Message);
                AddProperty("ExceptionStackTrace", exception.StackTrace);
            }
        }

        public static string RemoveLeadingEmoji(string text) => Emoji.RemoveLeadingEmoji(text);
    }

    public static class Emoji
    {
        public static string For(SignalFeedbackLevel level) =>
            level == SignalFeedbackLevel.Critical ? "❌"
            : level == SignalFeedbackLevel.Warning ? "⚠️"
            : level == SignalFeedbackLevel.Information ? "✅"
            : "";

        public static bool ResolveStartsWithEmoji(string text) =>
            !string.IsNullOrEmpty(text)
            && (
                char.IsSurrogatePair(text, 0)
                || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(text, 0)
                    == System.Globalization.UnicodeCategory.OtherSymbol
            );

        public static string RemoveLeadingEmoji(string text)
        {
            if (!ResolveStartsWithEmoji(text))
                return text;
            var size = System.Globalization.StringInfo.GetNextTextElement(text).Length;
            return text.Substring(size);
        }
    }
}
