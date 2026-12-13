using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace SovereignTrust.Adapters.Intelligence;

public sealed class CodexCLIProcessResult
{
    public string Stdout; public string Stderr; public int ExitCode;
}
public static class CodexCLIProcessRunner
{
    static async Task<string> Drain(StreamReader reader, int maxBytes, CancellationToken token)
    {
        var buffer = new char[4096];
        var output = new StringBuilder();
        int byteCount = 0;
        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(), token);
            if (count == 0)
            {
                break;
            }
            output.Append(buffer, 0, count);
            byteCount += Encoding.UTF8.GetByteCount(buffer, 0, count);
            if (byteCount > maxBytes)
            {
                throw new InvalidOperationException("CodexCLI output limit exceeded.");
            }
        }
        return output.ToString();
    }
    public static async Task<CodexCLIProcessResult> Run(ProcessStartInfo start, string prompt, int seconds, int maxOut, int maxErr)
    {
        using var process = new Process { StartInfo = start };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        if (!process.Start())
        {
            throw new InvalidOperationException("CodexCLI process failed to start.");
        }
        try
        {
            var stdout = Drain(process.StandardOutput, maxOut, deadline.Token);
            var stderr = Drain(process.StandardError, maxErr, deadline.Token);
            _ = stdout.ContinueWith(t => { if (t.IsFaulted && !process.HasExited) { try { process.Kill(true); } catch { } } });
            _ = stderr.ContinueWith(t => { if (t.IsFaulted && !process.HasExited) { try { process.Kill(true); } catch { } } });
            var write = Task.Run(async () => { await process.StandardInput.WriteAsync(prompt.AsMemory(), deadline.Token); process.StandardInput.Close(); }, deadline.Token);
            var exit = process.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(stdout, stderr, write, exit).WaitAsync(deadline.Token);
            return new CodexCLIProcessResult { Stdout = stdout.Result, Stderr = stderr.Result, ExitCode = process.ExitCode };
        }
        catch (OperationCanceledException) { throw new TimeoutException("CodexCLI execution timed out."); }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(true);
                }
                catch { }
                try
                {
                    await process.WaitForExitAsync();
                }
                catch { }
            }
        }
    }
}