using System;
using System.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Utilities.Graph;
using V = SignalGraph.ValueData;
namespace SovereignTrust.Foundation.Utilities.Threading;
public sealed class PhaseCompletionEnvelope
{
    public string TaskId { get; set; }
    public int Index { get; set; }
    public object SelectionProvenance { get; set; }
    public object InitializationSignal { get; set; }
    public object WorkerSignal { get; set; }
    public bool InitializationFailed { get; set; }
    public bool WorkerFailed { get; set; }
    public bool Failed { get; set; }
    public string Error { get; set; }
    public static object Decode(object value, int index, Action<object, string> restore)
    {
        if (value == null)
        {
            throw new ArgumentException("Worker returned no completion envelope.");
        }
        foreach (var key in new[] { "Index", "InitializationSignal", "InitializationFailed", "WorkerSignal", "WorkerFailed", "Error" })
        {
            if (!V.Members(value).Any(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Worker envelope missing " + key);
            }
        }
        if (Convert.ToInt32(Paths.Read(value, "Index")) != index)
        {
            throw new ArgumentException("Worker envelope index mismatch.");
        }
        return V.Dictionary(
            "Index", index,
            "SelectionProvenance", Paths.Read(value, "SelectionProvenance"),
            "NativeWorkerInvocationCount", Paths.Read(value, "NativeWorkerInvocationCount"),
            "NativeWorkerAssembly", Paths.Read(value, "NativeWorkerAssembly"),
            "ExecutionRegistryIdentity", Paths.Read(value, "ExecutionRegistryIdentity"),
            "WorkerSelectionValidated", Paths.Read(value, "WorkerSelectionValidated"),
            "InitializationSignal", SignalSnapshotCodec.FromSignalRecord(Paths.Read(value, "InitializationSignal"), restore),
            "InitializationFailed", V.Truth(Paths.Read(value, "InitializationFailed")),
            "WorkerSignal", SignalSnapshotCodec.FromSignalRecord(Paths.Read(value, "WorkerSignal"), restore),
            "WorkerFailed", V.Truth(Paths.Read(value, "WorkerFailed")),
            "Error", Paths.Read(value, "Error"));
    }
}
