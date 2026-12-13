using SignalGraph;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using SovereignTrust.Foundation.Classes.Adapters.Condenser;
using V = SignalGraph.ValueData;

internal static class Wave5Boundary
{
    static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--tree-fixture")
        {
            var start = new ProcessStartInfo(args[1]) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string argument in new[] { "-NoProfile", "-Command", "Start-Sleep -Seconds 10" }) start.ArgumentList.Add(argument);
            using var descendant = Process.Start(start) ?? throw new IOException("Fixture descendant did not start.");
            File.WriteAllText(args[2] + ".start", descendant.StartTime.ToUniversalTime().ToString("O"));
            File.WriteAllText(args[2], descendant.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            System.Threading.Thread.Sleep(10000);
            return 0;
        }
        if (args.Length != 3) throw new ArgumentException("Receipt, installed pwsh and source ProcessChild fixture are required.");
        string resources = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0])), "owned-process-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(resources)) throw new IOException("Owned resources must be new.");
        Directory.CreateDirectory(resources);
        var rows = new List<object>(); int failures = 0; object treeProof = null;
        void Check(string name, Func<bool> test)
        {
            if (Environment.GetEnvironmentVariable("WAVE5_BOUNDARY_CASE") is string only && only != name) return;
            try { bool pass = test(); if (!pass) failures++; rows.Add(V.Dictionary("Name", name, "Pass", pass)); }
            catch (Exception error) { if (error.Message.StartsWith("UnsafeState:", StringComparison.Ordinal)) throw; failures++; rows.Add(V.Dictionary("Name", name, "Pass", false, "Error", error.Message)); }
        }
        var process = new ProcessCondenser();
        object Config(string mode, int timeout = 5000, string value = "hello world") => V.Dictionary("Config", V.Dictionary("Executable", args[1], "Arguments", new[] { "-NoProfile", "-File", args[2], mode, value }, "TimeoutMilliseconds", timeout, "MaximumOutputBytes", 1024, "MaximumErrorBytes", 1024));
        SignalGraph.Signal Run(object plan)
        {
            var result = process.Invoke("Process", "Run", null, plan, null);
            if (result.Entries.Any(entry => entry.Message.StartsWith("Process cleanup uncertain", StringComparison.Ordinal))) throw new IOException("UnsafeState: cleanup uncertain; stop remaining fixtures.");
            if (process.LastStartedProcessId is int pid)
            {
                try { using var child = Process.GetProcessById(pid); if (child.StartTime.ToUniversalTime() == process.LastStartedProcessUtc && !child.HasExited) throw new IOException("UnsafeState: known child remains alive."); }
                catch (ArgumentException) { }
            }
            return result;
        }
        bool Failed(object plan) { var r = Run(plan); return r.Failure() && !r.HasResult(); }
        Check("Process.SpaceArgument", () => { var result = process.Invoke("Process", "Run", null, Config("Echo"), null); return !result.Failure() && result.HasResult() && Encoding.UTF8.GetString((byte[])Paths.Read(result.Result, "StandardOutputBytes")) == "hello world"; });
        Check("Process.ActivityExactCase", () => { var result = process.Invoke("Process", "run", null, Config("Echo"), null); return result.Failure() && !result.HasResult(); });
        Check("Process.BinaryOutput", () => { var result = Run(Config("Binary")); return !result.Failure() && Convert.ToHexString((byte[])Paths.Read(result.Result, "StandardOutputBytes")) == "000100FF"; });
        Check("Process.BinaryInput", () => { var plan = Config("Stdin"); Paths.Write(plan, "Config.InputBytes", new byte[] { 0, 1, 255 }); var result = Run(plan); return !result.Failure() && Convert.ToHexString((byte[])Paths.Read(result.Result, "StandardOutputBytes")) == "0001FF"; });
        Check("Process.ZeroByteInput", () => { var plan = Config("Stdin"); Paths.Write(plan, "Config.InputBytes", Array.Empty<byte>()); var result = Run(plan); return !result.Failure() && ((byte[])Paths.Read(result.Result, "StandardOutputBytes")).Length == 0; });
        Check("Process.NonzeroExitIsResult", () => { var result = Run(Config("Nonzero")); return !result.Failure() && (int)Paths.Read(result.Result, "ExitCode") == 7 && Encoding.UTF8.GetString((byte[])Paths.Read(result.Result, "StandardErrorBytes")) == "diagnostic"; });
        Check("Process.OutputCap", () => { var plan = Config("Flood"); Paths.Write(plan, "Config.MaximumOutputBytes", 32); return Failed(plan); });
        Check("Process.ErrorCap", () => Failed(Config("ErrorFlood")));
        Check("Process.TimeoutAndCleanupBound", () => { var clock = Stopwatch.StartNew(); bool failed = Failed(Config("Sleep", 100)); return failed && clock.ElapsedMilliseconds < 4500; });
        Check("Process.BlockedBinaryInput", () => { var plan = Config("BlockStdin", 100); Paths.Write(plan, "Config.InputBytes", new byte[8388608]); return Failed(plan); });
        Check("Process.TreeTermination", () =>
        {
            string marker = Path.Combine(resources, "descendant.pid"); var clock = Stopwatch.StartNew();
            var plan = Config("Tree", 1500, marker);
            Paths.Write(plan, "Config.Executable", Environment.ProcessPath);
            Paths.Write(plan, "Config.Arguments", new[] { typeof(Wave5Boundary).Assembly.Location, "--tree-fixture", args[1], marker });
            var result = Run(plan);
            bool failed = result.Failure() && !result.HasResult();
            var proof = V.Dictionary("Failed", failed, "ElapsedMs", clock.ElapsedMilliseconds, "MarkerExists", File.Exists(marker), "RootPid", process.LastStartedProcessId, "RootStartUtc", process.LastStartedProcessUtc, "Critical", result.Entries.Where(e => e.Level.ToString() == "Critical").Take(3).Select(e => e.Message).ToArray());
            Paths.Write(proof, "RootExecutable", Environment.ProcessPath);
            Paths.Write(proof, "RootArguments", Paths.Read(plan, "Config.Arguments"));
            treeProof = proof;
            if (!failed || clock.ElapsedMilliseconds >= 6000 || !File.Exists(marker)) return false;
            string startMarker = marker + ".start";
            if (!File.Exists(startMarker)) throw new IOException("UnsafeState: descendant start identity missing.");
            DateTime expectedStart = DateTime.Parse(File.ReadAllText(startMarker), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
            Paths.Write(proof, "ExpectedDescendantStartUtc", expectedStart);
            int pid = int.Parse(File.ReadAllText(marker)); System.Threading.Thread.Sleep(100);
            Paths.Write(proof, "DescendantPid", pid);
            Process child;
            try { child = Process.GetProcessById(pid); }
            catch (ArgumentException) { Paths.Write(proof, "DescendantAbsent", true); return true; }
            using (child)
            {
                DateTime actualStart = child.StartTime.ToUniversalTime();
                Paths.Write(proof, "DescendantStartUtc", actualStart);
                if (actualStart != expectedStart) throw new IOException("UnsafeState: descendant PID identity differs; no kill attempted.");
                bool exited = child.HasExited;
                Paths.Write(proof, "DescendantExited", exited);
                if (!exited)
                {
                    Paths.Write(proof, "RecoveryCleanupAttempted", true);
                    try { child.Kill(true); if (!child.WaitForExit(6000)) throw new IOException("Known descendant did not exit."); }
                    catch (Exception error) { throw new IOException("UnsafeState: known descendant cleanup uncertain.", error); }
                    Paths.Write(proof, "RecoveryCleanupConfirmed", true);
                }
                return exited;
            }
        });
        Check("Process.InvalidTimeout", () => { var plan = Config("Echo"); Paths.Write(plan, "Config.TimeoutMilliseconds", 0); return Failed(plan); });
        Check("Process.TypedTimeout", () => { var plan = Config("Echo"); Paths.Write(plan, "Config.TimeoutMilliseconds", "5000"); return Failed(plan); });
        Check("Process.ScalarArgumentsRejected", () => { var plan = Config("Echo"); Paths.Write(plan, "Config.Arguments", "echo"); return Failed(plan); });
        Check("Process.NonstringArgumentRejected", () => { var plan = Config("Echo"); Paths.Write(plan, "Config.Arguments", new object[] { false }); return Failed(plan); });
        Check("Process.NonbinaryInputRejected", () => { var plan = Config("Echo"); Paths.Write(plan, "Config.InputBytes", new object[] { 0, 1 }); return Failed(plan); });
        Check("Process.StartFailureAbsentResult", () => { var plan = Config("Echo"); Paths.Write(plan, "Config.Executable", args[2]); return Failed(plan); });
        Check("Process.OrderedLiteralArgv", () =>
        {
            string fixture = Path.Combine(resources, "argv.ps1"); File.WriteAllText(fixture, "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);[Console]::Write(($args|ConvertTo-Json -Compress))", new UTF8Encoding(false));
            var expected = new[] { "space value", "", "Ω", "$literal", "quote\"value", "a;b", "last" };
            var plan = Config("Echo"); Paths.Write(plan, "Config.Arguments", new[] { "-NoProfile", "-File", fixture }.Concat(expected).ToArray());
            var result = Run(plan); if (result.Failure()) return false;
            var actual = V.Items(V.Parse(Encoding.UTF8.GetString((byte[])Paths.Read(result.Result, "StandardOutputBytes")))).Select(V.Text);
            return expected.SequenceEqual(actual);
        });
        Check("Rest.InvalidActivityBeforeTransport", () => { var result = new RestCondenser().Invoke("Rest", "Unknown", null, V.Dictionary(), null); return result.Failure() && !result.HasResult(); });
        if (!Path.GetFullPath(resources).StartsWith(Path.GetDirectoryName(Path.GetFullPath(args[0])) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("Owned cleanup path escaped receipt directory.");
        Directory.Delete(resources, true);
        File.WriteAllText(args[0], V.Json(V.Dictionary("Pass", rows.Count - failures, "Fail", failures, "Total", rows.Count, "Cases", rows, "TreeProof", treeProof, "OwnedResourcesRemoved", !Directory.Exists(resources), "NativeBoundaryAssembly", typeof(ProcessCondenser).Assembly.Location, "AcceptedCoreAssembly", typeof(SovereignTrust.Foundation.Classes.Conduction.Conductor).Assembly.Location), true));
        Console.WriteLine("Wave5 boundary " + (rows.Count - failures) + "/" + failures + "/" + rows.Count);
        return failures == 0 ? 0 : 1;
    }
}
