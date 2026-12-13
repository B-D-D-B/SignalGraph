extern alias JsonSchemaNative;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using JsonSchema = JsonSchemaNative::Json.Schema.JsonSchema;
using EvaluationOptions = JsonSchemaNative::Json.Schema.EvaluationOptions;
using OutputFormat = JsonSchemaNative::Json.Schema.OutputFormat;
using SignalGraph;
using SovereignTrust.Adapters.Transport;
using SovereignTrust.Foundation.Wrappers.Adapters;
using static SovereignTrust.Adapters.Intelligence.Iv;
namespace SovereignTrust.Adapters.Intelligence;

public sealed class CodexCLIAdapter : IAdapterInvoker
{
    readonly CondenserTransportInvocation condenser; readonly CodexImageDownload download; public object Configuration
    {
        get; set;
    }
    public Signal Signal
    {
        get; set;
    }
    public CodexCLIAdapter(CondenserTransportInvocation condenser = null, CodexImageDownload download = null)
    {
        this.condenser = condenser;
        this.download = download ?? CodexCLIPinnedImageDownload.Get;
    }
    public Signal Construct(object dictionary)
    {
        var s = SignalGraph.Signal.Start("Intelligence_CodexCLI.Construct");
        try
        {
            if (dictionary == null)
            {
                throw new ArgumentException();
            }
            Configuration = dictionary;
            Signal = SignalGraph.Signal.Start("Intelligence_CodexCLI");
            Attach(Signal, dictionary);
            s.SetResult(this);
        }
        catch { s.LogMessage("Critical", "Could not construct CodexCLI adapter."); }
        return s;
    }
    static ProcessStartInfo Start(CodexRuntime r, CodexRequest q, string[] images, string dir)
    {
        var s = new ProcessStartInfo(r.Executable) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false), WorkingDirectory = r.Workspace };
        s.Environment.Clear();
        foreach (var key in new[] { "SystemRoot", "WINDIR", "PATH", "TEMP", "TMP", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "PROGRAMDATA", "COMSPEC", "HOMEDRIVE", "HOMEPATH" })
        {
            if (Environment.GetEnvironmentVariable(key) is string value)
            {
                s.Environment[key] = value;
            }
        }
        s.Environment["CODEX_HOME"] = r.Auth == "Saved" ? r.Home : dir;
        if (r.Auth == "ApiKey")
        {
            s.Environment["CODEX_API_KEY"] = r.ApiKey;
        }
        foreach (var arg in new[] { "-a", "never", "exec", "--ignore-user-config", "--ignore-rules", "--strict-config", "--json", "--ephemeral", "--sandbox", "read-only", "--color", "never", "--skip-git-repo-check", "--cd", r.Workspace, "--output-last-message", System.IO.Path.Combine(dir, "final.txt"), "--model", q.Model, "--config", "model_reasoning_effort=\"" + q.Effort + "\"" })
        {
            s.ArgumentList.Add(arg);
        }
        if (q.SchemaJson != null)
        {
            var file = System.IO.Path.Combine(dir, "schema.json");
            File.WriteAllText(file, q.SchemaJson, new UTF8Encoding(false));
            s.ArgumentList.Add("--output-schema");
            s.ArgumentList.Add(file);
        }
        foreach (var image in images)
        {
            s.ArgumentList.Add("--image");
            s.ArgumentList.Add(image);
        }
        s.ArgumentList.Add("-");
        return s;
    }
    static string[] Lines(string text) => (text ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
    static void Events(string text, int exit)
    {
        if (exit != 0)
        {
            throw new InvalidOperationException("CodexCLI process exited unsuccessfully (exit code " + exit + ").");
        }
        bool completed = false;
        foreach (var line in Lines(text))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            object data;
            try
            {
                data = Parse(line);
            }
            catch { throw new InvalidOperationException("CodexCLI emitted malformed JSONL."); }
            if (G(data, "type") is not string type)
            {
                throw new InvalidOperationException("CodexCLI event has no type.");
            }
            if (type is "turn.failed" or "error")
            {
                throw new InvalidOperationException("CodexCLI reported a terminal failure.");
            }
            if (type == "turn.completed")
            {
                completed = true;
            }
        }
        if (!completed)
        {
            throw new InvalidOperationException("CodexCLI turn did not complete.");
        }
    }
    static void Output(CodexCLIProcessResult run, Signal s, bool failed)
    {
        foreach (var line in Lines(run.Stdout))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            string type = null;
            try
            {
                type = G(Parse(line), "type") as string;
            }
            catch { }
            s.LogMessage(type is "error" or "turn.failed" ? "Critical" : "Information", "CodexCLI stdout: " + line);
        }
        foreach (var line in Lines(run.Stderr))
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                s.LogMessage(failed ? "Critical" : "Information", "CodexCLI stderr: " + line);
            }
        }
    }
    Signal Execute(object cfg)
    {
        var s = SignalGraph.Signal.Start("Invoke-CodexCLIExecution");
        string dir = null, result = null;
        CodexCLIProcessResult run = null;
        Exception failure = null;
        string category = "CodexCLI execution failed.";
        bool configuration = false;
        try
        {
            configuration = true;
            var runtime = CodexRuntime.Resolve(Configuration);
            var request = CodexPrompt.Resolve(cfg, runtime);
            configuration = false;
            dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "codexcli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var images = CodexMedia.Resolve(request.Media, runtime, dir, download);
            if (string.IsNullOrWhiteSpace(request.Text))
            {
                if (images.Length == 0)
                {
                    throw new ArgumentException("CodexCLI prompt is empty.");
                }
                request.Text = "Respond to the attached image(s).";
                if (Encoding.UTF8.GetByteCount(request.Text) + Encoding.UTF8.GetByteCount(request.SchemaJson ?? "") > runtime.Limits["MaxPromptBytes"])
                {
                    throw new ArgumentException("CodexCLI prompt exceeds the configured limit.");
                }
            }
            run = CodexCLIProcessRunner.Run(Start(runtime, request, images, dir), request.Text, runtime.Limits["TimeoutSeconds"], runtime.Limits["MaxEventBytes"], runtime.Limits["MaxStderrBytes"]).GetAwaiter().GetResult();
            Events(run.Stdout, run.ExitCode);
            var final = System.IO.Path.Combine(dir, "final.txt");
            if (!File.Exists(final))
            {
                throw new ArgumentException("CodexCLI final response is absent.");
            }
            var length = new FileInfo(final).Length;
            if (length == 0 || length > runtime.Limits["MaxFinalBytes"])
            {
                throw new ArgumentException("CodexCLI final response size is invalid.");
            }
            var value = File.ReadAllText(final, new UTF8Encoding(false, true));
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("CodexCLI final response is blank.");
            }
            if (request.SchemaJson != null)
            {
                var schema = JsonSchema.FromText(request.SchemaJson);
                if (!schema.Evaluate(JsonNode.Parse(value), new EvaluationOptions { OutputFormat = OutputFormat.Flag }).IsValid)
                {
                    throw new ArgumentException("CodexCLI final response violates OutputSchema.");
                }
            }
            result = Normalized(value);
        }
        catch (Exception error)
        {
            failure = error;
            if (configuration && (error.Message.StartsWith("CodexCLI ", StringComparison.Ordinal) || error.Message.StartsWith("Config.", StringComparison.Ordinal) || error.Message.StartsWith("Prompt.", StringComparison.Ordinal) || error.Message.StartsWith("OutputSchema ", StringComparison.Ordinal) || error.Message.StartsWith("Unsupported ", StringComparison.Ordinal) || error.Message.StartsWith("Invalid CodexCLI ", StringComparison.Ordinal)))
            {
                category = error.Message;
            }
            else if (run != null && run.ExitCode != 0)
            {
                category = "CodexCLI process exited unsuccessfully (exit code " + run.ExitCode + ").";
            }
            else if (new[] { "CodexCLI output limit exceeded.", "CodexCLI reported a terminal failure.", "CodexCLI execution timed out." }.Contains(error.Message, StringComparer.Ordinal))
            {
                category = error.Message;
            }
        }
        finally
        {
            try
            {
                if (dir != null && Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
            catch (Exception error) { if (failure == null) { failure = error; category = "CodexCLI invocation cleanup failed."; } }
        }
        if (run != null)
        {
            Output(run, s, failure != null);
        }
        if (failure != null)
        {
            s.LogMessage("Critical", category);
            return s;
        }
        s.SetResult(result);
        return s;
    }
    public Signal Invoke(string slot, string activity, Signal conduction, object plan, Signal item)
    {
        var s = SignalGraph.Signal.Start("Intelligence_CodexCLI.Invoke:" + slot + "." + activity, item);
        try
        {
            if (activity == "SendMessage")
            {
                foreach (var name in new[] { "ExecutablePath", "Workspace", "Flags", "AuthenticationMode", "ApiKey", "CodexHome", "AllowSavedHomeExtensions", "TimeoutSeconds", "MaxPromptBytes", "MaxEventBytes", "MaxStderrBytes", "MaxFinalBytes", "MaxImages", "MaxImageBytes", "MaxDownloadSeconds", "AllowedImageHosts", "AllowedLocalImageRoots", "Sandbox", "ApprovalPolicy", "Environment" })
                {
                    if (H(plan, name))
                    {
                        throw new ArgumentException("Policy override");
                    }
                }
                var cfg = G(plan, "Config") ?? throw new ArgumentException("SendMessage requires Config.");
                var result = Execute(cfg);
                s.MergeSignal(result);
                if (result.Failure())
                {
                    return s;
                }
                if (!result.HasResult() || result.GetResult() is not string json)
                {
                    throw new ArgumentException("No JSON result");
                }
                Parse(json);
                s.SetResult(json);
                return s;
            }
            if (activity == "HandleMessage")
            {
                return Handle(s, plan, item, conduction, condenser, true);
            }
            throw new ArgumentException("Unsupported activity");
        }
        catch { s.LogMessage("Critical", "CodexCLI " + activity + " failed. Check adapter configuration, input and local execution prerequisites."); }
        return s;
    }
}