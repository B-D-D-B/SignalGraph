using SovereignTrust.Conductor.Hosting;
using Xunit;

namespace Conductor.Tests;

public class AppLoaderTests
{
    [Theory]
    [InlineData("\"Name\":\"first\",\"IsHostRole\":true,\"Default\":true", "\"Name\":\"first\",\"IsHostRole\":true,\"Default\":\"true\"")]
    [InlineData("\"Name\":\"entry\",\"Default\":true", "\"Name\":\"entry\",\"Default\":\"true\"")]
    public async Task MalformedDefaultCannotBeBypassedByOverrides(string from, string to)
    {
        using var fixture = new Fixture(Fixture.Json.Replace(from, to));
        Assert.Equal("InvalidDefault", (await Assert.ThrowsAsync<HostException>(() => new AppLoader().LoadAsync(
            new(fixture.AppPath, Role: "first", Plan: "entry"), default))).Code);
    }
    [Fact]
    public async Task Defaults_PreserveFullPayloadAndRevisionAfterFileChanges()
    {
        using var fixture = new Fixture();
        var selected = await new AppLoader().LoadAsync(new(fixture.AppPath), default);
        Assert.Equal("agent", selected.AgentName);
        Assert.Equal("first", selected.RoleName);
        Assert.Equal("entry", selected.PlanName);
        Assert.Equal(fixture.DirectoryPath, selected.ContentRoot);
        Assert.Equal(64, selected.Revision.Length);
        Assert.Equal(17, selected.Application.GetProperty("Unknown").GetProperty("Keep").GetInt32());
        Assert.Equal("opaque", selected.Role.GetProperty("Adapters")[0].GetProperty("Keep").GetString());
        Assert.Equal("phase", selected.Plan.GetProperty("Phases")[0].GetProperty("Name").GetString());
        File.WriteAllText(fixture.AppPath, "{}");
        Assert.Equal("entry", selected.Plan.GetProperty("Name").GetString());
        Assert.Equal("entry", selected.Application.GetProperty("Agents")[0].GetProperty("Roles")[0].GetProperty("Plan").GetProperty("Name").GetString());
    }

    [Fact]
    public async Task ExplicitOverridesWin_AndRelativeRootIsAppRelative()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(Path.Combine(fixture.DirectoryPath, "content"));
        var result = await new AppLoader().LoadAsync(new(fixture.AppPath, "agent", "other", "alternate", "content"), default);
        Assert.Equal("other", result.RoleName);
        Assert.Equal("alternate", result.PlanName);
        Assert.Equal(Path.Combine(fixture.DirectoryPath, "content"), result.ContentRoot);
        var again = await new AppLoader().LoadAsync(new(fixture.AppPath), default);
        Assert.Equal(fixture.DirectoryPath, again.ContentRoot); // explicit full pointer is independent of process cwd
    }

    [Theory]
    [InlineData("\"Default\":true,", "", "RoleDefaultNotUnique")]
    [InlineData("\"Default\":true,", "\"Default\":false,", "RoleDefaultNotUnique")]
    [InlineData("\"Name\":\"other\",\"IsHostRole\":true,", "\"Name\":\"other\",\"IsHostRole\":true,\"Default\":true,", "RoleDefaultNotUnique")]
    [InlineData("\"Name\":\"other\"", "\"Name\":\"first\"", "DuplicateRolesName")]
    [InlineData("\"IsHostRole\":true", "\"IsHostRole\":\"true\"", "InvalidIsHostRole")]
    [InlineData("\"SchemaVersion\":2", "\"SchemaVersion\":3", "UnsupportedSchema")]
    [InlineData("\"SchemaVersion\":2", "\"SchemaVersion\":\"2\"", "UnsupportedSchema")]
    public async Task InvalidSelectionFails(string oldValue, string newValue, string code)
    {
        using var fixture = new Fixture(Fixture.Json.Replace(oldValue, newValue, StringComparison.Ordinal));
        var error = await Assert.ThrowsAsync<HostException>(() => new AppLoader().LoadAsync(new(fixture.AppPath), default));
        Assert.Equal(code, error.Code);
    }

    [Fact]
    public async Task PlanHasNoSingletonFallback_AndPhaseNameIsNotPlanOverride()
    {
        using var fixture = new Fixture(Fixture.Json.Replace("\"Name\":\"entry\",\"Default\":true", "\"Name\":\"entry\""));
        var error = await Assert.ThrowsAsync<HostException>(() => new AppLoader().LoadAsync(new(fixture.AppPath), default));
        Assert.Equal("PlanDefaultRequired", error.Code);
        Assert.Equal("entry", (await new AppLoader().LoadAsync(new(fixture.AppPath, Plan: "entry"), default)).PlanName);
        error = await Assert.ThrowsAsync<HostException>(() => new AppLoader().LoadAsync(new(fixture.AppPath, Plan: "phase"), default));
        Assert.Equal("PlanOverrideNotFound", error.Code);
    }

    [Theory]
    [InlineData("missing", null, "RoleOverrideNotUnique")]
    [InlineData(null, "missing", "AgentOverrideNotFound")]
    public async Task InvalidOverridesFail(string? role, string? agent, string code)
    {
        using var fixture = new Fixture();
        Assert.Equal(code, (await Assert.ThrowsAsync<HostException>(() => new AppLoader().LoadAsync(new(fixture.AppPath, Agent: agent, Role: role), default))).Code);
    }

    [Fact]
    public async Task BadJsonPathRootAndPointerFail()
    {
        using var fixture = new Fixture("{");
        var loader = new AppLoader();
        Assert.Equal("InvalidJson", (await Assert.ThrowsAsync<HostException>(() => loader.LoadAsync(new(fixture.AppPath), default))).Code);
        Assert.Equal("AppOrContentUnavailable", (await Assert.ThrowsAsync<HostException>(() => loader.LoadAsync(new(Path.Combine(fixture.DirectoryPath, "absent.json")), default))).Code);
        Assert.Equal("UnsupportedAppPointer", (await Assert.ThrowsAsync<HostException>(() => loader.LoadAsync(new("https://never-request.invalid/app.json"), default))).Code);
        File.WriteAllText(fixture.AppPath, Fixture.Json);
        Assert.Equal("ContentRootUnavailable", (await Assert.ThrowsAsync<HostException>(() => loader.LoadAsync(new(fixture.AppPath, ContentRoot: "absent"), default))).Code);
    }
}
