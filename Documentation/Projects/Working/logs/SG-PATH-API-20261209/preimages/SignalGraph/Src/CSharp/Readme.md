# SovereignTrust.SignalGraph 3.0.0

The optional `ISignalEntryLogger : ILogger` capability receives the originating
Signal and retained SignalEntry once, after append/severity update. Capability
errors cannot change the retained result. Existing ILogger consumers keep their
ordinary forwarding behavior. Hosts must sanitize before exporting metadata; the
capability does not certify messages, names, tags or graphs as secret-free.

SignalGraph carries execution results, structured entries and graph references in a .NET Standard 2.0 library. The public API follows the current PowerShell Signal/SignalEntry conventions. It has no PowerShell runtime dependency. Version 3 intentionally removes the old C# compatibility API.

```shell
dotnet add package SovereignTrust.SignalGraph --version 3.0.0
```

```csharp
using SignalGraph;

var signal = Signal.Start("Import");              // Name, Information, no Result
signal.SetResult(new[] { "one", "two" });
signal.LogInformation("Imported", new[] { "Content" }); // returns the same Signal
if (signal.Failure()) throw new InvalidOperationException("Import failed");

var root = Signal.Start("root");
var write = Mutations.AddPathToDictionary(root, "*.#.item.@.Title", "Hello");
var read = Paths.ResolvePathFromDictionary(root, "*.#.item.@.Title");
var restored = Graph.FromJson(((Graph)root.Pointer).ToJson());
```

## Canonical methods

`Signal.Start(string name)` and `Signal.Start(string name, object reversePointer)` create named Signals. There are no implicit result-valued factories. Optional `new Signal<T>()` starts without a result; its typed getter can return default(T) while HasResult() remains false. Explicit SetResult(0)/SetResult(false) gives presence; null clears it. Typed, base and interface views share one backing value; conversions occur once at assignment. Boolean auto-create constructors are removed.

The following are concrete CLR overloads, usable directly from PowerShell:

```csharp
Signal LogMessage(string level, string message)
Signal LogMessage(string level, string message, string[] tags)
Signal LogMessage(string level, string message, string[] tags, Exception exception)
Signal LogInformation(string message)
Signal LogInformation(string message, string[] tags)
Signal LogWarning(string message)
Signal LogWarning(string message, string[] tags)
Signal LogCritical(string message)
Signal LogCritical(string message, string[] tags)
Signal LogCritical(string message, string[] tags, Exception exception)
```

All return the same Signal. Get a newly created entry from Entries[Entries.Count - 1]. There is deliberately no message/Exception two-argument overload. ErrorRecord callers pass error.Exception in the third critical/fourth LogMessage position. LogVerbose and LogRetry log Information with the corresponding tag. LogDiagram never escalates. LogRecovery and LogMute reduce Critical to Warning; merges apply entries in order without recalculating historical maxima. Muted merge verification returns false for a critical operation even after the local downgrade. Entries retain their original owner when merged; include/exclude filters work.

Level is one of the textual names Unspecified, Information, Warning, Critical. Setters, constructors, logging, UpdateLevel, path severity options and JSON validate and canonicalize supported names case-insensitively. Null, numeric and unknown severities reject before state mutation. Failure() means Critical equality; Success() is its inverse. Legacy numeric enums, Nature, threshold checks, Named/StartSignal/LogParity and feedback-entry types are removed. Source LevelId is omitted because it was a stale constant. SignalEntry.LevelValue exposes source ordinal 0/1/2/3.

SignalEntry exposes Level, Tags, Message, CreatedDate, ModifiedDate, LastModifiedDate, CreatedBy, LastModifiedBy, IsReadOnly, Meta, owner Signal and Exception. Its source constructor `(Signal owner, string level, string message, string[] tags, Exception exception, object meta)` also has explicit 3/4/5 argument forms. Construction normalizes leading emoji/newlines, adds Meta.Type, nonempty tag metadata and safe exception diagnostics. Empty/null tag arrays do not add Meta.Tags. EmojiTag is a pure computed getter; SignalType Conductor/Conduction/ConductionPhase adornments are supported. SignalEntryComparer compares timestamp/message/level; ISignalEntry matches the new fields. Entries/GetEntries use List<SignalEntry>.

Optional Microsoft ILogger is implemented explicitly and routes entries through the canonical pipeline: Trace/Debug become Information+Verbose, Warning remains Warning, Error/Critical become Critical, None is ignored. Signal.Logger optionally receives forwarding; the core does not invoke global PowerShell telemetry. Hosts can forward through that logger. No PowerShell ErrorRecord type enters the library.

## JSON contracts

Signal.ToJson/FromJson use an acyclic DTO with textual Level. Signal fields persisted are Name, Id, CreatedDate, ModifiedDate, Level, Tags, Meta, Result, Jacket, Pointer, Control, Entries. Entry fields persisted are Level, Tags, Message, CreatedDate, ModifiedDate, LastModifiedDate, CreatedBy, LastModifiedBy, IsReadOnly, Meta. Exception message/stack survive as diagnostic metadata without reconstructing exception classes. ReversePointer and entry owner are omitted. Ordinary object/dictionary/array values retain their plain field shapes and reconstruct as ordered dictionaries/lists/scalars; arbitrary CLR types are not activated.

Nested Signal values use an explicit `{"$signalGraphDto":"signal","value":{...DTO...}}` wrapper. Dictionaries containing the reserved key are escaped with a dictionary wrapper. Ordinary dictionaries with coincidental Name/Level/Entries keys remain dictionaries. These nested markers are a deliberate disambiguation extension, not PowerShell parity. Actual acyclic PowerShell-produced JSON is accepted for ordinary field values; redundant LevelId/entry EmojiTag metadata is tolerated. Nested source objects without markers remain ordinary payload dictionaries. Graph-valued slots, cycles and nesting over 64 semantic edges throw a JSON exception with guidance to ToGraphJson.

Signal.ToGraphJson and Graph.ToJson use a separate allowlisted graph envelope `format=SignalGraph, version=2` and reference IDs. Shared Signal/Graph identity, cycles, ordered registrations and entry metadata persist; reverse pointers and entry owner remain omitted. Version 1 is incompatible and explicitly rejected with a migration diagnostic. Graph format is a native extension: the source PowerShell Graph JSON helpers are incomplete. Ordinary payload CLR types/identity need not survive. Both writer and reader enforce a 64 semantic-edge limit; JSON wrappers have a separate bounded wire depth of 208. Unknown kinds/IDs, duplicate IDs/keys, invalid members/textual levels and excessive depth fail. Signal.FromJson throws JsonException; Graph.FromJson returns a failed operation Signal.

## Utilities and repairs

Paths use %=Jacket, *=Pointer, @=Result, #=Grid, ~=Control, !=ReversePointer and $=Graph.Signal/Signal self. Quote literal dotted/symbolic keys; doubled quotes escape the matching quote. Fallbacks split commas outside quotes/brackets and skip nulls while retaining zero/false/empty strings. Missing/null without a supplied default fails; an explicit null default succeeds. To avoid null/string ambiguity, caller-selected failure severity uses the four-argument `(root,path,signalLevel,signalTags)` overload; a third positional argument always means a default value. Terminal Signals retain identity. Filters always return lists; =/!= are ignore-case, ~= wildcard is case-sensitive and ~=i ignore-case. XML tails support XPath and the source mini-language with external resolution/DTDs prohibited.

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

PowerShell smoke loads the rebuilt assembly in a fresh process and calls canonical overloads directly, without PSLog wrappers. Package smoke restores 3.0.0 into an isolated cache. Actual PowerShell source fixtures are produced separately by Tests/tools/New-PowerShellFixture.ps1; entry owner references are nulled first to make the source DTO acyclic. Earlier numeric C# wire expectations are intentionally superseded.

Null Tags assignments normalize to empty lists for Signals and entries; Signal.Entries does likewise. Ordinary DTO Entries may be omitted or null to mean no entries. Any other present value must be an array of valid entry objects; malformed feedback is rejected rather than discarded.
