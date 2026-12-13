using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SignalGraph;
using SovereignTrust.Foundation.Utilities.Graph;
using V = SignalGraph.ValueData;

public static partial class Wave5RuntimeSuite
{
    static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2 || File.Exists(args[0])) throw new ArgumentException("New receipt and optional deliberate-failure flag required.");
        var rows = new List<object>(); int failures = 0;
        void Check(string name, Func<bool> assertion)
        {
            try { bool pass = assertion(); if (!pass) failures++; rows.Add(V.Dictionary("Name", name, "Pass", pass)); }
            catch (Exception error) { failures++; rows.Add(V.Dictionary("Name", name, "Pass", false, "Error", error.Message)); }
        }
        Signal New(string name) { var item = Signal.Start(name); item.SetPointer(Graph.Start(name + ".Graph", item, false).Result); return item; }
        Check("Snapshot.LaunchIsolation", () =>
        {
            var source = New("Source"); var data = V.Dictionary("Nested", V.Dictionary("Count", 1)); ((Graph)source.Pointer).RegisterResultAsSignal("Shared", data); source.SetResult(false);
            var json = SignalSnapshotCodec.Export(source); Paths.Write(data, "Nested.Count", 2);
            var target = New("Target"); var imported = SignalSnapshotCodec.Import((string)json.Result, target, "Requested"); var item = (Signal)imported.Result;
            return !imported.Failure() && item.Name == "Requested" && ReferenceEquals(item.Pointer, target.Pointer) && item.HasResult() && item.Result is false && Convert.ToInt64(Paths.Read(((Graph)item.Pointer).Grid["Shared"].Result, "Nested.Count")) == 1 && !ReferenceEquals(data, ((Graph)item.Pointer).Grid["Shared"].Result);
        });
        Check("Snapshot.EnvironmentIdentity", () =>
        {
            var source = New("Source"); ((Graph)source.Pointer).RegisterResultAsSignal("Environment", "Parent"); var target = New("Target"); var environment = Signal.Start("Worker"); environment.SetResult("Worker"); ((Graph)target.Pointer).RegisterSignal("Environment", environment);
            var result = SignalSnapshotCodec.Import((string)SignalSnapshotCodec.Export(source).Result, target);
            return !result.Failure() && ReferenceEquals(((Graph)target.Pointer).Grid["Environment"], environment) && (string)environment.Result == "Worker";
        });
        foreach (var value in new object[] { false, 0L, "", null }) Check("Snapshot.Result." + (value?.GetType().Name ?? "Null"), () =>
        {
            var source = New("Source"); source.SetResult(value); var target = New("Target"); var result = SignalSnapshotCodec.Import((string)SignalSnapshotCodec.Export(source).Result, target); var item = (Signal)result.Result;
            return !result.Failure() && item.HasResult() == source.HasResult() && Equals(item.Result, value);
        });
        Check("Snapshot.EmptyGraphDefaultName", () => { var target = New("Target"); var result = SignalSnapshotCodec.Import("{\"Signals\":[]}", target); return !result.Failure() && ((Signal)result.Result).Name == "BackgroundPhaseItem" && ((Graph)target.Pointer).Grid.Count == 0; });
        Check("Snapshot.DuplicateFirstWins", () => { var target = New("Target"); var result = SignalSnapshotCodec.Import("{\"Signals\":[{\"Key\":\"A\",\"HasResult\":true,\"Result\":false},{\"Key\":\"A\",\"HasResult\":true,\"Result\":0}]}", target); return !result.Failure() && ((Graph)target.Pointer).Grid["A"].Result is false; });
        foreach (string json in new[] { "{", "{}", "{\"Signals\":null}" }) Check("Snapshot.Invalid." + json, () => { var result = SignalSnapshotCodec.Import(json, New("Target")); return result.Failure() && !result.HasResult(); });
        Check("Snapshot.MissingPointers", () => SignalSnapshotCodec.Export(Signal.Start("NoGraph")).Failure() && SignalSnapshotCodec.Import("{\"Signals\":[]}", Signal.Start("NoTarget")).Failure());
        Check("Snapshot.CycleFailsBeforeJson", () => { var item = New("Cycle"); var data = V.Dictionary(); Paths.WriteMember(data, "Self", data); item.SetResult(data); var result = SignalSnapshotCodec.Export(item); return result.Failure() && !result.HasResult(); });
        Check("Snapshot.LiveGraphRejected", () => { var item = New("Live"); item.SetResult(item.Pointer); var result = SignalSnapshotCodec.Export(item); return result.Failure() && !result.HasResult(); });
        Check("Record.Null", () => SignalSnapshotCodec.ToSignalRecord(null, true) == null && SignalSnapshotCodec.FromSignalRecord(null) == null);
        Check("Record.CriticalResultAndContext", () =>
        {
            var input = Signal.Start("Critical"); input.LogMessage("Critical", "Keep primary", new[] { "tag" }, new InvalidOperationException("Synthetic")); input.SetResult(false); input.AddProperty("CleanupComplete", true);
            int reads = 0, restores = 0; object originalEntry = input.Entries.Single(); object restoredEntry = null;
            var record = SignalSnapshotCodec.ToSignalRecord(input, true, entry => { if (!ReferenceEquals(entry, originalEntry)) throw new Exception("Reader identity changed"); reads++; return "bounded-context"; });
            var output = SignalSnapshotCodec.FromSignalRecord(record, (entry, json) => { if (json != "bounded-context") throw new Exception("Context changed"); restoredEntry = entry; restores++; });
            return output.Failure() && output.HasResult() && output.Result is false && reads == 1 && restores == 1 && ReferenceEquals(restoredEntry, output.Entries.Single()) && output.Entries.Single().Message == "Keep primary" && output.Entries.Single().Exception is InvalidOperationException && Equals(output.GetProperty("CleanupComplete"), true);
        });
        Check("Record.IncludeFalse", () => { var input = Signal.Start("IncludeFalse"); input.SetResult(0); return !SignalSnapshotCodec.FromSignalRecord(SignalSnapshotCodec.ToSignalRecord(input, false)).HasResult(); });
        Check("Record.ContextCannotSilentlyDrop", () => { var input = Signal.Start("Context"); input.LogMessage("Information", "Keep"); var record = SignalSnapshotCodec.ToSignalRecord(input, false, entry => "bounded-context"); try { SignalSnapshotCodec.FromSignalRecord(record); return false; } catch (InvalidOperationException) { return true; } });
        Check("Record.AbsentContextIsNull", () => { var input = Signal.Start("Context"); input.LogMessage("Information", "No verified context"); var record = SignalSnapshotCodec.ToSignalRecord(input, false, entry => ""); return Paths.Read(V.Items(Paths.Read(record, "Entries"))[0], "ContextJson") == null; });
        foreach (object entries in new object[] { null, new[] { V.Dictionary() } }) Check("Record.MissingEntrySeverityRejected", () => { var record = V.Dictionary("Name", "Missing", "Entries", entries); try { SignalSnapshotCodec.FromSignalRecord(record); return false; } catch (ArgumentException) { return true; } });
        Check("Record.EmptyEntryArrayAccepted", () => SignalSnapshotCodec.FromSignalRecord(V.Dictionary("Name", "Empty", "Entries", Array.Empty<object>())).Entries.Count == 0);
        if (args.Length == 2) Check("Harness.DeliberateFailure", () => false);
        File.WriteAllText(args[0], V.Json(V.Dictionary("Pass", rows.Count - failures, "Fail", failures, "Total", rows.Count, "Cases", rows, "NativeAssembly", typeof(SignalSnapshotCodec).Assembly.Location, "CoreAssembly", typeof(SovereignTrust.Foundation.Classes.Conduction.Conductor).Assembly.Location), true));
        Console.WriteLine("Wave5 codec " + (rows.Count - failures) + "/" + failures + "/" + rows.Count);
        return failures == 0 ? 0 : 1;
    }
}
