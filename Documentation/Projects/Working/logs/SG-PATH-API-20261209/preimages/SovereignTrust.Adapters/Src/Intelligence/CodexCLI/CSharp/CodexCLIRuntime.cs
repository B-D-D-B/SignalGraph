using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using static SovereignTrust.Adapters.Intelligence.Iv;
namespace SovereignTrust.Adapters.Intelligence;

internal sealed class CodexRuntime
{
    internal string Executable, Workspace, Auth, Home, ApiKey, DefaultKey; internal bool Extensions, V2; internal Dictionary<string, object> Profiles = new(StringComparer.Ordinal); internal Dictionary<string, int> Limits = new(StringComparer.Ordinal); internal string[] Hosts, Roots;
    static string DirectoryPath(object x, string name)
    {
        if (x is not string value || !System.IO.Path.IsPathFullyQualified(value) || !Directory.Exists(value))
        {
            throw new ArgumentException("CodexCLI " + name + " must be an existing absolute directory.");
        }
        return System.IO.Path.GetFullPath(value);
    }
    static bool PluginContent(string path)
    {
        foreach (var file in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file is not DirectoryInfo child)
            {
                return true;
            }
            if (PluginContent(child.FullName))
            {
                return true;
            }
        }
        return false;
    }
    static string Help(string exe, params string[] args)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        var result = CodexCLIProcessRunner.Run(start, "", 5, 65536, 65536).GetAwaiter().GetResult();
        if (result.ExitCode != 0)
        {
            throw new ArgumentException("CodexCLI qualification failed.");
        }
        return result.Stdout;
    }
    internal static CodexRuntime Resolve(object jacket)
    {
        if (jacket == null)
        {
            throw new ArgumentException("CodexCLI jacket is required.");
        }
        var settings = G(jacket, "CodexCLI");
        if (!Object(settings))
        {
            throw new ArgumentException("CodexCLI jacket settings are required.");
        }
        if (H(settings, "Environment"))
        {
            throw new ArgumentException("CodexCLI jacket environment overrides are unsupported.");
        }
        if (H(settings, "Model") || H(settings, "AllowedModels"))
        {
            throw new ArgumentException("CodexCLI legacy model settings are unsupported.");
        }
        var runtime = new CodexRuntime();
        var exe = G(settings, "ExecutablePath");
        if (exe is not string path || !System.IO.Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            throw new ArgumentException("CodexCLI executable path is invalid.");
        }
        runtime.Executable = System.IO.Path.GetFullPath(path);
        runtime.Workspace = DirectoryPath(G(settings, "Workspace"), "Workspace");
        for (var cursor = new DirectoryInfo(runtime.Workspace); cursor != null; cursor = cursor.Parent)
        {
            foreach (var relative in new[] { "AGENTS.md", ".codex/config.toml", ".codex/hooks.json" })
            {
                if (File.Exists(System.IO.Path.Combine(cursor.FullName, relative)))
                {
                    throw new ArgumentException("CodexCLI workspace contains disallowed instructions or configuration.");
                }
            }
        }
        runtime.Auth = S(settings, "AuthenticationMode");
        if (runtime.Auth != "Saved" && runtime.Auth != "ApiKey")
        {
            throw new ArgumentException("CodexCLI AuthenticationMode must be Saved or ApiKey.");
        }
        if (H(settings, "AllowSavedHomeExtensions"))
        {
            if (G(settings, "AllowSavedHomeExtensions") is not bool b)
            {
                throw new ArgumentException("CodexCLI AllowSavedHomeExtensions must be a Boolean.");
            }
            runtime.Extensions = b;
        }
        if (runtime.Auth == "Saved")
        {
            runtime.Home = DirectoryPath(G(settings, "CodexHome"), "CodexHome");
            var plugins = System.IO.Path.Combine(runtime.Home, "plugins");
            if (!runtime.Extensions && (File.Exists(System.IO.Path.Combine(runtime.Home, "hooks.json")) || Directory.Exists(plugins) && PluginContent(plugins)))
            {
                throw new ArgumentException("CodexCLI saved home contains disallowed hooks or plugins.");
            }
        }
        else
        {
            if (!Nonempty(G(settings, "ApiKey")))
            {
                throw new ArgumentException("CodexCLI API key is unavailable.");
            }
            runtime.ApiKey = (string)G(settings, "ApiKey");
        }
        var version = G(jacket, "SchemaVersion");
        if (H(jacket, "SchemaVersion") && (!Int(version) || Convert.ToInt64(version) != 2))
        {
            throw new ArgumentException("CodexCLI schema is invalid.");
        }
        runtime.V2 = version != null;
        if (!runtime.V2)
        {
            runtime.DefaultKey = Required(G(jacket, "DefaultModelKey"));
        }
        else if (G(jacket, "DefaultModelKey") != null)
        {
            throw new ArgumentException("CodexCLI profiles are invalid.");
        }
        var rows = G(jacket, "Profiles");
        if (rows is string || rows is not IEnumerable)
        {
            throw new ArgumentException("CodexCLI profiles are invalid.");
        }
        foreach (var row in A(rows))
        {
            if (!Object(row))
            {
                throw new ArgumentException("CodexCLI profiles are invalid.");
            }
            var key = Required(G(row, runtime.V2 ? "Key" : "ModelKey"));
            var model = Required(G(row, "Model"));
            var effort = Required(G(row, "ReasoningEffort"));
            if (!Iv.ReasoningEfforts.Concat(new[] { "ultra" }).Contains(effort, StringComparer.Ordinal))
            {
                throw new ArgumentException("CodexCLI profiles are invalid.");
            }
            if (runtime.V2)
            {
                if (H(row, "ModelKey") || G(row, "IsDefault") is not bool def)
                {
                    throw new ArgumentException("CodexCLI profiles are invalid.");
                }
                if (def)
                {
                    if (runtime.DefaultKey != null)
                    {
                        throw new ArgumentException("CodexCLI profiles are invalid.");
                    }
                    runtime.DefaultKey = key;
                }
            }
            var tokens = G(row, "MaxInputTokens");
            if (tokens != null && (!Int(tokens) || Convert.ToInt64(tokens) <= 0))
            {
                throw new ArgumentException("CodexCLI profiles are invalid.");
            }
            runtime.Profiles.Add(key, D("ModelKey", key, "Model", model, "ReasoningEffort", effort, "MaxInputTokens", tokens));
        }
        if (runtime.Profiles.Count == 0 || runtime.DefaultKey == null || !runtime.Profiles.ContainsKey(runtime.DefaultKey))
        {
            throw new ArgumentException("CodexCLI profiles are invalid.");
        }
        var limits = new[] { ("TimeoutSeconds", 120, 600), ("MaxPromptBytes", 262144, 1048576), ("MaxEventBytes", 1048576, 4194304), ("MaxStderrBytes", 65536, 262144), ("MaxFinalBytes", 1048576, 4194304), ("MaxImages", 4, 8), ("MaxImageBytes", 10485760, 20971520), ("MaxDownloadSeconds", 15, 60) };
        foreach (var entry in limits)
        {
            var value = H(settings, entry.Item1) ? G(settings, entry.Item1) : entry.Item2;
            if (value is not int && value is not long && value is not decimal)
            {
                throw new ArgumentException("Invalid CodexCLI " + entry.Item1 + ".");
            }
            decimal n = Convert.ToDecimal(value);
            if (n < 1 || n > entry.Item3 || decimal.Truncate(n) != n)
            {
                throw new ArgumentException("Invalid CodexCLI " + entry.Item1 + ".");
            }
            runtime.Limits[entry.Item1] = (int)n;
        }
        var hosts = H(settings, "AllowedImageHosts") ? G(settings, "AllowedImageHosts") : Array.Empty<object>();
        runtime.Hosts = A(hosts).Where(x => x != null).Select(x => x is string s ? s : throw new ArgumentException("CodexCLI image host allowlist is invalid.")).ToArray();
        foreach (var host in runtime.Hosts)
        {
            if (host != "*" && !System.Text.RegularExpressions.Regex.IsMatch(host, @"^[a-zA-Z0-9.-]+$"))
            {
                throw new ArgumentException("CodexCLI image host allowlist is invalid.");
            }
        }
        var roots = H(settings, "AllowedLocalImageRoots") ? G(settings, "AllowedLocalImageRoots") : Array.Empty<object>();
        runtime.Roots = A(roots).Where(x => x != null).Select(x => x is string s && s == "*" ? s : DirectoryPath(x, "AllowedLocalImageRoots")).ToArray();
        if (string.IsNullOrWhiteSpace(Help(runtime.Executable, "--version")))
        {
            throw new ArgumentException("CodexCLI executable version is unavailable.");
        }
        var root = Help(runtime.Executable, "--help");
        var exec = Help(runtime.Executable, "exec", "--help");
        if (!root.Contains("-a, --ask-for-approval", StringComparison.OrdinalIgnoreCase) || new[] { "--ignore-user-config", "--ignore-rules", "--strict-config", "--json", "--ephemeral", "--sandbox", "--color", "--skip-git-repo-check", "--cd", "--output-last-message", "--model", "--config", "--output-schema", "--image" }.Any(o => !exec.Contains(o, StringComparison.Ordinal)))
        {
            throw new ArgumentException("CodexCLI executable lacks required options.");
        }
        return runtime;
    }
}