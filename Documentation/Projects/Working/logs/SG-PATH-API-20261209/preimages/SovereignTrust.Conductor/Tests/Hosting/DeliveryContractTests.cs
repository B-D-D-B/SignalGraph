using System.Security.Cryptography;
using System.Text.Json;
using SovereignTrust.Conductor.Hosting;
using SovereignTrust.Conductor.ServiceHost;
using Xunit;

namespace Conductor.Tests;

public class DeliveryContractTests
{
    internal static string Input(string directory, string name) => Path.Combine(AppContext.BaseDirectory, directory, name);

    [Fact]
    public async Task VersionedSelectionCasesMatchActualLoaderWithoutNativeExecution()
    {
        var path = Input("Fixtures", "provider-free.app.json");
        var bytes = await File.ReadAllBytesAsync(path);
        using var cases = JsonDocument.Parse(await File.ReadAllTextAsync(Input("Fixtures", "selection-expectations.json")));
        Assert.Equal(5, cases.RootElement.GetArrayLength());
        foreach (var item in cases.RootElement.EnumerateArray())
        {
            string? Read(string name) => item.GetProperty(name).GetString();
            var request = new AppRequest(path, Read("agent"), Read("role"), Read("plan"), ".");
            if (Read("errorCode") is { } error)
            {
                Assert.Equal(error, (await Assert.ThrowsAsync<HostException>(() => new AppLoader().LoadAsync(request, default))).Code);
                continue;
            }
            var selected = await new AppLoader().LoadAsync(request, default);
            Assert.Equal(Read("expectedAgent"), selected.AgentName);
            Assert.Equal(Read("expectedRole"), selected.RoleName);
            Assert.Equal(Read("expectedPlan"), selected.PlanName);
            Assert.Equal(Path.GetDirectoryName(path), selected.ContentRoot);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), selected.Revision);
            Assert.Contains("Host selection only", selected.Application.GetProperty("FixturePurpose").GetString());
            Assert.Equal(0, selected.Plan.GetProperty("Phases").GetArrayLength());
        }
        // Composition is distinct from request entry selection: no plan default is needed here.
        var composed = await new AppLoader().LoadForCompositionAsync(new(path, Role: "explicit-host"), default);
        Assert.Equal("explicit-only", composed.PlanName);
    }

    [Fact]
    public void OpenApiNamesAuthAndRequestMembersMatchRealContractsAndExamples()
    {
        using var api = JsonDocument.Parse(File.ReadAllText(Input("Contract", "conductor.openapi.json")));
        Assert.Equal("3.1.0", api.RootElement.GetProperty("openapi").GetString());
        var paths = api.RootElement.GetProperty("paths");
        Assert.Equal(new[] { "/api/run/app", "/api/run/configured", "/health/live", "/health/ready" },
            paths.EnumerateObject().Select(x => x.Name).Order().ToArray());
        foreach (var mode in new[] { "configured", "app" })
        {
            var post = paths.GetProperty("/api/run/" + mode).GetProperty("post");
            Assert.Equal(0, post.GetProperty("security")[0].GetProperty("bearerAuth").GetArrayLength());
            Assert.True(post.GetProperty("requestBody").GetProperty("required").GetBoolean());
            Assert.Equal(new[] { "200", "400", "401", "403", "408", "415", "500", "503" },
                post.GetProperty("responses").EnumerateObject().Select(x => x.Name).Order().ToArray());
        }
        foreach (var health in new[] { "live", "ready" })
            Assert.Equal(0, paths.GetProperty("/health/" + health).GetProperty("get").GetProperty("security").GetArrayLength());
        var schemas = api.RootElement.GetProperty("components").GetProperty("schemas");
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
        foreach (var pair in new[] { (typeof(ConfiguredRunRequest), "configured-run.json"), (typeof(CallerRunRequest), "caller-run.json") })
        {
            var schema = schemas.GetProperty(pair.Item1.Name);
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(pair.Item1.GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).Order(),
                schema.GetProperty("properties").EnumerateObject().Select(x => x.Name).Order());
            Assert.NotNull(JsonSerializer.Deserialize(File.ReadAllText(Input("Contract", pair.Item2)), pair.Item1, options));
        }
        var caller = JsonSerializer.Deserialize<CallerRunRequest>(File.ReadAllText(Input("Contract", "caller-run.json")), options)!;
        Assert.Equal("Tests/Fixtures/provider-free.app.json", caller.AppPath);
        Assert.Equal("fixture-host", caller.Role);
        Assert.Equal("selection-only", caller.Plan);
    }

    internal static void AssertDocumentedShape(JsonElement body, string schemaName)
    {
        using var api = JsonDocument.Parse(File.ReadAllText(Input("Contract", "conductor.openapi.json")));
        var schema = api.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(schemaName);
        Assert.Equal(schema.GetProperty("properties").EnumerateObject().Select(x => x.Name).Order(),
            body.EnumerateObject().Select(x => x.Name).Order());
        foreach (var required in schema.GetProperty("required").EnumerateArray())
            Assert.True(body.TryGetProperty(required.GetString()!, out _));
    }
}
