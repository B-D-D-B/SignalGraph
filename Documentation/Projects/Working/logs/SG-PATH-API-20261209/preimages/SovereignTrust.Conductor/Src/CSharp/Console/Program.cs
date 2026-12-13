using SovereignTrust.Conductor.Hosting;
using SovereignTrust.Conductor.ConsoleHost;

using var operationCancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancelHandler = (_, args) => { args.Cancel = true; operationCancellation.Cancel(); };
System.Console.CancelKeyPress += cancelHandler;
try
{
    var diagnostics = ConsoleApplication.DiagnosticWriter(System.Console.Error);
    return await ConsoleApplication.RunAsync(args,
        new ApplicationHost(new AppLoader(), new NativeRuntimeFactory(diagnostics, allowedLoggingAdapters:
            (Environment.GetEnvironmentVariable("CONDUCTOR_LOGGING_ALLOWED_ADAPTERS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
            (stage, code, type) => diagnostics(4, $"HostDiagnostic stage={stage} code={code} exceptionType={type}")),
        HostCredentials.Developer(), System.Console.Out, System.Console.Error, operationCancellation.Token);
}
finally
{
    System.Console.CancelKeyPress -= cancelHandler;
}
