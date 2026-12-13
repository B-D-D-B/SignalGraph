# SovereignTrust.SignalGraph

## Canonical Signal returns — 2026-12-12

Current local candidate: **SovereignTrust.SignalGraph 3.0.1-signalreturn.20261212.2**, from `artifacts/SG-SIGNALRETURN-20261212/producer-r2/final-packages`; exact immutable package/DLL/PDB identities and review state are in the owner Working handoff. This breaking API requires rebuilding every consumer even though AssemblyVersion remains 3.0.0.0. Older dated candidate/API examples below are historical and superseded by this section; accepted archive bytes remain unchanged. No publication or downstream acceptance is implied.

All five `SignalPath.Resolve/Set/Remove/Append/Move` methods return canonical `Signal` directly. Resolve.Result is the raw value; successful mutation Result retains source identity. Merge the returned Signal into the enclosing operation, check failure before dependent reads/writes/dispatch, then consume Result. Original entry/origin/exception/context references merge once without a second logger event; equal-text distinct entries remain distinct. Parent merge does not inherit child Result or PathOutcome. Only the actual execution edge applies terminal Critical policy.

```csharp
var owner = Signal.Start("ReadConfig");
var read = SignalPath.Resolve(source: config, path: "Enabled",
    defaultValue: false, missingSeverity: SignalLevel.Information);
owner.MergeSignal(read);
if (read.Failure()) return owner;
var enabled = ValueData.Truth(read.Result);
var write = SignalPath.Set(source: config, path: "Selected", value: enabled);
owner.MergeSignal(write);
if (write.Failure()) return owner;
owner.Result = enabled;
return owner;
```

`Resolve(object source, string path, object defaultValue = null, SignalLevel missingSeverity = SignalLevel.Unspecified, string[] signalTags = null)` treats omitted OR explicit-null default as no default. Absence is Missing/null; nonnull false/0/empty string/empty collection is Defaulted with the exact raw default. Present-null is Found-null and stops alternatives even when a default exists. Remove PathDefault.Supplied(x) in favor of named defaultValue:x; runtime x==null deliberately changes Defaulted-null to Missing. PathDefault, PathResolution/PathMutation wrappers, throwing accessors and PathOperationException transport are removed.

Concrete get-only `[JsonIgnore] Signal.PathOutcome` holds immutable `PathOutcomeData`: nullable ResolutionStatus or MutationStatus (exactly one), nullable Changed (mutation only), and ordered immutable MissingFilterArrays. Use typed status for presence, never HasResult/truthiness. Actual visited r5 facts, quoted numeric-bracket literals, rollback and source identity remain unchanged; residual writes on failed setters remain Changed=true. No ISignal or persistence expansion: DTO/graph/snapshot projections omit PathOutcome and reconstruct null attachment.

SignalLevel is exactly Unspecified=0, Information=1, Warning=2, Critical=3. All four are concrete state/log/wire levels and roundtrip through explicit textual mapping; undefined/numeric-wire inputs reject. Only Resolve/Remove missing-policy omitted/Unspecified becomes Critical after validation; explicit Information/Warning/Critical remains selected. There is no quiet missing sentinel. Successful mutations stay unlogged; the separately governed severity-free legacy removal retains its existing quiet terminal behavior. Pure conversion/predicate/framework helpers retain raw contracts; expected path failure propagates as canonical diagnostics with local stop.


For quoted dotted keys in PowerShell writes, see [quoted write paths](QUOTED_WRITE_PATHS.md), including C# behavior and resolver limitations.

SignalGraph 3.0.0 is a .NET Standard 2.0 library implementing the current PowerShell Signal/SignalEntry conventions without a PowerShell runtime dependency. This major release replaces the old numeric-severity, result-inferred C# facade.

```csharp
using SignalGraph;
var signal = Signal.Start("Import");
signal.SetResult(new[] { "one", "two" });
signal.LogInformation("Imported", new[] { "Content" });
if (signal.Failure()) { /* handle failure */ }
var lookup = SignalPath.Resolve(source: signal, path: "Config.PreventReclone",
    defaultValue: PathDefault.Supplied(false), missingSeverity: SignalLevel.Information);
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

Historical missing-policy consumer candidate: **3.0.1-missingpolicy.20261209.1** (2026-12-09), with the typed SignalLevel API and breaking SignalPath API. The earlier **3.0.1-signallevel.20261209.1** is historical enum-policy evidence; **3.0.1-signalpath.20261209.3** is historical path-policy evidence and cannot compile the enum API. See [named operations and diagnostic ownership](Src/CSharp/Readme.md#explicit-paths--breaking-candidate-2026-12-09) and [breaking migration](MIGRATION_3.0.md#explicit-paths--breaking-candidate-2026-12-09). Earlier release/adoption statements below and in historical records do not establish this candidate's acceptance.

## Historical typed signal levels

SignalGraph now uses `SignalLevel` for levels, entry constructors, `UpdateLevel`, `LogMessage`, and optional path diagnostics. Values are `NotSpecified = 0`, `Unspecified = 1`, `Information = 2`, `Warning = 3`, `Critical = 4`. Omitted or explicit `missingSeverity: SignalLevel.NotSpecified` selects Critical for ordinary missing/defaulted resolution and missing removal. A supplied default preserves value/status but never lowers the diagnostic. Select an explicit concrete lower level only for an established policy, and retain its diagnostic with `GetValue(owner)` or `EnsureSuccess(owner)`; no-owner accessors still throw for every diagnostic. `Unspecified` is a concrete retained diagnostic and emits at Microsoft Information level. Signals and entries still default to Information; `LevelValue` retains ranks 0–3 for the four concrete levels.

This is a breaking source and binary API change: rebuild all consumers against the new assembly even though AssemblyVersion remains 3.0.0.0. There are no string compatibility overloads. At wire/config boundaries use `Severity.ParseWireName(text)` and `Severity.ToWireName(level)`; only the four old textual names are supported, case-insensitively on read, without trimming or numeric coercion. DTO and graph JSON continue to write those names. `NotSpecified` is never a retained or wire level; concrete APIs reject it. Undefined enum values reject before access, mutation or logging. The quoted numeric-literal path policy above remains unchanged.

The [historical enum delivery correction](MIGRATION_3.0.md#historical-enum-delivery-correction--immutable-package-readme-erratum-2026-12-09) records the old signallevel .1 package erratum. For historical missing-policy consumers, the dated candidate below was used; historical archive bytes have not changed. The example's Information selection follows the established optional-false PreventReclone contract and retains the diagnostic in its owner.

## Historical missing-policy delivery — 2026-12-09

Current candidate: **SovereignTrust.SignalGraph 3.0.1-missingpolicy.20261209.1**. Its package is `artifacts/ST-MISSING-20261209/producer/final-packages/SovereignTrust.SignalGraph.3.0.1-missingpolicy.20261209.1.nupkg`; its immutable extracted assembly is `artifacts/ST-MISSING-20261209/producer/extracted/lib/netstandard2.0/SignalGraph.dll` (paths relative to the repository root). The owner handoff in Documentation/Projects/Working/SG-PATH-API-20261209-Working.md binds exact package/DLL/PDB identities and local/aggregate gate state. Install from the consuming project directory using the absolute local package source in the detailed Readme.

This candidate supersedes the historical signallevel .1 quiet missing policy, while preserving its typed API, enum values, ranks and four textual wire names. It supersedes the old artifact-selection guidance and external erratum for current delivery; historical signalpath .3 and signallevel .1 packages and their embedded documentation remain immutable. This new package embeds corrected current documentation.

Resolve Missing/Defaulted and Remove UnchangedMissing each retain one Critical entry/event by default, including supplied defaults. Explicit Information/Warning/Unspecified remain selected diagnostics, with owner accessors retaining them exactly once before continuation; Critical throws after merging. GetValueOrThrow/EnsureSuccessOrThrow throw for any diagnostic. Found null/false/zero/empty, full preparse, visited access failures, r5 context, quoted literals and rollback remain unchanged. Successful Set/Append/Move produce no new logs. Legacy severity-free Mutations.RemovePathFromDictionary retains its terminal quiet/no-op behavior.

GraphUtilities NamePath supplied-Name default explicitly selects Information and retains it through the existing operation, following the original PowerShell default branch. Required graph reads and ambiguous all-plan-absent discovery remain Critical. No blanket optionality is inferred from a value default.
