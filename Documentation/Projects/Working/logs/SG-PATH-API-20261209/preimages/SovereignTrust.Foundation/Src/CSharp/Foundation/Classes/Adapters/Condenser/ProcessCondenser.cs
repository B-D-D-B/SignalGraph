using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SignalGraph;
using SovereignTrust.Foundation.Classes.Conduction;
using SovereignTrust.Foundation.Wrappers.Adapters;
using ValueData = SignalGraph.ValueData;

namespace SovereignTrust.Foundation.Classes.Adapters.Condenser;

public sealed class ProcessCondenser : IAdapterInvoker
{
    public Conductor Conductor { get; }
    public Signal Signal { get; } = SignalGraph.Signal.Start("ProcessCondenser.Control");
    public int? LastStartedProcessId { get; private set; }
    public DateTime? LastStartedProcessUtc { get; private set; }
    public ProcessCondenser(Conductor conductor = null)
    {
        Conductor = conductor;
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var operationSignal = SignalGraph.Signal.Start("ProcessCondenser.Invoke", item);
        if (activity != "Run")
        {
            operationSignal.LogMessage("Critical", "Unsupported ProcessCondenser activity.");
            return operationSignal;
        }
        try
        {
            operationSignal.SetResult(Run(plan));
        }
        catch (Exception error)
        {
            operationSignal.LogMessage("Critical", error.Message.StartsWith("Process cleanup uncertain", StringComparison.Ordinal) ? error.Message : "Process invocation failed: " + error.Message, null, error);
        }
        return operationSignal;
    }
    static object Required(object value, string key)
        => Paths.TryMember(value, key, out var found) ? found : throw new ArgumentException("Missing " + key + ".");
    static int Bound(object value, int maximum, string name)
    {
        if (value is not int && value is not long)
        {
            throw new ArgumentException(name + " is outside the permitted range.");
        }
        long number = Convert.ToInt64(value);
        if (number < 1 || number > maximum)
        {
            throw new ArgumentException(name + " is outside the permitted range.");
        }
        return (int)number;
    }
    public object Run(object plan)
    {
        LastStartedProcessId = null;
        LastStartedProcessUtc = null;
        var config = Required(plan, "Config");
        var executableValue = Required(config, "Executable");
        var argumentValue = Required(config, "Arguments");
        int timeoutMilliseconds = Bound(Required(config, "TimeoutMilliseconds"), 30000, "TimeoutMilliseconds");
        int maximumOutputBytes = Bound(Required(config, "MaximumOutputBytes"), 16777216, "MaximumOutputBytes");
        int maximumErrorBytes = Bound(Required(config, "MaximumErrorBytes"), 65536, "MaximumErrorBytes");
        if (executableValue is not string executable || string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) || !File.Exists(executable))
        {
            throw new ArgumentException("Executable must be an existing absolute application path.");
        }
        if (argumentValue is not Array arguments || arguments.Length > 256)
        {
            throw new ArgumentException("Arguments must be an array of at most 256 strings.");
        }
        foreach (var argument in arguments)
        {
            if (argument is not string text || text.Length > 8192)
            {
                throw new ArgumentException("Argument must be a string of at most 8192 characters.");
            }
        }
        object input = Paths.TryMember(config, "InputBytes", out var supplied) ? supplied : null;
        if (input != null && (input is not byte[] || ((byte[])input).Length > 8388608))
        {
            throw new ArgumentException("InputBytes must be a byte array of at most 8388608 bytes (received " + input.GetType().FullName + ").");
        }
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = input != null,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add((string)argument);
        }
        using var process = new Process { StartInfo = startInfo };
        using var output = new MemoryStream();
        using var errors = new MemoryStream();
        var elapsedTimer = Stopwatch.StartNew();
        bool started = false;
        Task inputWrite = null;
        Task<int> outputRead = null, errorRead = null;
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("Process did not start.");
            }
            started = true;
            LastStartedProcessId = process.Id;
            LastStartedProcessUtc = process.StartTime.ToUniversalTime();
            if (input is byte[] bytes)
            {
                inputWrite = process.StandardInput.BaseStream.WriteAsync(bytes, 0, bytes.Length);
            }
            var outputBuffer = new byte[8192];
            var errorBuffer = new byte[4096];
            outputRead = process.StandardOutput.BaseStream.ReadAsync(outputBuffer, 0, outputBuffer.Length);
            errorRead = process.StandardError.BaseStream.ReadAsync(errorBuffer, 0, errorBuffer.Length);
            var deadline = Task.Delay(timeoutMilliseconds);
            while (inputWrite != null || outputRead != null || errorRead != null)
            {
                if (elapsedTimer.ElapsedMilliseconds >= timeoutMilliseconds)
                {
                    throw new TimeoutException("Process timed out.");
                }
                var pending = new Task[] { inputWrite, outputRead, errorRead, deadline }.Where(task => task != null);
                var completedTask = Task.WhenAny(pending).GetAwaiter().GetResult();
                if (ReferenceEquals(completedTask, deadline))
                {
                    throw new TimeoutException("Process timed out.");
                }
                if (ReferenceEquals(completedTask, inputWrite))
                {
                    inputWrite.GetAwaiter().GetResult();
                    process.StandardInput.Close();
                    inputWrite = null;
                }
                else if (ReferenceEquals(completedTask, outputRead))
                {
                    int count = outputRead.GetAwaiter().GetResult();
                    if (count == 0)
                    {
                        outputRead = null;
                    }
                    else
                    {
                        if (output.Length + count > maximumOutputBytes)
                        {
                            throw new IOException("Process output exceeded the bound.");
                        }
                        output.Write(outputBuffer, 0, count);
                        outputRead = process.StandardOutput.BaseStream.ReadAsync(outputBuffer, 0, outputBuffer.Length);
                    }
                }
                else
                {
                    int count = errorRead.GetAwaiter().GetResult();
                    if (count == 0)
                    {
                        errorRead = null;
                    }
                    else
                    {
                        if (errors.Length + count > maximumErrorBytes)
                        {
                            throw new IOException("Process diagnostics exceeded the bound.");
                        }
                        errors.Write(errorBuffer, 0, count);
                        errorRead = process.StandardError.BaseStream.ReadAsync(errorBuffer, 0, errorBuffer.Length);
                    }
                }
            }
            int remaining = timeoutMilliseconds - (int)elapsedTimer.ElapsedMilliseconds;
            if (remaining <= 0 || !process.WaitForExit(remaining))
            {
                throw new TimeoutException("Process timed out.");
            }
            return ValueData.Dictionary("ExitCode", process.ExitCode, "StandardOutputBytes", output.ToArray(), "StandardErrorBytes", errors.ToArray());
        }
        catch (Exception original)
        {
            if (started)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }
                    if (!process.WaitForExit(2000))
                    {
                        throw new IOException("child did not exit within 2000 ms");
                    }
                    var active = new Task[] { inputWrite, outputRead, errorRead }.Where(task => task != null).ToArray();
                    if (active.Length > 0)
                    {
                        var completion = Task.WhenAll(active);
                        try
                        {
                            completion.Wait(2000);
                        }
                        catch (AggregateException)
                        {
                        }
                        if (!completion.IsCompleted)
                        {
                            throw new IOException("IO did not complete within 2000 ms");
                        }
                    }
                }
                catch (Exception cleanup)
                {
                    throw new IOException("Process cleanup uncertain after " + original.Message + ": " + cleanup.Message, original);
                }
            }
            throw;
        }
        finally
        {
            elapsedTimer.Stop();
        }
    }
}
