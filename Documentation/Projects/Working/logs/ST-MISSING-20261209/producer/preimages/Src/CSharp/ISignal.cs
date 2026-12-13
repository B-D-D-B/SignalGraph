using System;
using System.Collections.Generic;

namespace SignalGraph
{
    public interface ISignal
    {
        string Name { get; set; }
        string Id { get; set; }
        SignalLevel Level { get; set; }
        object Result { get; set; }
        object Meta { get; set; }
        object Jacket { get; set; }
        object Pointer { get; set; }
        object ReversePointer { get; set; }
        object Control { get; set; }
        DateTime CreatedDate { get; set; }
        DateTime ModifiedDate { get; set; }
        List<string> Tags { get; set; }
        List<SignalEntry> Entries { get; set; }
        List<SignalEntry> GetEntries();
        bool Failure();
        bool Success();
        bool HasResult();
        object GetResult();
        object GetResult(bool unwrap);
        void SetResult(object value);
        void SetResult(object value, bool unwrap);
        bool HasPointer();
        bool HasJacket();
        bool HasControl();
        bool HasJacketResult();
        object GetPointer();
        object GetReversePointer();
        object GetJacket();
        object GetControl();
        object GetControl(bool returnSelfForNullControl);
        Signal SetPointer(object value);
        Signal SetReversePointer(object value);
        Signal SetJacket(object value);
        void SetControl(object value);
        Signal GetResultSignal();
        Signal GetPointerSignal();
        Signal GetReversePointerSignal();
        Signal GetJacketSignal();
        object GetJacketResult();
        object GetJacketResult(bool unwrap);
        Signal SetJacketResult(object value);
        void AddTag(string tag);
        bool ContainsTag(string tag);
        string[] GetTags();
        object AddProperty(string key, object value);
        object GetProperty(string key);
        void SetMeta(object value);
        string EmojiTag { get; }
        string MetaContent { get; }
        void UpdateLevel(SignalLevel level);
        void UpdateLevel(SignalLevel level, string[] tags);
        Signal LogMessage(SignalLevel level, string message);
        Signal LogMessage(SignalLevel level, string message, string[] tags);
        Signal LogMessage(SignalLevel level, string message, string[] tags, Exception exception);
        Signal LogInformation(string message);
        Signal LogInformation(string message, string[] tags);
        Signal LogWarning(string message);
        Signal LogWarning(string message, string[] tags);
        Signal LogCritical(string message);
        Signal LogCritical(string message, string[] tags);
        Signal LogCritical(string message, string[] tags, Exception exception);
        Signal LogVerbose(string message);
        Signal LogRetry(string message);
        Signal LogDiagram(string message);
        Signal LogRecovery(string message);
        Signal LogMute(string message);
        Signal MergeSignal(params Signal[] signals);
        Signal MergeSignal(Signal[] signals, string includeFilter, string excludeFilter);
        bool MergeSignalAndVerifyFailure(params Signal[] signals);
        bool MergeSignalAndVerifySuccess(Signal[] signals);
        bool MergeSignalAndVerifySuccess(Signal[] signals, bool muteCritical);
        bool MergeSignalAndVerifySuccess(Signal[] signals, bool muteCritical, string muteMessage);
        Graph CreateGraph();
        Signal[] GetLineage();
        string ToJson();
        string ToGraphJson();
    }
}
