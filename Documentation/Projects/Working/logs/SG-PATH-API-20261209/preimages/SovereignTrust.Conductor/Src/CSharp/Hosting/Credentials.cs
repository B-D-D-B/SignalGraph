using Azure.Core;
using Azure.Identity;

namespace SovereignTrust.Conductor.Hosting;

public static class HostCredentials
{
    // Construction does not request a token or run either developer tool.
    public static TokenCredential Developer() => new ChainedTokenCredential(
        new AzureCliCredential(), new VisualStudioCredential());

    public static TokenCredential Service(string? clientId = null)
    {
        if (clientId is not null && !Guid.TryParse(clientId, out _))
            throw new HostException("InvalidManagedIdentityClientId", "Managed identity client ID must be a GUID.");
        return clientId is null
            ? new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)
            : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId));
    }
}
