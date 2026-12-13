using System.Security.Cryptography;
using System.Text.Json;

namespace SovereignTrust.Conductor.Hosting;

public sealed record AppRequest(string AppPath, string? Agent = null, string? Role = null,
    string? Plan = null, string? ContentRoot = null);

public sealed record AppSelection(string AppPath, string Revision, string ContentRoot,
    string AgentName, string RoleName, string PlanName, JsonElement Application,
    JsonElement Agent, JsonElement Role, JsonElement Plan);

public sealed class HostException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public interface IAppLoader
{
    Task<AppSelection> LoadAsync(AppRequest request, CancellationToken cancellationToken);
    Task<AppSelection> LoadForCompositionAsync(AppRequest request, CancellationToken cancellationToken);
}

/// <summary>Host selection only: preserves configuration and never interprets plan steps.</summary>
public sealed class AppLoader : IAppLoader
{
    public Task<AppSelection> LoadAsync(AppRequest request, CancellationToken cancellationToken)
        => LoadCoreAsync(request, true, cancellationToken);

    // Startup can validate composition without selecting or executing a request's entry plan.
    public Task<AppSelection> LoadForCompositionAsync(AppRequest request, CancellationToken cancellationToken)
        => LoadCoreAsync(request, false, cancellationToken);

    private static async Task<AppSelection> LoadCoreAsync(AppRequest request, bool requireEntryPlan,
        CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.AppPath))
                throw Error("AppPathRequired");
            // File paths only; URI schemes must never trigger an outbound fetch.
            if (request.AppPath.Contains("://", StringComparison.Ordinal))
                throw Error("UnsupportedAppPointer");
            var appPath = Path.GetFullPath(request.AppPath);
            var appBytes = await File.ReadAllBytesAsync(appPath, cancellationToken);
            using var document = JsonDocument.Parse(appBytes);
            var application = document.RootElement;
            if (application.ValueKind != JsonValueKind.Object || !application.TryGetProperty("SchemaVersion", out var schemaVersion)
                || schemaVersion.ValueKind != JsonValueKind.Number || !schemaVersion.TryGetInt32(out var schemaVersionNumber) || schemaVersionNumber != 2)
                throw Error("UnsupportedSchema");
            var agents = NamedArray(application, "Agents");
            if (request.Agent is not null)
                agents = [Select(agents, request.Agent, "Agent")];
            var hostRoleCandidates = new List<(JsonElement Agent, JsonElement Role)>();
            foreach (var agent in agents)
                foreach (var role in NamedArray(agent, "Roles"))
                {
                    _ = Boolean(role, "Default");
                    if (Boolean(role, "IsHostRole"))
                        hostRoleCandidates.Add((agent, role));
                }
            var matchingRoles = hostRoleCandidates.Where(x => request.Role is not null
                ? Name(x.Role) == request.Role : Boolean(x.Role, "Default")).ToArray();
            if (matchingRoles.Length != 1)
                throw Error(request.Role is null ? "RoleDefaultNotUnique" : "RoleOverrideNotUnique");
            var selectedRole = matchingRoles[0];
            if (!selectedRole.Role.TryGetProperty("Plan", out var plan) || plan.ValueKind != JsonValueKind.Object)
                throw Error("PlanRequired");
            var planName = Name(plan);
            var planDefault = Boolean(plan, "Default");
            if (request.Plan is not null ? request.Plan != planName : requireEntryPlan && !planDefault)
                throw Error(request.Plan is null ? "PlanDefaultRequired" : "PlanOverrideNotFound");
            var appDirectory = Path.GetDirectoryName(appPath)!;
            var contentRoot = request.ContentRoot is null ? appDirectory : Path.GetFullPath(request.ContentRoot, appDirectory);
            if (!Directory.Exists(contentRoot))
                throw Error("ContentRootUnavailable");
            // Force enumeration now so an inaccessible root is rejected before composition.
            using (var entries = Directory.EnumerateFileSystemEntries(contentRoot).GetEnumerator()) entries.MoveNext();
            return new(appPath, Convert.ToHexString(SHA256.HashData(appBytes)), contentRoot,
                Name(selectedRole.Agent), Name(selectedRole.Role), planName, application.Clone(),
                selectedRole.Agent.Clone(), selectedRole.Role.Clone(), plan.Clone());
        }
        catch (JsonException)
        {
            throw Error("InvalidJson");
        }
        catch (IOException)
        {
            throw Error("AppOrContentUnavailable");
        }
        catch (UnauthorizedAccessException)
        {
            throw Error("AppOrContentUnavailable");
        }
        catch (ArgumentException)
        {
            throw Error("InvalidPath");
        }
        catch (NotSupportedException)
        {
            throw Error("InvalidPath");
        }
    }

    private static List<JsonElement> NamedArray(JsonElement parent, string property)
    {
        if (!parent.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
            throw Error(property + "Required");
        var values = value.EnumerateArray().ToList();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in values)
            if (!names.Add(Name(item)))
                throw Error("Duplicate" + property + "Name");
        return values;
    }

    private static JsonElement Select(List<JsonElement> values, string name, string kind)
    {
        var matches = values.Where(x => Name(x) == name).ToArray();
        return matches.Length == 1 ? matches[0] : throw Error(kind + "OverrideNotFound");
    }

    private static string Name(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("Name", out var name)
            || name.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(name.GetString()))
            throw Error("NameRequired");
        return name.GetString()!;
    }

    private static bool Boolean(JsonElement value, string property)
    {
        if (!value.TryGetProperty(property, out var flag))
            return false;
        return flag.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Error("Invalid" + property)
        };
    }

    private static HostException Error(string code) => new(code, "Application selection failed: " + code + ".");
}
