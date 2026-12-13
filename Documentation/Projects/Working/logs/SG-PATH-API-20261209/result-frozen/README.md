# SovereignTrust.SignalGraph

For quoted dotted keys in PowerShell writes, see [quoted write paths](QUOTED_WRITE_PATHS.md), including C# behavior and resolver limitations.

SignalGraph 3.0.0 is a .NET Standard 2.0 library implementing the current PowerShell Signal/SignalEntry conventions without a PowerShell runtime dependency. This major release replaces the old numeric-severity, result-inferred C# facade.

```csharp
using SignalGraph;
var signal = Signal.Start("Import");
signal.SetResult(new[] { "one", "two" });
signal.LogInformation("Imported", new[] { "Content" });
if (signal.Failure()) { /* handle failure */ }
var lookup = SignalPath.Resolve(source: signal, path: "Config.PreventReclone",
    defaultValue: PathDefault.Supplied(false), missingSeverity: null);
var preventReclone = ValueData.Truth(lookup.GetValue(owner: signal));
```

- [Package API and JSON documentation](Src/CSharp/Readme.md)
- [Exact 3.0.0 migration and downstream handoff](MIGRATION_3.0.md)
- [Source-to-C# mapping and regression evidence](CONVERSION_MAPPING.md)
- [Authoritative-conventions plan/review record](POWERSHELL_CONVENTIONS_PLAN.md)
- [Historical compatibility-first conversion plan](CONVERSION_PLAN.md)

```powershell
dotnet build Src/CSharp/SignalGraph.csproj -c Release
dotnet test Tests/SignalGraph.Tests/SignalGraph.Tests.csproj -c Release
dotnet pack Src/CSharp/SignalGraph.csproj -c Release --no-build
pwsh -NoProfile -File Tests/tools/Test-Package.ps1
pwsh -NoProfile -File Tests/tools/Test-NativePowerShell.ps1
```

Graph.Complete remains unchanged. Graph serialization is a documented native version-2 extension; ordinary DTOs use textual severity and current entry fields. Source repairs for paths, filters, transactional rollback, identity and cycles remain in place. No package publication is performed by these validation commands.

Current local candidate: **3.0.1-signalpath.20261209.1** (2026-12-09), with the breaking SignalPath API and no old Paths facade. See [named operations and diagnostic ownership](Src/CSharp/Readme.md#explicit-paths--breaking-candidate-2026-12-09) and [breaking migration](MIGRATION_3.0.md#explicit-paths--breaking-candidate-2026-12-09). Earlier release/adoption statements below and in historical records do not establish this candidate's acceptance.
