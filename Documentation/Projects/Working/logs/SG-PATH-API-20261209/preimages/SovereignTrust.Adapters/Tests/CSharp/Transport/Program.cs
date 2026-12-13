using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using SignalGraph;
using SovereignTrust.Adapters.Transport;

public static class Program
{
    public static readonly List<object> Checks = new();
    public static int Failed; public static string QueueFixture, RunId; public static readonly List<object> EnvelopeDiagnostics = new();
    public static void Need(bool condition, string message = "Predicate failed") { if (!condition) throw new InvalidOperationException(message); }
    public static void Check(string id, Action action) { try { action(); Checks.Add(new { Id = id, Pass = true }); } catch (Exception error) { Failed++; Checks.Add(new { Id = id, Pass = false, Error = error.ToString() }); Console.WriteLine("FAIL " + id + " " + error); } }
    public static int Main(string[] args)
    {
        string Arg(string key) { int n = Array.IndexOf(args, key); return n < 0 ? null : args[n + 1]; }
        string mode = Arg("--case"), output = Arg("--output"); QueueFixture=Arg("--queue-fixture"); RunId=Arg("--run-id");
        try { switch (mode) { case "DiscordReadability": DiscordReadabilityCases.Run(); break; case "Routes": RouteCases.Run(); break; case "Values": ValueCases.Run(); break; case "Discord": DiscordCases.Run(); break; case "Queue": QueueCases.Run(); QueueCases.Envelope(); break; case "Correction": DiscordCases.CorrectedHandleOnly(); QueueCases.Envelope(); break; case "Satellite": SatelliteCases.Run(); break; default: throw new ArgumentException("Unknown bounded case."); } }
        catch (Exception error) { Check("FixtureUnhandled", () => throw new InvalidOperationException("Setup failed", error)); }
        var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.StartsWith("SovereignTrust.Adapters.") || new[] { "SovereignTrust.Adapters", "SovereignTrust.Foundation", "SignalGraph", "Newtonsoft.Json", "Microsoft.Extensions.Logging.Abstractions" }.Contains(a.GetName().Name)).Select(a => new { Identity = a.FullName, Path = a.Location, Hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location))), ALC = AssemblyLoadContext.GetLoadContext(a).Name }).ToArray();
        var result = new { Case = mode, Pass = Checks.Count - Failed, Fail = Failed, Total = Checks.Count, Checks, EnvelopeDiagnostics, Assemblies = assemblies, ExternalCalls = 0, NativeSmaLoaded = AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "System.Management.Automation"), ProviderAcceptance = false };
        File.WriteAllText(output, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true })); Console.WriteLine(mode + " " + (Checks.Count - Failed) + "/" + Failed + "/" + Checks.Count); return Failed == 0 ? 0 : 1;
    }
}
