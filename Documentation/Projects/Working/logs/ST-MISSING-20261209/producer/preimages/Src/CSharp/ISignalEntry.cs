using System;
using System.Collections.Generic;

namespace SignalGraph
{
    public interface ISignalEntry
    {
        SignalLevel Level { get; set; }
        string Message { get; set; }
        List<string> Tags { get; set; }
        object Meta { get; set; }
        Signal Signal { get; set; }
        Exception Exception { get; set; }
        DateTime CreatedDate { get; set; }
        DateTime ModifiedDate { get; set; }
        DateTime? LastModifiedDate { get; set; }
        string CreatedBy { get; set; }
        string LastModifiedBy { get; set; }
        bool IsReadOnly { get; set; }
        bool ContainsTag(string tag);
        void AddTag(string tag);
        object AddProperty(string key, object value);
        void ProcessException(Exception exception);
        int LevelValue { get; }
        string EmojiTag { get; }
        string MetaContent { get; }
    }
}
