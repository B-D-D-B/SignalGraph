using Azure.Core;
using SovereignTrust.Conductor.Hosting;

namespace SovereignTrust.Conductor.ConsoleHost;

public static class ConsoleApplication
{
    public const string Usage = "Usage: conductor <app.json> [--agent NAME] [--role NAME] [--plan NAME] [--content-root PATH]";

    public static Func<int, string, bool> DiagnosticWriter(TextWriter error)
    {
        var sync = new object();
        return (_, line) => { lock (sync) { try { error.WriteLine(line); return true; } catch { return false; } } };
    }

    public static async Task<int> RunAsync(string[] args, ApplicationHost host, TokenCredential credential,
        TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        if (args.Length == 1 && args[0] is "--help" or "-h")
        {
            await output.WriteLineAsync(Usage);
            return 0;
        }
        var request = Parse(args);
        if (request is null)
        {
            await error.WriteLineAsync(Usage);
            return 2;
        }
        var outcome = await host.RunAsync(request, credential, cancellationToken);
        if (outcome.Status == "Completed" && outcome.CleanupErrorCode is null)
        {
            if (outcome.HasResult)
                await output.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(outcome.Result));
            await output.WriteLineAsync("Completed.");
            return 0;
        }
        await error.WriteLineAsync(outcome.ErrorCode ?? outcome.Status);
        if (outcome.CleanupErrorCode is not null)
            await error.WriteLineAsync(outcome.CleanupErrorCode);
        return IsConfigurationError(outcome.ErrorCode) ? 2 : 1;
    }

    public static bool IsConfigurationError(string? code) => code is not null
        && code is not "RuntimeFailed" and not "NativeRuntimeUnavailable" and not "CancellationRequested";

    private static AppRequest? Parse(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith('-') || string.IsNullOrWhiteSpace(args[0]))
            return null;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var optionIndex = 1; optionIndex < args.Length; optionIndex += 2)
        {
            if (optionIndex + 1 >= args.Length || args[optionIndex] is not ("--agent" or "--role" or "--plan" or "--content-root")
                || args[optionIndex + 1].StartsWith('-') || string.IsNullOrWhiteSpace(args[optionIndex + 1])
                || !options.TryAdd(args[optionIndex], args[optionIndex + 1])) return null;
        }
        return new(args[0], options.GetValueOrDefault("--agent"), options.GetValueOrDefault("--role"),
            options.GetValueOrDefault("--plan"), options.GetValueOrDefault("--content-root"));
    }
}
