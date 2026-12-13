# SovereignTrust.Conductor

Native .NET 10 console and service hosts. Shared loading, CLI flow, HTTP ingress,
JWT validation, cancellation and disposal plumbing are implemented and tested with
controlled sessions. **Real ST execution is unavailable:** no accepted standalone
Foundation/SignalGraph/native bootstrap and adapter handoff exists. The full host
implementation remains incomplete.

Production composition explicitly refuses execution. Production application
authorization also fails closed; authenticated API callers cannot load arbitrary
files. Readiness remains false. There is no fake ST executor, JSON plan
interpreter or PowerShell fallback. The separate [PowerShell source](Src/PowerShell)
is preserved.

## Build and verification

Install .NET SDK 10.0.404 (pinned by [global.json](global.json)), then from the repository root:

```powershell
dotnet restore SovereignTrust.Conductor.sln --locked-mode --nologo
dotnet build SovereignTrust.Conductor.sln --configuration Release --no-restore --nologo
dotnet test Tests/Conductor.Tests.csproj --configuration Release --no-build --no-restore --nologo
```

[Tests](Tests/Conductor.Tests.csproj) exercise loader/CLI behavior and ASP.NET Core
TestServer in process, with controlled runtime/access substitutions and real JWT
validation against local test keys. They establish host behavior only, not ST,
provider compatibility, credential acquisition, Linux hosting or deployment.
No TCP listener, external identity endpoint or live workflow is used by tests.
All four projects have transitive `packages.lock.json` files. Locked restore rejects
dependency drift; [NuGet.Config](NuGet.Config) uses nuget.org for packages and audits.
[Directory.Build.props](Directory.Build.props) audits direct/transitive dependencies
at every severity and treats vulnerability or audit-source warnings NU1900–NU1905
as errors. This fixes the dependency graph, not byte-identical build artifacts.

For an intentional dependency change, edit the project reference, run
`dotnet restore SovereignTrust.Conductor.sln --force-evaluate --nologo`, and review
all affected lock diffs before running the checks above. Do not refresh locks in CI.

The [CI workflow](.github/workflows/ci.yml) runs those commands on windows-2025
and ubuntu-24.04 with immutable action pins and read-only repository permissions.
[The first published host run](https://github.com/SiliconDreamArtists/SovereignTrust.Conductor/actions/runs/44952900764)
passed both operating systems for commit `bdfad5360b7d3b75dbeaa1a6013b0b0718e6ee21`:
locked restore, Release build with no warnings/errors and 59/59 controlled tests
on each OS. Local Windows checks also pass; local Linux execution is unperformed.
These checks cover controlled hosts, not native ST/provider or deployment acceptance.

## Console

```text
conductor <app.json> [--agent NAME] [--role NAME] [--plan NAME] [--content-root PATH]
conductor --help
```

No installed `conductor` alias is supplied. From this checkout after building:

```powershell
dotnet run --project Src/CSharp/Console/SovereignTrust.Conductor.Console.csproj -c Release --no-build -- --help
dotnet run --project Src/CSharp/Console/SovereignTrust.Conductor.Console.csproj -c Release --no-build -- <path-to-your-app.json>
```

Replace the angle-bracket placeholder with a local app path; the second command
validates selection and currently refuses native execution.

Pointers currently support filesystem paths only. SchemaVersion 2 JSON is retained
in full. Select an IsHostRole:true role across Agents, optionally narrowed by
agent name, then the existing singleton Role.Plan by Name. Without an override,
the role and plan each require Default:true; missing Default is false, even for
a singleton. Missing/ambiguous defaults, duplicate names, malformed booleans and
invalid overrides fail. Overrides match names exactly and take precedence over
valid default flags.

The content root defaults to the app file's directory; an explicit relative root
is relative to that directory. EnvironmentConfig, adapter routes/tokens and
Plan.Phases remain opaque. Entry-phase mapping awaits the native handoff. Loaded
JSON and its SHA256 revision stay fixed for each operation.

Help and argument/configuration validation work locally. A valid selected app
currently fails with NativeRuntimeUnavailable. Ctrl+C requests cooperative
cancellation and owned sessions are disposed; this does not prove a provider
stopped. Diagnostics use stderr. Provisional exits: 0 for help/completed
controlled execution, 2 for usage/configuration errors, 1 for unavailable/failed/
cancelled execution or cleanup failure. Final result/exit contracts remain deferred.

## Service

The [service entry point](Src/CSharp/Service/Program.cs) uses ASP.NET Core's normal
long-running lifecycle. Configuration uses standard .NET keys; environment
variables replace colons with double underscores.

| Configuration key | Meaning |
| --- | --- |
| Conductor:AppPath | Configured endpoint's filesystem app pointer; relative paths use the ASP.NET content root. |
| Conductor:Agent / Role / ContentRoot | Optional configured-app selection/root overrides. |
| Conductor:Authentication:Authority | HTTPS JWT authority without user info, query or fragment. |
| Conductor:Authentication:Audience | Required intended API audience. |
| Conductor:ManagedIdentityClientId | Optional GUID for user-assigned managed identity; absent means system assigned. |

| Route | Request / behavior |
| --- | --- |
| POST /api/run/configured | JSON object with optional plan; uses configured app/role. |
| POST /api/run/app | JSON object with appPath and optional agent, role, plan, contentRoot. |
| GET /health/live | Process liveness; no credentials/application payload. |
| GET /health/ready | 503 until auth, application access, configuration and native composition are available; also unready on stopping. |

Both operation routes require JWT bearer authentication with signature, issuer,
audience and expiration validation. Missing/invalid authentication configuration
fails closed. There is no development bypass or production test key.
Microsoft Entra ID is selected for incoming API authentication, with managed identity
for workload/service callers obtaining Entra tokens. Tenant, API audience, token
version/issuer configuration and principal grants remain open; additional
interactive-user support is undecided. Real Entra/managed-identity integration is
unproven. Authentication and application-access choices are tracked in the
[API access decisions](Documentation/Projects/API-Access-Decisions.md).
Authentication is separate from deferred application authorization: production
returns 403 before loading caller-selected content. No access allowlist or
unrestricted filesystem execution policy has been selected. Native composition
also remains unavailable regardless of credentials.

Request flow is synchronous, with strict JSON member binding and sanitized host
errors. Provisional statuses: 400 malformed request/selection; 401 authentication
failure; 403 unavailable application access; 503 unready/unavailable host; 500
execution/cleanup failure; 408 observed cooperative cancellation. Controlled
exported results preserve HasResult independently from false, zero, empty or null.
There is no final public result schema, asynchronous operation registry, queue,
result store or restart resume. Resubmission is explicit.

Request abort and application stopping are forwarded to the owned operation.
No drain deadline, provider-stop guarantee, concurrency/admission policy or durable
interruption record is asserted. Startup composition validation does not select or
execute a request entry; requests still need Plan.Default:true or a matching
explicit plan override. Test readiness uses controlled composition, not ST bootstrap.

Local credential construction uses an Azure CLI/Visual Studio developer chain;
service construction uses managed identity without developer fallback. Tests
request no tokens. Actual adapter consumption, tenant/resource permissions and
token acquisition need the native handoff and separately authorized provider evidence.

## Local packages and API contract

[Package instructions](Documentation/Projects/Packaging.md) describe framework-dependent
console/service publish outputs and runtime/configuration requirements. The
[current HTTP API](Documentation/Projects/HTTP-API.md),
[OpenAPI description](Documentation/Projects/conductor.openapi.json) and
[provider-free selection fixtures](Tests/Fixtures/README.md) document current
provisional contracts. These fixtures establish host selection, not native execution.

## Remaining integration

Filesystem-only pointers, configurable standards-based JWT, singleton Plan
mapping, routes/statuses and credential-chain details are provisional reversible
implementation choices, not newly settled user requirements. HTTPS pointers,
Entra trust configuration, plan/phase mapping, application trust, concurrency/
admission, results/exits and shutdown contracts remain open where recorded in the
[requirements](Documentation/Projects/Host-Requirements.md).

The [implementation record](Documentation/Projects/Working/HOST-IMPLEMENT-20261121-Working.md)
contains later execution authorization, readiness and actual evidence; earlier
requirements preparation scope is historical. Accepted dependency closure, native
callbacks/bootstrap/adapters, actual selected-app execution, real identity/provider
behavior, compatibility and deployment remain unperformed. Local framework-dependent
publish and packaged-console checks are verified separately; no service was started.
Azure App Service through GitHub Actions is the selected deployment target: Linux
.NET 10, Dev/Test F1 on default HTTPS hosts and Prod B3 at fusionst.sda.studio
(DNS/TLS accepted per Infrastructure). The [manual deployment workflow](.github/workflows/deploy.yml)
runs manually from main with only an environment choice and deploys that run's exact
commit. Current production readiness returns 503, so its postdeployment HTTP 200/Ready
check will fail until runtime prerequisites are implemented.
Exact targets, OIDC, packaging and remaining prerequisites are in the
[deployment contract](Documentation/Projects/Deployment-Contract.md).
Foundation/adapter implementation stays in owner repositories; none is copied or
built from private/dirty source here.


> NativeValues downstream adoption (2026-12-04): current native source uses SignalGraph Paths/ValueData with a coherent four-DLL NativeValuesDependencyRoot. The existing Harness developer lifecycle creates and selects immutable local source packages; these are not canonical shipping releases. PowerShell runtime compatibility is retired in the new Foundation closure. Historical packages/acceptance records remain unchanged; production selection and remote publication are separate.
