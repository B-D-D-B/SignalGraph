using System;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using SovereignTrust.Adapters.Intelligence;

namespace IntelligenceFixtures;
public static partial class Cases
{
    static int RunInvocation(string output)
    {
        Root = Path.GetFullPath(output); Directory.CreateDirectory(Root); Checks.Clear(); Observations.Clear(); Bad = 0;
        Check("Invocation.RequestAndResponseDefaults", () => {
            var request = new IntelligenceHttpRequest(); var response = new IntelligenceHttpResponse();
            Need(request.Uri == null && request.Method == "Post" && request.Body == null && request.ContentType == "application/json", "Request text defaults");
            Need(request.ConnectionTimeoutSeconds == 30 && request.OperationTimeoutSeconds == 60 && request.MaximumRetryCount == 0 && request.MaximumRedirection == 0, "Timeout/policy defaults");
            Need(response.StatusCode == 0 && response.Content == null, "Response defaults");
        });
        Check("Invocation.HeadersAreOwnedAndIgnoreCase", () => {
            var first = new IntelligenceHttpRequest(); var second = new IntelligenceHttpRequest();
            first.Headers["Authorization"] = "synthetic";
            Need(first.Headers["authorization"] == "synthetic" && second.Headers.Count == 0 && !ReferenceEquals(first.Headers, second.Headers), "Independent ignore-case headers");
        });
        foreach (bool retry in new[] { false, true })
        {
            Check("Invocation.RejectsPolicyBeforeRequestUse." + (retry ? "Retry" : "Redirect"), () => {
                foreach (int value in new[] { -1, 1 }) {
                    var request = new IntelligenceHttpRequest { Uri = "invalid", Headers = null, Body = null };
                    if (retry) request.MaximumRetryCount = value; else request.MaximumRedirection = value;
                    try { new IntelligenceHttpTransport().Send(request, CancellationToken.None); }
                    catch (ArgumentException error) { Need(error.Message == "Unsupported transport policy.", "Policy is checked first"); continue; }
                    throw new InvalidOperationException("Unsupported policy was accepted.");
                }
            });
        }
        var origins = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.StartsWith("SovereignTrust.Adapters.") || new[] { "SovereignTrust.Foundation", "SignalGraph", "Newtonsoft.Json" }.Contains(a.GetName().Name)).Select(a => new { Name = a.FullName, Path = a.Location, Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(a.Location))), ALC = AssemblyLoadContext.GetLoadContext(a).Name }).ToArray();
        File.WriteAllText(Path.Combine(Root, "result.json"), JsonSerializer.Serialize(new { Provider = "Invocation", Pass = Checks.Count - Bad, Fail = Bad, Total = Checks.Count, Checks, Origins = origins, RealProviderCalls = 0, RealCodexCLI = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Invocation " + (Checks.Count - Bad) + "/" + Bad + "/" + Checks.Count); return Bad == 0 ? 0 : 1;
    }
}
