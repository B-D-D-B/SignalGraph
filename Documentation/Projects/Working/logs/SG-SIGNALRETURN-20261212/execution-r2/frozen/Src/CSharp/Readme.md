# SovereignTrust.SignalGraph 3.0.0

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


The optional `ISignalEntryLogger : ILogger` capability receives the originating
Signal and retained SignalEntry once, after append/severity update. Capability
errors cannot change the retained result. Existing ILogger consumers keep their
ordinary forwarding behavior. Hosts must sanitize before exporting metadata; the
capability does not certify messages, names, tags or graphs as secret-free.

SignalGraph carries execution results, structured entries and graph references in a .NET Standard 2.0 library. The public API follows the current PowerShell Signal/SignalEntry conventions. It has no PowerShell runtime dependency. Version 3 intentionally removes the old C# compatibility API.

Run from the directory containing the consuming .csproj for this local candidate:

```shell
dotnet add package SovereignTrust.SignalGraph --version 3.0.1-signalreturn.20261212.2 --source "D:/GitHub/SiliconDreamArtists/SignalGraph/artifacts/SG-SIGNALRETURN-20261212/producer-r2/final-packages"
```

```csharp
using SignalGraph;

var signal = Signal.Start("Import");              // Name, Information, no Result
signal.SetResult(new[] { "one", "two" });
signal.LogInformation("Imported", new[] { "Content" }); // returns the same Signal
if (signal.Failure()) throw new InvalidOperationException("Import failed");

var root = Signal.Start("root");
root.CreateGraph();
var write = SignalPath.Set(source: root, path: "*.#.item", value: ValueData.Dictionary("Title", "Hello"));
signal.MergeSignal(write);
if (write.Failure()) return;
var read = SignalPath.Resolve(source: root, path: "*.#.item.@.Title", missingSeverity: SignalLevel.Critical);
signal.MergeSignal(read);
if (read.Failure()) return;
var title = read.Result;
var restored = Graph.FromJson(((Graph)root.Pointer).ToJson());
```

## Canonical methods

`Signal.Start(string name)` and `Signal.Start(string name, object reversePointer)` create named Signals. There are no implicit result-valued factories. Optional `new Signal<T>()` starts without a result; its typed getter can return default(T) while HasResult() remains false. Explicit SetResult(0)/SetResult(false) gives presence; null clears it. Typed, base and interface views share one backing value; conversions occur once at assignment. Boolean auto-create constructors are removed.

The following are concrete CLR overloads, usable directly from PowerShell:

```csharp
Signal LogMessage(SignalLevel level, string message)
Signal LogMessage(SignalLevel level, string message, string[] tags)
Signal LogMessage(SignalLevel level, string message, string[] tags, Exception exception)
Signal LogInformation(string message)
Signal LogInformation(string message, string[] tags)
Signal LogWarning(string message)
Signal LogWarning(string message, string[] tags)
Signal LogCritical(string message)
Signal LogCritical(string message, string[] tags)
Signal LogCritical(string message, string[] tags, Exception exception)
```

All return the same Signal. Get a newly created entry from Entries[Entries.Count - 1]. There is deliberately no message/Exception two-argument overload. ErrorRecord callers pass error.Exception in the third critical/fourth LogMessage position. LogVerbose and LogRetry log Information with the corresponding tag. LogDiagram never escalates. LogRecovery and LogMute reduce Critical to Warning; merges apply entries in order without recalculating historical maxima. Muted merge verification returns false for a critical operation even after the local downgrade. Entries retain their original owner when merged; include/exclude filters work.

Level is a concrete SignalLevel: Unspecified, Information, Warning or Critical. Setters, constructors, logging and UpdateLevel accept all four defined values and reject undefined values before state mutation. Only path missing-policy Unspecified selects Critical by default; explicit lower-level diagnostics retain their owning Signal. JSON uses the four textual names and validates them case-insensitively through the explicit wire mapping. Failure() means Critical equality; Success() is its inverse. Legacy numeric enums, Nature, threshold checks, Named/StartSignal/LogParity and feedback-entry types are removed. Source LevelId is omitted because it was a stale constant. SignalEntry.LevelValue exposes legacy severity rank 0/1/2/3.

SignalEntry exposes Level, Tags, Message, CreatedDate, ModifiedDate, LastModifiedDate, CreatedBy, LastModifiedBy, IsReadOnly, Meta, owner Signal and Exception. Its source constructor `(Signal owner, SignalLevel level, string message, string[] tags, Exception exception, object meta)` also has explicit 3/4/5 argument forms. Construction normalizes leading emoji/newlines, adds Meta.Type, nonempty tag metadata and safe exception diagnostics. Empty/null tag arrays do not add Meta.Tags. EmojiTag is a pure computed getter; SignalType Conductor/Conduction/ConductionPhase adornments are supported. SignalEntryComparer compares timestamp/message/level; ISignalEntry matches the new fields. Entries/GetEntries use List<SignalEntry>.

Optional Microsoft ILogger is implemented explicitly and routes entries through the canonical pipeline: Trace/Debug become Information+Verbose, Warning remains Warning, Error/Critical become Critical, None is ignored. Signal.Logger optionally receives forwarding; the core does not invoke global PowerShell telemetry. Hosts can forward through that logger. No PowerShell ErrorRecord type enters the library.

## JSON contracts

Signal.ToJson/FromJson use an acyclic DTO with textual Level. Signal fields persisted are Name, Id, CreatedDate, ModifiedDate, Level, Tags, Meta, Result, Jacket, Pointer, Control, Entries. Entry fields persisted are Level, Tags, Message, CreatedDate, ModifiedDate, LastModifiedDate, CreatedBy, LastModifiedBy, IsReadOnly, Meta. Exception message/stack survive as diagnostic metadata without reconstructing exception classes. ReversePointer and entry owner are omitted. Ordinary object/dictionary/array values retain their plain field shapes and reconstruct as ordered dictionaries/lists/scalars; arbitrary CLR types are not activated.

Nested Signal values use an explicit `{"$signalGraphDto":"signal","value":{...DTO...}}` wrapper. Dictionaries containing the reserved key are escaped with a dictionary wrapper. Ordinary dictionaries with coincidental Name/Level/Entries keys remain dictionaries. These nested markers are a deliberate disambiguation extension, not PowerShell parity. Actual acyclic PowerShell-produced JSON is accepted for ordinary field values; redundant LevelId/entry EmojiTag metadata is tolerated. Nested source objects without markers remain ordinary payload dictionaries. Graph-valued slots, cycles and nesting over 64 semantic edges throw a JSON exception with guidance to ToGraphJson.

Signal.ToGraphJson and Graph.ToJson use a separate allowlisted graph envelope `format=SignalGraph, version=2` and reference IDs. Shared Signal/Graph identity, cycles, ordered registrations and entry metadata persist; reverse pointers and entry owner remain omitted. Version 1 is incompatible and explicitly rejected with a migration diagnostic. Graph format is a native extension: the source PowerShell Graph JSON helpers are incomplete. Ordinary payload CLR types/identity need not survive. Both writer and reader enforce a 64 semantic-edge limit; JSON wrappers have a separate bounded wire depth of 208. Unknown kinds/IDs, duplicate IDs/keys, invalid members/textual levels and excessive depth fail. Signal.FromJson throws JsonException; Graph.FromJson returns a failed operation Signal.

## Utilities and repairs

Use SignalPath for named, explicit path operations; see the dated breaking API section below. Terminal presence and diagnostic ownership are explicit.

Mutations create missing pointer Graphs, result ordered dictionaries and grid Signals. Raw grid values wrap in Signals; supplied Signals retain identity. Append shallow-merges dictionary/POCO properties. Supported dictionaries/lists/Signals/entries/Graphs roll back complete built-in writable state and property references on failure; immutable removals reject. Moves preserve identity, reject ancestors/aliases into descendants, and use destination indexes after source removal. POCO/custom-subclass transactional fields reject before writes; arbitrary ordinary POCO setter side effects cannot be reversed. Use dot indexes for mutation targets.

GraphUtilities covers row indexing (all duplicate policies/selectors), arbitrary JSON graph construction, both declarative array graph builders, injection context and shallow pointer forks with collision validation. Root arrays/scalars/null are supported with stable Root/[index] names and original payload references. Source inactive cross-reference linking is not claimed as behavior. Graph.Complete is unchanged; no Finalize rename.

See the repository's CONVERSION_MAPPING.md for the checked API/test map and MIGRATION_3.0.md for exact downstream replacements.

## Validation

From the repository root:

```powershell
dotnet build Src/CSharp/SignalGraph.csproj -c Release
dotnet test Tests/SignalGraph.Tests/SignalGraph.Tests.csproj -c Release
dotnet pack Src/CSharp/SignalGraph.csproj -c Release --no-build
pwsh -NoProfile -File Tests/tools/Test-Package.ps1
pwsh -NoProfile -File Tests/tools/Test-NativePowerShell.ps1
```

PowerShell smoke loads the rebuilt assembly in a fresh process and calls canonical overloads directly, without PSLog wrappers. The historical enum candidate package smoke restored 3.0.1-signallevel.20261209.1 into an isolated cache. Actual PowerShell source fixtures are produced separately by Tests/tools/New-PowerShellFixture.ps1; entry owner references are nulled first to make the source DTO acyclic. Earlier numeric C# wire expectations are intentionally superseded.

Null Tags assignments normalize to empty lists for Signals and entries; Signal.Entries does likewise. Ordinary DTO Entries may be omitted or null to mean no entries. Any other present value must be an array of valid entry objects; malformed feedback is rejected rather than discarded.

## Historical explicit paths — breaking candidate, 2026-12-09

The current missing-policy consumer candidate is SovereignTrust.SignalGraph 3.0.1-missingpolicy.20261209.1. Rebuild consumers against its new isolated package/extracted assembly paths in the missing-policy delivery below. The historical enum candidate 3.0.1-signallevel.20261209.1 used the old pins in the [delivery correction](../../MIGRATION_3.0.md#historical-enum-delivery-correction--immutable-package-readme-erratum-2026-12-09); those pins remain historical. This is preparation, not publication or adoption. The earlier 3.0.1-signalpath.20261209.3 is historical path-policy evidence, with the prior string-level ABI. The old C# Paths class is removed without compatibility shims. SignalPath is the public path facade, with one optional-parameter signature per operation. Name arguments at every call.

```csharp
var owner = Signal.Start("Operation");
var lookup = SignalPath.Resolve(source: next, path: "Config.PreventReclone",
    defaultValue: PathDefault.Supplied(false), missingSeverity: SignalLevel.Information);
var preventReclone = ValueData.Truth(lookup.GetValue(owner: owner));
// GetValue merges original entry references without another logger event,
// and throws PathOperationException after merge on Critical/error.
var warning = SignalPath.Resolve(source: next, path: "Count",
    defaultValue: PathDefault.Supplied(0), missingSeverity: SignalLevel.Warning,
    signalTags: new[] { "Config" });
var count = warning.GetValue(owner: owner);
var informational = SignalPath.Resolve(source: next, path: "OptionalInfo", missingSeverity: SignalLevel.Information);
var infoValue = informational.GetValue(owner: owner);
var required = SignalPath.Resolve(source: next, path: "Plan", missingSeverity: SignalLevel.Critical);
var plan = required.GetValue(owner: owner);
var explicitNull = SignalPath.Resolve(source: next, path: "Optional",
    defaultValue: PathDefault.Supplied(null));
SignalPath.Set(source: next, path: "Identity", value: identity,
    noReplace: true).EnsureSuccess(owner: owner);
SignalPath.Set(source: next, path: "Count", value: count,
    noReplace: false, createParents: true).EnsureSuccess(owner: owner);
SignalPath.Remove(source: next, path: "Obsolete",
    missingSeverity: SignalLevel.NotSpecified).EnsureSuccess(owner: owner);
SignalPath.Append(source: next, path: "Config", value: overlay).EnsureSuccess(owner: owner);
SignalPath.Move(source: next, sourcePath: "Old", destinationPath: "New").EnsureSuccess(owner: owner);
```

Resolve returns PathResolution with Status, Value and Signal. Status is Found, Missing, Defaulted, InvalidPath or AccessFailure. Omitted default returns Missing; PathDefault.Supplied(null) returns Defaulted on absence. A present terminal null, false, zero, empty string or empty collection is Found and stops ordered comma alternatives. Empty path selects source identity, including null. A null intermediate is Missing. Unmatched filters and XML selections are Missing; nonempty filters return lists. Literal keys require quotes, including literal brackets; doubled quotes escape quotes. Symbols retain %=Jacket, *=Pointer, @=Result, #=Grid, ~=Control, !=ReversePointer and $=Graph.Signal/Signal self. XML tails support slash XPath and dotted selection; DTD/external resolution remains prohibited.

Omitted or explicit missingSeverity: SignalLevel.NotSpecified means Critical. Explicit SignalLevel.Unspecified, SignalLevel.Information, SignalLevel.Warning and SignalLevel.Critical retain their selected meanings; all candidates missing produces one entry/event, even with a supplied default. Earlier misses followed by Found produce none. Invalid severity rejects before access. The entire syntax is validated before traversal: defaults and earlier matches cannot mask malformed alternatives. Actual access/getter/XML failures terminate alternatives immediately with AccessFailure, null Value and one Critical diagnostic. Defaults never hide these errors. Signal.Result mirrors Value; Signal.HasResult, truthiness and Signal.Failure do not distinguish presence from null.

Set upserts by default (noReplace omitted/false): Added or Replaced. noReplace: true inserts only and returns Conflict/Critical without overwrite when a terminal exists, including null/false/zero/empty. createParents creates absent dictionary/typed parents; it never overwrites a present null/scalar parent or grows a list. Initialize a null Signal.Pointer explicitly with CreateGraph before descending through it. Remove returns Removed or UnchangedMissing (Changed=false, Critical by default), deletes present-null members and shifts mutable list indexes. Missing/null intermediate parents are missing removals. Facade mutation targets are single members/dot indexes: alternatives, filters, list name selection and XML tails reject before writing.

PathMutation exposes Status, Changed and Signal. Append shallow-merges a supported existing nonnull object/dictionary; incoming properties win. Move preserves live identity, rejects ancestor/aliased-descendant moves, uses destination indexes after removal, and returns UnchangedSamePath for identical paths. Both reuse the existing mutation core/journal. Supported dictionaries/lists/Signal/SignalEntry/Graph hosts roll back on failure; failed rollback reports AccessFailure/Critical and Changed when writes remain. Ordinary POCO setters cannot promise rollback; visible residual changes are reported. Unsupported/custom hidden setter side effects remain outside transaction guarantees. Merge/return each operation Signal and stop on Conflict/InvalidPath/AccessFailure or residual failure before dependent work.

GetValue(owner: owner) and EnsureSuccess(owner: owner) merge diagnostics once and throw on Critical/errors. Information/Warning absence can return a value when its owner receives the diagnostics. Existing object/void callbacks without an owner explicitly use GetValueOrThrow()/EnsureSuccessOrThrow(); these throw whenever diagnostics would otherwise be lost, including Information/Warning. Quiet optional absence remains usable. PathOperationException carries the exact operation Signal/status/original exception. At an owning catch, call PathOperationException.TryMerge(error: error, owner: owner) and follow the failure return path without generic re-logging; rethrow intact when no owner exists. Ordinary unrelated exceptions retain their usual handling. Do not add a hidden owner or discard diagnostic Signals.

Replacement helpers: PathMembers.TryGet(source: host, key: "a.b", value: out value) and PathMembers.Set(source: host, key: "a.b", value: value) access an exact member, without parsing paths. ValueData.NewDictionary() creates a case-insensitive ordered dictionary; scalar ValueData.Text replaces the removed path-reading ValueData.String helper after an explicit Resolve. PathSyntax.Split/Quote/Symbol/ParseFilterSegment expose grammar services, and HydrationPath.Expand(compactPath: "A.B", signalFirst: true) retains compact expansion. Existing Mutations.AddPathToDictionary/RemovePathFromDictionary/MovePathInDictionary retain their signatures and legacy policies (including null-parent creation, list-at-count growth and AddStyle.Append); the stricter facade Set policy does not replace them. Adapt former Paths.Write delegates with an explicit named SignalPath.Set lambda and EnsureSuccess(owner: ...) or EnsureSuccessOrThrow().

### Visited missing filter arrays

PathResolution.MissingFilterArrays is a nonnull immutable ordered list of MissingFilterArrayContext strings: CandidatePath, the original parsed Segment, and decoded ArrayKey. It records only an actually visited filter whose array member is absent. Ordinary missing members, present-null/empty/unmatched arrays, numeric indices, quoted literal keys and unvisited segments produce no occurrence. Earlier occurrences survive a later Found or AccessFailure; repeated candidate occurrences remain separate. The context itself emits no entry/event and does not change Resolve status/default/accessor policy. First Found, including null, still stops later candidates. The complete expression is parsed before traversal and each context comes from the same array-member read.

A domain that requires filter arrays can consume this context without splitting paths or resolving prefixes again:

```csharp
var lookup = SignalPath.Resolve(source: next, path: "Rows[Id='x'].Flag,'Flag'",
    defaultValue: PathDefault.Supplied(false), missingSeverity: SignalLevel.NotSpecified);
owner.MergeSignal(lookup.Signal);
foreach (var missing in lookup.MissingFilterArrays)
    owner.LogCritical("Iteration filter array key was not found: " + missing.ArrayKey);
// Consume contexts before the existing status/error return, including AccessFailure.
if (lookup.Status == PathResolutionStatus.InvalidPath ||
    lookup.Status == PathResolutionStatus.AccessFailure) return owner;
owner.Result = lookup.Value; // A later Found value can coexist with domain Critical.
```

For {Flag:true} with Rows absent, the example returns Found/true plus the earlier Rows context. Missing,'Flag' returns Found/true without context. Domain Critical is the explicit owning operation's decision; Resolve defaults ordinary missing/defaulted results to Critical; explicit lower selections retain diagnostics through an owner. Resolve Found/null never applies PathDefault; a domain preserving null-as-default behavior applies its fallback to that returned value explicitly, without trying later alternatives. Existing callers may ignore this additive context.

### Literal bracket keys — required configuration migration (2026-12-09)

The established old raw lookup could read an unquoted literal Rows[1] or Rows[-1] when Rows was absent. That behavior is intentionally retired by the explicit quoted-literal migration; the proposed fallback-engine restoration is superseded. Current .3 grammar and binaries are unchanged. Literal bracket keys must be quoted, preserving exact reference identity and terminal null even when a same-prefix array coexists.

| Intent / source | Old raw unquoted behavior | Current .3 form and result |
|---|---|---|
| Literal Rows[1], Rows absent | Exact literal value/reference | 'Rows[1]' is Found with the same reference; unquoted Rows[1] is Missing |
| Literal Rows[-1]=null, Rows absent | Present literal null | 'Rows[-1]' is Found/null; unquoted Rows[-1] is InvalidPath |
| Literal positive/negative keys plus a Rows array | Array branch suppressed the unquoted literal fallback | Quoted keys still select their exact literal values/null |
| Actual Rows array element zero | Array element | Rows[0] remains the array path; out-of-range Rows[1] is Missing, and Rows[-1] is InvalidPath |

Migrate literal Session configuration %.@.Rows[1] to %.@.'Rows[1]' and %.@.Rows[-1] to %.@.'Rows[-1]'. Keep actual %.@.Rows[0] unchanged. Use named calls and the existing owning Signal:

```csharp
var literal = SignalPath.Resolve(source: session, path: "%.@.'Rows[1]'", missingSeverity: SignalLevel.Critical);
var saved = literal.GetValue(owner: owner);
var literalNull = SignalPath.Resolve(source: session, path: "%.@.'Rows[-1]'", missingSeverity: SignalLevel.Critical);
var value = literalNull.GetValue(owner: owner); // Found/null preserves presence and does not apply a default.
var attachment = SignalPath.Resolve(source: form, path: "'files[0]'", missingSeverity: SignalLevel.Critical).GetValue(owner: owner);
```

For the known Discord Form key files[0], PathMembers.TryGet(source: form, key: "files[0]", value: out value) is an exact-member alternative; check its bool result explicitly. These are required configured-path migrations for owners who intend literal names, not automatic changes to unknown external configuration. No hidden fallback or JSON reparse is supplied. See the [old/new outcome and support contract](../../MIGRATION_3.0.md#quoted-numeric-bracket-literals--required-configuration-migration-2026-12-09). Existing defaults, Found-null, filter contexts and mutation policies remain intact; no producer signed/overflow grammar choice, .4 candidate or package rebuild is part of this documentation amendment.

## Historical typed signal levels

SignalGraph now uses `SignalLevel` for levels, entry constructors, `UpdateLevel`, `LogMessage`, and optional path diagnostics. Values are `NotSpecified = 0`, `Unspecified = 1`, `Information = 2`, `Warning = 3`, `Critical = 4`. Omitted or explicit `missingSeverity: SignalLevel.NotSpecified` selects Critical for ordinary missing/defaulted resolution and missing removal. A supplied default preserves value/status but never lowers the diagnostic. Select an explicit concrete lower level only for an established policy, and retain its diagnostic with `GetValue(owner)` or `EnsureSuccess(owner)`; no-owner accessors still throw for every diagnostic. `Unspecified` is a concrete retained diagnostic and emits at Microsoft Information level. Signals and entries still default to Information; `LevelValue` retains ranks 0–3 for the four concrete levels.

This is a breaking source and binary API change: rebuild all consumers against the new assembly even though AssemblyVersion remains 3.0.0.0. There are no string compatibility overloads. At wire/config boundaries use `Severity.ParseWireName(text)` and `Severity.ToWireName(level)`; only the four old textual names are supported, case-insensitively on read, without trimming or numeric coercion. DTO and graph JSON continue to write those names. `NotSpecified` is never a retained or wire level; concrete APIs reject it. Undefined enum values reject before access, mutation or logging. The quoted numeric-literal path policy above remains unchanged.

## Historical enum package Readme erratum

The historical signallevel .1 archive retains its original Readme.md bytes, including the stale instruction to rebuild against signalpath .3. The linked historical delivery correction superseded that instruction for the old enum delivery without rewriting its archive. Current consumers use the new missing-policy candidate below. References above to current .3 grammar/forms describe preserved historical path behavior and do not select the consumer binary.

## Historical missing-policy delivery — 2026-12-09

Current candidate: **SovereignTrust.SignalGraph 3.0.1-missingpolicy.20261209.1**. Its package is `artifacts/ST-MISSING-20261209/producer/final-packages/SovereignTrust.SignalGraph.3.0.1-missingpolicy.20261209.1.nupkg`; its immutable extracted assembly is `artifacts/ST-MISSING-20261209/producer/extracted/lib/netstandard2.0/SignalGraph.dll` (paths relative to the repository root). The owner handoff in Documentation/Projects/Working/SG-PATH-API-20261209-Working.md binds exact package/DLL/PDB identities and local/aggregate gate state. Install from the consuming project directory using the absolute local package source in the detailed Readme.

This candidate supersedes the historical signallevel .1 quiet missing policy, while preserving its typed API, enum values, ranks and four textual wire names. It supersedes the old artifact-selection guidance and external erratum for current delivery; historical signalpath .3 and signallevel .1 packages and their embedded documentation remain immutable. This new package embeds corrected current documentation.

Resolve Missing/Defaulted and Remove UnchangedMissing each retain one Critical entry/event by default, including supplied defaults. Explicit Information/Warning/Unspecified remain selected diagnostics, with owner accessors retaining them exactly once before continuation; Critical throws after merging. GetValueOrThrow/EnsureSuccessOrThrow throw for any diagnostic. Found null/false/zero/empty, full preparse, visited access failures, r5 context, quoted literals and rollback remain unchanged. Successful Set/Append/Move produce no new logs. Legacy severity-free Mutations.RemovePathFromDictionary retains its terminal quiet/no-op behavior.

GraphUtilities NamePath supplied-Name default explicitly selects Information and retains it through the existing operation, following the original PowerShell default branch. Required graph reads and ambiguous all-plan-absent discovery remain Critical. No blanket optionality is inferred from a value default.
