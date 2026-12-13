# Sovereign Trust -> Sovereign Agent Mesh Protocol

Shared explanations formerly under Content/Documentation now live in [BDDB platform documentation](https://github.com/B-D-D-B/BDDB.Documentation/blob/main/Architecture/README.md). See [source references](https://github.com/B-D-D-B/BDDB.Documentation/blob/main/Reference/Source/SovereignTrust.Foundation/README.md) and the [historical documentation catalog](https://github.com/B-D-D-B/BDDB.Documentation/blob/main/Catalogs/SovereignTrust.Foundation.json). The embedded ST-DOC JSON blocks have been removed from source; other source comments remain.
# SovereignTrust.Foundation -> Reference Implementation
Native `Condenser.Signal` also exposes `ConfigureLogging` and `GetLoggingConfiguration`
through the owning Conductor lifecycle hook. Logging policy is session-owned by the
native host; a missing hook returns Critical/no result. Existing Log/Assert semantics
and retained entries stay unchanged. See the [Conductor logging contract and startup
example](../SovereignTrust.Conductor/Documentation/Projects/Native-Runtime.md#session-signal-logging)
for strict schema/defaults, Omit/Redacted privacy limits, host-owned roots and sink health.
The additive [ISignalLogSink contract](Src/CSharp/Foundation/Wrappers/Logging/SignalLogRecord.cs)
accepts sanitized batches through a session-owned worker. PrepareLogging captures
host-owned resources without sending; Version2 selects host-authorized adapter slots
with bounded queues, isolated failures and a shared shutdown deadline.

Sovereign Trust Foundation provides the Sovereign Trust protocol helpers, commands, and signal infrastructure powering all SovereignTrust components, providing the core functionality for the Sovereign Trust reference runtime.

## Native C# development status

The [native Foundation project](Src/CSharp/Foundation/SovereignTrust.Foundation.csproj) targets .NET 10; its reviewed PowerShell wrapper baseline is 7.6.x. Development uses pinned canonical SignalGraph 3.0.0 and an explicit `ST.Foundation.NativeSelection/2` selection packet. This is not a published-package, installed-runtime, cross-platform support, or consumer-cutover announcement. See the [conversion plan](Documentation/Projects/ST-CSharp-Port-Plan.md), [class/API design](Documentation/Projects/ST-CSharp-Class-Design.md), [runbook](Documentation/Projects/ST-CSharp-Port-Runbook.md), and [acceptance record](Documentation/Projects/Working/CSharp-Port-Working.md) for exact scope and evidence.

The native entry points include [Conductor](Src/CSharp/Foundation/Classes/Conduction/Conductor.cs), its [family dispatch](Src/CSharp/Foundation/Classes/Conduction/Conductor.Runtime.cs), [EnvironmentInitializer](Src/CSharp/Foundation/Utilities/Conduction/EnvironmentInitializer.cs), and the [IAdapterInvoker contract](Src/CSharp/Foundation/Wrappers/Adapters/IAdapterInvoker.cs). Source signatures and the bound implementation govern; these links do not supply a complete consumer configuration or provider contract.
Development task hosts must seal [PhaseTask.PrepareFailureContext](Src/CSharp/Foundation/Utilities/Threading/PhaseTask.cs) during parent `Prepare` before dispatch. It snapshots the native holder's TaskId and work index plus the existing filtered optional scope/proofs. The [native worker bridge](Src/PowerShell.CSharp/Utilities/Threading/Invoke-STNativeWorkerBridge.ps1) binds that holder to the worker runtime and actual work/context; [EnvironmentRuntime.WorkerFailureContext](Src/CSharp/Foundation/Utilities/Conduction/EnvironmentInitializer.cs) exposes immutable metadata. Binding rejects a different task, runtime, work or context; competing holders cannot share one runtime. Custom host callbacks must satisfy this preparation/binding ABI. Generic worker commands retain their Runtime/WorkItem/Context arguments and business references; the bridge no longer adds or overwrites `Context.FailureTaskId`.

Direct unbound [PlanCondenser.RunWorker](Src/CSharp/Foundation/Classes/Adapters/Condenser/PlanCondenser.Async.cs) remains callable with explicitly unavailable task diagnostics (`NoNativeTaskBinding`), not a fabricated TaskId. Native holder paths require a binding. The accepted correction and private test binaries establish this scoped contract; they do not establish a machine-default binary switch, consumer release or full provider/adoption acceptance.

Canonical Signal creation uses `Signal.Start(name)` or `Signal.Start(name, reversePointer)` followed by explicit `SetResult`; `HasResult()` distinguishes absence from false/zero, and null clears presence. [SignalGraph's C# contract](../SignalGraph/Src/CSharp/README.md) separates ordinary acyclic Signal JSON from the native graph envelope (`format=SignalGraph`, `version=2`). Graph JSON preserves shared Signal/Graph references and cycles under that explicit schema; version1 is rejected. Ordinary payload CLR types/identity are not promised, and graph serialization is a native extension over incomplete PowerShell graph helpers.

Wave6 is accepted with P10 explicitly deferred: requested Conduit.Process parallel work with zero/multiple items is refused by the existing native guard; a one-item request uses the serial branch when its ResultDetail restrictions permit it. This is no parallel-support or source-parity claim. Broader Wave7 actual external-provider behaviors remain NOT RUN/contract-dependent; controlled fixtures prove dispatch only. Known source-only limits and provider gaps remain explicit in the acceptance record.

Distribution identity/version/layout, named consumer acceptance, supported OS/runtime combinations, and any publication/cutover require their own established contract and review. No CLI or release package is introduced by this documentation.

Trusted native hosts may configure reviewed REST service admission through `EnvironmentInitializer.InitializeExecutionServices(runtime, selectedHostRole, bindings)`. Immutable `ExecutionRestResourceBinding` objects authorize exact endpoint/method/service/classifier combinations at startup; app JSON can select a configured service but cannot install classification or replay authority. Version 1 matches exact escaped path/query and classifies status/headers only. It is not a general provider-account resolver, body-proof protocol, tenant sandbox or external-provider acceptance. GET/HEAD replay and proven-not-accepted POST replay require separate explicit host capability declarations; unknown POST never replays. `TerminalOnly` with `Service` remains rejected, and no-Service behavior remains unchanged. See the source API and reviewed Execution design for startup identity/idempotence, public-path checks and exact private artifact acceptance; no default-runtime cutover follows.

## Ownership and collaboration

BDDB LLC is the current copyright holder for the rights it owns in this project. Silicon Dream Artists SPC collaborates on the project. Licensed under MIT.

```plaintext
███████╗      ████████╗
██╔════╝      ╚══██╔══╝
███████╗         ██║   
╚════██║         ██║   
███████║overeign ██║rust
╚══════╝         ╚═╝   
By
███████╗██████╗  █████╗ 
██╔════╝██╔══██╗██╔══██╗
███████╗██║  ██║███████║
╚════██║██║  ██║██╔══██║
███████║██████╔╝██║  ██║
╚══════╝╚═════╝ ╚═╝  ╚═╝
Silicon Dream   Artists
Shadow PhanTom ☠️🌃👾/🤖 
Neural Alchemist April 2025 🐲☣️⚗️

[ External Input (User, Scheduler, API) ]
               ↓
      +--------------------+
      |  SovereignTrust.Emitter  |
      +--------------------+
               ↓
      +-----------------+
      |  SovereignTrust.Relay  |
      +-----------------+
               ↓
      +-----------------+
      |  SovereignTrust.Router |
      +-----------------+
               ↓
      +----------------------------+
      |  SovereignTrust.Conductor    |
      |  (Manages Conduits)          |
      +----------------------------+
               ↓
      +-----------------+
      |  SovereignTrust.Conduit  |
      |  (Living Memory, Jackets, Wires) |
      +-----------------+
               ↓
+-------------------+            +--------------------+
|  Sovereign Outputs | ← Attachments → | External Systems (Azure, AWS, Web, Blockchain) |
+-------------------+            +--------------------+

```
## 🤝 Community Use Request

If you plan to use, fork, or build upon this repository in your own project, we kindly ask that you register your intent by forking this GitHub repository or opening a public issue noting your use:

🔗 https://github.com/B-D-D-B/SovereignTrust.Foundation

While this is not a legal requirement under the MIT License, it supports traceable development lineage, honors the spirit of sovereign collaboration, and helps maintain the living memory of the network.

You’re also invited to join our Discord server to ask questions, share your work, or connect with the SovereignTrust community:

💬 [Join the SDA Discord](https://discord.gg/WVJaWVX7nH)

Thank you for respecting the system’s recursive origin.


The development PowerShell worker bridge binds the actual CLR parameterless PowerShell.Stop method to an Action and observes it as a Task; it does not run a scriptblock stop delegate on a background thread. A retained StopHandle blocks automatic task finalization and Receive removal. Explicit Stop reuses that operation and clears ownership only after successful observation, actual Stopped state and verified closure; pending, faulted or non-Stopped outcomes remain failed and retained. This containment covers the locally allocated bridge runspaces, without a remote-host or arbitrary scriptblock event-handler affinity guarantee.


> NativeValues retirement candidate (2026-12-04): Foundation current candidate targets native C# only; PowerShell production entry points are retired. Reusable data/path helpers live in SignalGraph 3.0.1-nativevalues.1. Historical wrapper parity, original-source preservation and accepted dependency packets below remain historical evidence, not this candidate's acceptance target. Downstream Conductor/Adapters retain their old coherent packages until the explicit incompatible-candidate adoption handoff in the NativeValues removal plan is completed. No canonical deployment, live integration or downstream adoption is claimed.
