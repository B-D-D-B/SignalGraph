using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace SignalGraph
{
    public class SignalEntry : ISignalEntry
    {
        private SignalLevel level = SignalLevel.Information;
        public SignalLevel Level
        {
            get => level;
            set => level = Severity.Concrete(value);
        }
        public string Message { get; set; }
        private List<string> tags = new List<string>();

        public List<string> Tags
        {
            get => tags;
            set => tags = value ?? new List<string>();
        }
        public object Meta { get; set; } = ValueData.NewDictionary();

        [JsonIgnore]
        public Signal Signal { get; set; }

        [JsonIgnore]
        public Exception Exception { get; set; }
        public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
        public DateTime ModifiedDate { get; set; } = DateTime.UtcNow;
        public DateTime? LastModifiedDate { get; set; }
        public string CreatedBy { get; set; }
        public string LastModifiedBy { get; set; }
        public bool IsReadOnly { get; set; }

        public SignalEntry() { }

        public SignalEntry(Signal signal, SignalLevel level, string message)
            : this(signal, level, message, null, null, null) { }

        public SignalEntry(Signal signal, SignalLevel level, string message, string[] tags)
            : this(signal, level, message, tags, null, null) { }

        public SignalEntry(
            Signal signal,
            SignalLevel level,
            string message,
            string[] tags,
            Exception exception
        )
            : this(signal, level, message, tags, exception, null) { }

        public SignalEntry(
            Signal signal,
            SignalLevel level,
            string message,
            string[] tags,
            Exception exception,
            object meta
        )
        {
            Level = level;
            Signal = signal;
            Message = RemoveLeadingEmoji(message?.Replace("\r", "\\r").Replace("\n", "\\n"));
            if (meta != null)
                Meta = meta;
            if (tags != null)
                foreach (var tag in tags)
                    AddTag(tag);
            AddProperty("Type", "SignalEntry");
            Exception = exception;
            ProcessException(exception);
        }

        public bool ContainsTag(string tag) =>
            Tags.Exists(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));

        public void AddTag(string tag)
        {
            if (!ContainsTag(tag))
                Tags.Add(tag);
            AddProperty("Tags", Tags.ToArray());
        }

        public object AddProperty(string key, object value)
        {
            PathMembers.Set(source: Meta, key: key, value: value);
            return value;
        }

        public void ProcessException(Exception exception)
        {
            if (exception != null)
            {
                AddProperty("ExceptionMessage", exception.Message);
                AddProperty("ExceptionStackTrace", exception.StackTrace);
            }
        }

        public string MetaContent => JsonConvert.SerializeObject(Meta);
        public int LevelValue => Severity.Rank(Level);
        public string EmojiTag =>
            "✨" + (Exception == null ? Emoji.For(Level) : "🔥") + Emoji.Adornment(Signal);

        public static string RemoveLeadingEmoji(string text) => Emoji.RemoveLeadingEmoji(text);
    }

    public sealed class SignalEntryComparer : IEqualityComparer<SignalEntry>
    {
        public bool Equals(SignalEntry x, SignalEntry y) =>
            ReferenceEquals(x, y)
            || x != null
                && y != null
                && x.CreatedDate == y.CreatedDate
                && x.Message == y.Message
                && x.Level == y.Level;

        public int GetHashCode(SignalEntry value) =>
            value == null
                ? 0
                : value.CreatedDate.GetHashCode()
                    ^ (value.Message?.GetHashCode() ?? 0)
                    ^ value.Level.GetHashCode();
    }
}
