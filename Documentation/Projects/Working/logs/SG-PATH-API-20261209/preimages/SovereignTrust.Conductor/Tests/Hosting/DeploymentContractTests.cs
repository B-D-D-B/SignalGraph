using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Xunit;

namespace Conductor.Tests;

public class DeploymentContractTests
{
    private static string Workflow => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Contract", "deploy.yml")).Replace("\r\n", "\n");
    private const string Repository = "SiliconDreamArtists/SovereignTrust.Conductor";
    private static string Script(string marker) => string.Join('\n', Workflow.Split("# BEGIN " + marker + "\n")[1]
        .Split("# END " + marker)[0].Split('\n').Select(x => x.StartsWith("          ") ? x[10..] : x));

    private static (int Code, string Text, string Output) Run(string script, string source,
        string target = "sda-dev", string repository = Repository, bool fixture = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "conductor-contract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            if (fixture)
            {
                var service = Path.Combine(directory, "artifacts", "package", "service");
                Directory.CreateDirectory(service);
                foreach (var suffix in new[] { "dll", "deps.json", "runtimeconfig.json" })
                    File.WriteAllText(Path.Combine(service, "SovereignTrust.Conductor.Service." + suffix), "fixture only");
                Directory.CreateDirectory(Path.Combine(service, "content"));
                File.WriteAllText(Path.Combine(service, "content", "nested.json"), "{}");
            }
            var path = Path.Combine(directory, "check.ps1");
            var output = Path.Combine(directory, "output.txt");
            File.WriteAllText(path, script);
            var start = new ProcessStartInfo("pwsh")
            {
                WorkingDirectory = directory, RedirectStandardOutput = true,
                RedirectStandardError = true, UseShellExecute = false
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File", path }) start.ArgumentList.Add(argument);
            start.Environment["SOURCE_SHA"] = source;
            start.Environment["TARGET_ENVIRONMENT"] = target;
            start.Environment["GITHUB_REPOSITORY"] = repository;
            start.Environment["GITHUB_OUTPUT"] = output;
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            Assert.True(process.WaitForExit(20_000), "Offline PowerShell check exceeded deadline.");
            var text = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
            if (fixture && process.ExitCode == 0)
            {
                using var zip = ZipFile.OpenRead(Path.Combine(directory, "artifacts", "service.zip"));
                Assert.Contains(zip.Entries, x => x.FullName == "SovereignTrust.Conductor.Service.dll");
                Assert.Contains(zip.Entries, x => x.FullName.Replace('\\', '/') == "content/nested.json");
                Assert.DoesNotContain(zip.Entries, x => x.FullName.StartsWith("service/"));
            }
            return (process.ExitCode, text, File.Exists(output) ? File.ReadAllText(output) : "");
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ManualRunUsesItsImmutableSourceWithEnvironmentChoiceOnly()
    {
        var workflow = Workflow;
        Assert.Matches("(?m)^on:\n  workflow_dispatch:", workflow);
        Assert.DoesNotMatch("(?m)^  (push|pull_request|schedule|workflow_run|repository_dispatch):", workflow);
        var inputs = workflow.Split("    inputs:\n")[1].Split("\npermissions:")[0];
        Assert.Equal(new[] { "environment" }, Regex.Matches(inputs, @"(?m)^      ([a-z_]+):$").Select(x => x.Groups[1].Value));
        Assert.Contains("options: [sda-dev, sda-test, sda-prod]", inputs);
        Assert.Contains("SOURCE_SHA: ${{ github.sha }}", workflow);
        Assert.DoesNotContain("ACCEPTED_SOURCE", workflow);
        Assert.DoesNotContain("release blocked", workflow);
        Assert.DoesNotContain("initial_042725", workflow);
        Assert.DoesNotContain("merge-base", workflow);
        Assert.True(workflow.IndexOf("# BEGIN SOURCE GATE", StringComparison.Ordinal) < workflow.IndexOf("dotnet restore", StringComparison.Ordinal));
        Assert.True(workflow.IndexOf("# BEGIN SOURCE GATE", StringComparison.Ordinal) < workflow.IndexOf("uses: azure/login@", StringComparison.Ordinal));
        Assert.Contains("needs: gate", workflow);
        Assert.Contains("environment: ${{ needs.gate.outputs.environment }}", workflow);
        Assert.Single(Regex.Matches(workflow, "id-token: write"));
        Assert.Single(Regex.Matches(workflow, @"ref: \$\{\{ needs.gate.outputs.source_sha \}\}"));
        Assert.Contains("test \"$(git rev-parse HEAD)\" = \"$SOURCE_SHA\"", workflow);
        Assert.True(workflow.IndexOf("git rev-parse HEAD", StringComparison.Ordinal) < workflow.IndexOf("dotnet restore", StringComparison.Ordinal));
        Assert.Contains("dotnet restore SovereignTrust.Conductor.sln --locked-mode --nologo", workflow);
        Assert.Contains("dotnet build SovereignTrust.Conductor.sln -c Release --no-restore --nologo", workflow);
        Assert.Contains("dotnet test Tests/Conductor.Tests.csproj -c Release --no-build --no-restore --nologo", workflow);
    }

    [Fact]
    public void RunSourceRejectsMalformedShaRepositoryAndTargetBeforeAnyOutput()
    {
        var source = new string('a', 40);
        foreach (var item in new[]
        {
            ("", "sda-dev", Repository),
            ("bad", "sda-dev", Repository),
            (source.ToUpperInvariant(), "sda-dev", Repository),
            (source, "sda-dev", "another/repository"),
            (source, "sda-dev; echo injected", Repository),
            (source, "SDA-DEV", Repository)
        })
        {
            var result = Run(Script("SOURCE GATE"), item.Item1, item.Item2, item.Item3);
            Assert.NotEqual(0, result.Code);
            Assert.Empty(result.Output);
        }
    }

    [Fact]
    public void DistinctRunCommitsEmitTheirExactSourceAndOnlyFixedInfrastructureTargets()
    {
        foreach (var source in new[] { new string('a', 40), new string('b', 40) })
        foreach (var item in new[]
        {
            ("sda-dev", "sda-fusion-dev", "cc1fa56e-a8ce-411f-bb5c-58e96d9ac4f8", "sda-fusion-dev.azurewebsites.net"),
            ("sda-test", "sda-fusion-test", "5c813ecc-3c19-44de-b676-304116fc869d", "sda-fusion-test.azurewebsites.net"),
            ("sda-prod", "sda-fusion-prod", "b7690041-454b-472b-b340-3d8dde115103", "fusionst.sda.studio")
        })
        {
            var result = Run(Script("SOURCE GATE"), source, item.Item1);
            Assert.Equal(0, result.Code);
            Assert.Equal(new[] { $"source_sha={source}", $"environment={item.Item1}", $"app={item.Item2}",
                $"resource_group={item.Item1}", $"subscription={item.Item3}", $"host={item.Item4}" },
                result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
    }

    [Fact]
    public void ZipOperationPackagesPublishContentsWithoutParentFolder()
    {
        var result = Run(Script("FLAT ZIP"), "", fixture: true);
        Assert.True(result.Code == 0, result.Text);
    }

    [Fact]
    public void ExactOidcCliAndReadinessContractCannotSilentlyBecomePublishProfileOrLiveness()
    {
        var workflow = Workflow;
        Assert.Contains("azure/login@a641126d1b8aa4d1fa005f4f92df94a3a4c4c906", workflow);
        Assert.Contains("azure/cli@9eb25b8360668fb0ecbafa808d40e2197b2f5f52", workflow);
        Assert.Contains("azcliversion: 2.93.0", workflow);
        Assert.Contains("auth-type: SERVICE_PRINCIPAL", workflow);
        Assert.DoesNotContain("publish-profile", workflow);
        Assert.DoesNotContain("auth-type: IDENTITY", workflow);
        Assert.DoesNotContain("startup-command:", workflow);
        Assert.DoesNotContain("azure/webapps-deploy", workflow);
        Assert.Contains("test \"$allow\" = false", workflow);
        Assert.True(workflow.IndexOf("test \"$allow\" = false", StringComparison.Ordinal) < workflow.IndexOf("az webapp deploy", StringComparison.Ordinal));
        Assert.Contains("--resource-group \"$RESOURCE_GROUP\" --name \"$APP_NAME\" --src-path artifacts/service.zip --type zip", workflow);
        Assert.Contains("$env:SUBSCRIPTION_ID -cne $env:EXPECTED_SUBSCRIPTION", workflow);
        Assert.Contains("https://$env:READINESS_HOST/health/ready", workflow);
        Assert.Contains("$response.StatusCode -eq 200", workflow);
        Assert.Contains(".status -ceq 'Ready'", workflow);
        Assert.Contains("-MaximumRedirection 0", workflow);
        Assert.DoesNotContain("/health/live", workflow);
    }
}