# PowerShell to C# behavior map

The baseline netstandard2.0 Release build passed before changes. The library still targets netstandard2.0 and has no PowerShell dependency. Tests run on net8.0. Names below refer to public C# APIs; tests are in [ContractTests](Tests/SignalGraph.Tests/ContractTests.cs) and [EdgeTests](Tests/SignalGraph.Tests/EdgeTests.cs).

## Source inventory

The embedded `Signal`, `SignalEntry`, and `Graph` definitions in [SignalGraph.psm1](Src/PowerShell/SignalGraph/SignalGraph.psm1) match the corresponding [standalone classes](Src/PowerShell/SignalGraph/Classes/) exactly after whitespace removal, verified with the PowerShell AST parser. The module dot-sources all fourteen utility files. Its explicit exports include all utilities except `Invoke-ParseFilterSegment`; it also exports `Start-Signal` and `Remove-LeadingEmoji`. `Resolve-Graph` and `Resolve-StartsWithEmoji` are internal helpers despite wildcard entries in the manifest. Their C# ports are public. Package generation scripts remain build tooling.

`SignalEntry` maps to the existing `SignalFeedbackEntry` class to preserve the existing C# interfaces and logging return types. PowerShell ErrorRecord overloads map to `Exception`; no PowerShell types are introduced. PowerShell method-style `get_X` accessors map to ordinary C# properties. The table enumerates every public source method/overload and module function, including internal helpers used by exports.

## Signal and entry methods

| Source method / overloads | C# API, defaults and return shape | Behavioral assertion / correction |
|---|---|---|
| Signal.Start(name), Start(name, reversePointer=null); Start-Signal | Signal.Named / StartSignal(name, reversePointer=null) → Signal | CoreAccessorsTagsMetadataAndWrappers; existing inferred `Start("text")` remains Signal<string> |
| Signal.get_EmojiTag | Signal.EmojiTag → string | CoreAccessorsTagsMetadataAndWrappers; no metadata write during display |
| Signal.CreateGraph; Resolve-Graph | Signal.CreateGraph / Graph.ResolveGraph → Graph, assigns Pointer | GraphRegistrationAndCompletion |
| Signal.AddTag; GetTags | AddTag; GetTags → string[] | CoreAccessorsTagsMetadataAndWrappers; ignore-case deduplication |
| Signal.AddProperty; GetProperty; get_MetaContent; SetMeta | same methods; MetaContent property | CoreAccessorsTagsMetadataAndWrappers; missing property → null |
| LogMessage(level,message); (level,message,tags); (level,message,tags,exception=null) | LogParity(string level,string message,string[] tags=null,Exception exception=null) → Signal | LoggingAndMergeSemantics; distinct name avoids legacy null ambiguity |
| LogInformation(message); (message,tags) | LogInformation(message,Exception=null) → entry; LogParity("Information",message,tags) → Signal | LegacyCompileAndJson; LoggingAndMergeSemantics |
| LogWarning(message); (message,tags) | LogWarning(message,Exception=null) → entry; LogParity("Warning",message,tags) → Signal | LegacyCompileAndJson; LoggingAndMergeSemantics |
| LogCritical(message); (message,tags); (message,tags,Exception); (message,tags,ErrorRecord) | LogCritical(message,Exception=null) → entry; LogParity("Critical",message,tags,exception) → Signal | LegacyCompileAndJson; LoggingAndMergeSemantics; ErrorRecord.Exception supplied by caller |
| LogVerbose; LogRetry | legacy LogVerbose / LogRetry → entry; parity LogParity("Information",message,new[]{"Verbose"/"Retry"}) | LoggingAndMergeSemantics; existing C# Retry remains numeric level 16 |
| LogDiagram; LogRecovery; LogMute | same names → Signal | LoggingAndMergeSemantics; Diagram never escalates, Recovery/Mute downgrade Critical to Warning |
| UpdateLevel(newLevel,tags) | UpdateLevel(SignalFeedbackLevel,tags=null) → void | LoggingAndMergeSemantics; enum values unchanged |
| Failure(); Success() | existing Failure / Success bool properties | LegacyCompileAndJson; only Critical fails with existing defaults |
| MergeSignal(signals); (signals,includeFilter,excludeFilter) | same signatures → Signal | LoggingAndMergeSemantics; include filter repaired, null/self safe, shared entries retain owner |
| MergeSignalAndVerifyFailure(signals) | same → bool; legacy MergeSignalAndCheckForFail retained | LoggingAndMergeSemantics |
| MergeSignalAndVerifySuccess(signals); (signals,MuteCritical=false); (signals,MuteCritical=false,MuteMessage=null) | params overload plus (Signal[],bool,string=null) → bool | LoggingAndMergeSemantics; incoming critical operation returns false even after mute |
| ToJson(); FromJson(json) | legacy ToJson / FromJson → string / Signal; ToGraphJson for graph-aware format | LegacyCompileAndJson; GraphSerializationIdentityValidationAndLegacy; malformed direct input throws JsonException |
| GetEntries | GetEntries → List<SignalFeedbackEntry> | CoreAccessorsTagsMetadataAndWrappers |
| HasJacketResult; GetJacketResult(); GetJacketResult(unwrap); SetJacketResult | same; unwrap=false; setter → jacket Signal | CoreAccessorsTagsMetadataAndWrappers; creates missing jacket |
| SetResult(value); SetResult(value,unwrap); GetResult(); GetResult(unwrap); HasResult | same; unwrap=false, void/object/bool | CoreAccessorsTagsMetadataAndWrappers; nested Signal retained, explicit unwrap detects cycles |
| HasPointer; GetPointer; SetPointer | same; setter → operation Signal with Result=this | CoreAccessorsTagsMetadataAndWrappers; setter unwraps Signal results |
| GetReversePointer; SetReversePointer | same; setter → operation Signal with Result=this | CoreAccessorsTagsMetadataAndWrappers; reference retained |
| HasJacket; GetJacket; SetJacket | same; setter → operation Signal with Result=this | CoreAccessorsTagsMetadataAndWrappers; reference retained; null setter retains previous jacket |
| SetControl; HasControl; GetControl(); GetControl(returnSelfForNullControl) | same; GetControl(bool=false) → object | CoreAccessorsTagsMetadataAndWrappers; arbitrary object controls supported |
| GetResultSignal; GetPointerSignal; GetReversePointerSignal; GetJacketSignal | same → operation Signal | CoreAccessorsTagsMetadataAndWrappers; slots are Result/Pointer/ReversePointer/Result respectively; missing values fail |
| GetLineage | same → Signal[] | CoreAccessorsTagsMetadataAndWrappers; follows pointer Signal/list branches, deduplicates cycles |
| SignalEntry.RemoveLeadingEmoji; Remove-LeadingEmoji; Resolve-StartsWithEmoji | SignalFeedbackEntry.RemoveLeadingEmoji / Emoji.RemoveLeadingEmoji / Emoji.ResolveStartsWithEmoji | LoggingAndMergeSemantics; Unicode text-element handling, repaired surrogate emoji detection |
| SignalEntry.get_EmojiTag; get_MetaContent; get_LevelValue | EmojiTag; MetaContent; LevelValue | LoggingAndMergeSemantics; source ordinal severity accessor 0/1/2/3 remains explicit |
| SignalEntry.ContainsTag; AddTag; AddProperty; ProcessException | same methods | LoggingAndMergeSemantics; .NET exception message/stack metadata replaces ErrorRecord internals |

PowerShell severity names map explicitly to existing C# enum names. C# values remain Unspecified=0, SensitiveInformation=1, VerboseInformation=2, Information=4, Warning=8, Retry=16, Critical=32. The PowerShell `LevelId` constant was stale and is not reproduced. `LevelValue` on entries supplies the PowerShell ordinal accessor. Existing logger calls remain usable without an external logger; logging through ILogger delegates only when configured. Entry owners never change during merges. Generic `Result` and untyped `Result` use the same backing value.

## Graph methods

| Source | C# return/default contract | Behavioral assertion / correction |
|---|---|---|
| Graph.Start(name="Graph",reversePointer=null,setPointer=false) | Signal with Result=Graph; graph.Signal and reverse pointer initialized | GraphRegistrationAndCompletion; setPointer sets graph.Signal.Pointer |
| Finalize | Complete() → operation Signal | GraphRegistrationAndCompletion; avoids CLR finalizer naming |
| RegisterSignal(key,signal) | operation Signal; supplied Signal identity preserved | GraphRegistrationAndCompletion; ordered ignore-case keys, replacement warning, first spelling/position retained |
| UnRegisterSignal(key) | operation Signal; missing key Warning | GraphRegistrationAndCompletion |
| CreateGraphForSignal(signal) | Graph, assigns signal.Pointer | GraphRegistrationAndCompletion; broken source assignment to nonexistent Graph field repaired |
| RegisterResultAsSignal(key,result) | operation Signal; raw result wrapped in named Signal | GraphRegistrationAndCompletion |
| GetKeys | object[] in registration order | GraphRegistrationAndCompletion |
| Resolve(key) | operation Signal containing registered node.Result; missing key Warning | GraphRegistrationAndCompletion |
| ToJson(ignoreInternalObjects=false); FromJson(json,ignoreInternalObjects=false) | string / operation Signal; versioned format below | GraphSerializationIdentityValidationAndLegacy; absent source JSON helpers repaired; compatibility boolean accepted, same safe format used |

## Utility functions and options

| Source | C# API / defaults / result | Behavioral assertions and repairs |
|---|---|---|
| Convert-ToDictionary | GraphUtilities.ConvertToDictionary(IEnumerable,keyProperty="Name",valueProperty=null,valueSelector=null,caseSensitive=false,onDuplicate=Overwrite) → Dictionary<string,object> | RowIndexingAllPolicies: whole row, selected property, delegate precedence, ignore-case and case-sensitive, all four duplicate modes, whitespace keys, absent keys, mutable append normalization |
| Resolve-PathFromDictionary | Paths.ResolvePathFromDictionary(root,path[,defaultValue],signalLevel=Critical,signalTags=null) → operation Signal | PathsQuotesFallbackNullsAndSymbols; ProbedScalarFixtureMatchesCSharp; missing vs explicit null default distinguished; source wrapper omitted-default forwarding repaired |
| Resolve-InnerPathFromDictionary | Paths.ResolveInnerPathFromDictionary with the same overloads/defaults | PathsQuotesFallbackNullsAndSymbols; shares parser and traversal |
| Invoke-ParseFilterSegment | Paths.InvokeParseFilterSegment → FilterSegment with Raw/ArrayKey/IsFilter/Filters | SelectorsFiltersAndXml; implements missing Resolve-FilteredArrayItem dependency and repairs operator/quote defect |
| Get-ResolvedValueFromPathSignal | Paths.GetResolvedValueFromPathSignal → operation Signal preserving terminal identity | PathsQuotesFallbackNullsAndSymbols; source nonexistent IsFailure check repaired |
| Resolve-PathHydration | Paths.ResolvePathHydration(compactPath,signalFirst=true) → operation Signal with string Result | PathsQuotesFallbackNullsAndSymbols; handles quoted compact parts; removes accidental leading dot for single part |
| Add-PathToDictionary | Mutations.AddPathToDictionary(root,path,value,addStyle=null) → operation Signal with root Result | MutationsRollbackIdentityAndLists; MutationQuotedSymbolsAndTransactionalFailures; default replacement / Append shallow merge; intermediate dictionaries, pointer Graphs and grid Signals created |
| Remove-PathFromDictionary | Mutations.RemovePathFromDictionary(root,path) → operation Signal with root Result | MutationsRollbackIdentityAndLists; MutationQuotedSymbolsAndTransactionalFailures; missing member no-op, immutable removals fail |
| Move-PathInDictionary | Mutations.MovePathInDictionary(root,sourcePath,destinationPath) → operation Signal with root Result | MutationsRollbackIdentityAndLists; MutationQuotedSymbolsAndTransactionalFailures; identity, self no-op, ancestor rejection, rollback and list shifts; source nonexistent switches removed |
| Resolve-GraphForJsonArray | GraphUtilities.ResolveGraphForJsonArray(conductionSignal,plan,itemSignal,sourcePath="%.@",graphName=null) → operation Signal with Graph Result | BuildersAndForks: defaults, explicit source/NamePath, original jacket, empty input, missing ID, duplicate ID last wins with Warning |
| Resolve-PathGraphForJsonArray | GraphUtilities.ResolvePathGraphForJsonArray(conductionSignal) → operation Signal with Graph Result | DeclarativeBuilderDiscoversEveryPlanLocation; PlanDiscoveryUsesSourcePriority; BuildersAndForks: discovery order %.%.%.@.Plan, %.@.Plan, %.%.@.Plan; SourcesWirePathTemplate default {0}, mandatory token, formatting errors, SourcesIdentifierWirePath; no inactive cross-reference linking claimed |
| Resolve-GraphPlanInjectionContext | GraphUtilities.ResolveGraphPlanInjectionContext(parentPlan,plan,allPlans,signal,parentItem,dynamic) → operation Signal with InjectionContext | InjectionAndArbitraryPayloadGraphs; ParentTargetCompositionAndSourceTemplates: Dynamic default source, expanded source templates, composed parent target, jacket fallback; TargetSignal is resolved node, GraphPointer its Graph pointer; punctuation IDs quoted. allPlans/signal retained for source signature compatibility |
| New-SignalPointerFork | GraphUtilities.NewSignalPointerFork(sourceSignal,name,reversePointer=null,targetGraph=null,collisionAction=PreserveTarget,excludeKeys=null,copyJacket=false,copyResult=false) → operation Signal with new Signal Result | BuildersAndForks: new containers/shared registered Signals, copies, exclusions, supplied target, all collisions; Error prevalidates before writes |
| Convert-JsonToSignalGraph | GraphUtilities.ConvertJsonToSignalGraph(signal) → operation Signal with Root Signal Result | InjectionAndArbitraryPayloadGraphs: object/scalar/null/root/nested/mixed arrays and dictionaries; original payload references retained; cycles rejected; source root-array/duplicate registration defects repaired |

## Common path and mutation contract

Symbols are %=Jacket, *=Pointer, @=Result, #=Grid, ~=Control, !=ReversePointer. `$` returns Graph.Signal, preserves Signal self, or accesses a literal Signal member on other containers. Quoted segments are literal even when they contain symbols, dots, commas, carets, or brackets; use doubled matching quotes to escape quotes. Dot/comma/caret splitting happens only outside quotes and brackets. Provisional `:`, `&`, `|` syntax is rejected. Fallback candidates skip nulls but preserve false, zero and empty strings. Failure severity and tags are caller-controlled. `HasResult` means non-null, even when an explicitly supplied null default succeeds.

Arrays support dot indexes, property[index], first Name match, and property=value selection. Filters are conjunctive; =/!= use ordinal ignore-case string comparisons, ~= uses case-sensitive wildcard matching, ~=i uses ignore-case matching. Filter results always remain lists, including zero and one match. Terminal Signals retain identity; use @ or GetResult(true) to unwrap.

XPath tails support normal XPath and the source mini-language (`xml^Telemetry.Data[Name=Trace]`). XML is converted individually per selected node; none → null/default/failure, one → object, many → list. Attribute keys start with @. DTDs and external XML resolution are prohibited.

Mutation paths have a single candidate, no XPath tail, and writable member/dot-index targets. Selection/filter segments may navigate parents; final bracket targets are rejected, so write array indexes with dots. Grid raw values are wrapped, supplied Signals retain identity. Missing pointer/result/grid intermediates become Graph/ordered dictionary/Signal respectively. Append requires an existing mutable dictionary or writable POCO and shallow-merges incoming dictionary or POCO properties, incoming values win. POCO property/type compatibility is checked before setters run. Missing removals succeed. Moves remove first, then apply destination list indexes to the resulting list; self moves do nothing. Dictionary/list/graph/Signal journal rollback preserves supported container contents and identities on failure. Immutable values reject mutation. POCO moves are rejected before writes; ordinary POCO setter exceptions are returned as operation errors without promising reversal of arbitrary setter side effects.

## Serialization and evidence

Legacy Signal.ToJson retains Level, LevelName, Entries and CriticalSummary and adds supported Signal data members. Typed Signal<T> JSON remains compatible with JsonConvert.DeserializeObject<Signal<T>> including nested POCO/collection results. Graph-aware Signal.ToGraphJson / Graph.ToJson use `{format:"SignalGraph",version:1,root:{ref:"n0"},nodes:[...]}`. Node kinds are signal and graph; payload dictionaries and arrays use separate kind/items wrappers, so dictionary keys cannot impersonate references. Shared Signal/Graph references are IDs. Signal identity/name/timestamps/level/tags/meta/result/jacket/pointer/control, entries and ordered registrations persist. Reverse pointers and entry owners are omitted and restored as null. Ordinary payload object identity and CLR POCO types are not persisted; payloads reconstruct as ordered dictionaries/lists/scalars. No runtime type activation is used. Unknown kinds, duplicate IDs/keys, invalid members/enums, malformed JSON and nesting over 64 fail. Direct Signal.FromJson throws a JSON exception; Graph.FromJson returns a failed operation Signal.

Arbitrary payload graph construction returns Root for every payload shape. Object children use property keys; array children use stable [0], [1], … names local to their parent graph. Every node.Result keeps its original payload object. No property names are split as paths while constructing graphs.

[powershell-scalars.json](Tests/fixtures/powershell-scalars.json) is explicitly labeled probed parity. [Probe-PowerShell.ps1](Tests/tools/Probe-PowerShell.ps1) repeats those observations against the actual module. Source missing/null omitted-default behavior, XML/filter/serialization gaps, graph construction fixes, transactional moves and corrected ownership are documented repairs rather than proven source parity. Tests named above assert both supported parity and deliberate repairs; no claim is made that the broken manual PowerShell mutation scripts are an oracle.

## Verification

From the repository root:

```powershell
dotnet build Src/CSharp/SignalGraph.csproj -c Release
dotnet test Tests/SignalGraph.Tests/SignalGraph.Tests.csproj -c Release
dotnet pack Src/CSharp/SignalGraph.csproj -c Release --no-build
pwsh -File Tests/tools/Test-Package.ps1
# Optional source characterization:
pwsh -File Tests/tools/Probe-PowerShell.ps1
```

The isolated consumer restores the local nupkg into its own temporary package cache, compiles legacy inferred factories/null logging, writes and resolves graph paths, and round-trips graph JSON. Tests and package build do not publish. Existing publication conditions are unchanged.


## Implementation review regressions

The maintained [ReviewerRepros](Tests/SignalGraph.Tests/ReviewerRepros.cs) and [ReviewerDepthRepro](Tests/SignalGraph.Tests/ReviewerDepthRepro.cs) suites cover all six first-review findings: nested POCO/JToken serialization, typed/base/interface Result identity after assignment, reverse-pointer and Graph.Signal rollback, iterative lineage through collection cycles, matching writer/reader depth boundaries, and doubled single/double quotes in filters. Metadata container rollback and the existing quoted-ancestor move guard are included.

Generic Result conversion occurs once during assignment through either the typed property or base Signal property, so subsequent mutations and all interface/base views share one backing instance. Lineage traversal is iterative and deduplicates enumerable containers as well as Signals, preserving source depth-first order. Rollback snapshots follow ReversePointer, central Graph.Signal, and Signal/entry metadata collection edges with reference-cycle guards.

Graph JSON depth is measured in semantic graph/payload edges, starting at zero for the root; envelope, items and tuple wrappers do not add semantic depth. The maximum is 64 edges, so a root Signal containing 63 nested dictionaries or arrays and a scalar leaf round-trips; the next level is rejected. The structural JSON reader has a separate bounded maximum of 208 levels to accommodate those wrappers. Payload JObject/JArray/JValue instances are normalized by JSON kind, never treated as arbitrary enumerable properties.

The follow-on [rollback regressions](Tests/SignalGraph.Tests/FollowupReviewTests.cs) cover complete built-in writable contracts: Signal scalar fields and collection references, entry scalar/enum/Guid/owner/exception/metadata references, and Graph.Signal/ReversePointer. All built-in public writable instance members are snapshotted, rather than a selected slot list. Moves involving custom subclass properties are rejected before writes because their setter effects cannot be guaranteed transactional. Static members (including the global Logger) are outside path access. POCO setter limitations remain unchanged.
