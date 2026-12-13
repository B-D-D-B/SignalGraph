# 3.0.0 source/API map

The PowerShell embedded and standalone Signal/SignalEntry/Graph classes were inspected; they match after whitespace normalization. All fourteen utilities are implemented. The earlier compatibility-first CONVERSION_PLAN.md is historical and superseded by POWERSHELL_CONVENTIONS_PLAN.md for public APIs. Existing repairs remain intentional extensions, not claims that broken source behavior works. Graph.Complete remains unchanged.

Tests below refer to [CanonicalTests](Tests/SignalGraph.Tests/CanonicalTests.cs), [ContractTests](Tests/SignalGraph.Tests/ContractTests.cs), [EdgeTests](Tests/SignalGraph.Tests/EdgeTests.cs), [ReviewerRepros](Tests/SignalGraph.Tests/ReviewerRepros.cs), [ReviewerDepthRepro](Tests/SignalGraph.Tests/ReviewerDepthRepro.cs), and [FollowupReviewTests](Tests/SignalGraph.Tests/FollowupReviewTests.cs).

## Public class methods and overloads

| Source | Canonical C# mapping/defaults/return | Evidence/repair |
|---|---|---|
| Signal.Start(name); Start(name,reversePointer=null); Start-Signal | Signal.Start(string); Start(string,object) → Signal, initially Information/no result | NamedFactoryAndExplicitTypedPresence; fresh native PS smoke; no inferred result factories |
| Signal fields/timestamps/tags/Meta/Result/Jacket/Pointer/ReversePointer/Control | same names; Level textual; Id generated; optional Signal<T> shares Result backing | NamedFactoryAndExplicitTypedPresence; GenericCoherence; no auto-created typed results |
| get_EmojiTag; get_MetaContent | EmojiTag; MetaContent properties | CoreAccessorsTagsMetadataAndWrappers; SourceEntryConstructionAndComparer; pure getters |
| CreateGraph; Resolve-Graph | Signal.CreateGraph / Graph.ResolveGraph → Graph, sets Pointer | GraphRegistrationAndCompletion |
| AddTag; GetTags; AddProperty; GetProperty; SetMeta | same names; GetTags → string[], properties return object | CoreAccessorsTagsMetadataAndWrappers; case-insensitive deduplication |
| LogMessage 2/3/4 args | LogMessage(string level,string message[,string[] tags[,Exception exception]]) → this Signal | CanonicalizationRecoveryAndInterfaceArity; PS smoke; all explicit CLR arities |
| Information/Warning/Critical 1/2 args; Critical 3 args | LogInformation/LogWarning/LogCritical(string message[,string[] tags]); LogCritical(string,string[],Exception) → this Signal | EveryLoggerReturnsSameSignal; PS smoke null/empty/string-array tags; ErrorRecord.Exception at boundary |
| LogVerbose; LogRetry; LogDiagram; LogRecovery; LogMute | same names → this Signal | EveryLoggerReturnsSameSignal; LoggingAndMergeSemantics; ordered recovery/mute, Information tag shortcuts |
| UpdateLevel(newLevel,tags) | UpdateLevel(string); UpdateLevel(string,string[]) → void | InvalidSeverityNeverMutatesState; CanonicalizationRecoveryAndInterfaceArity; central validation |
| Failure(); Success() | same methods → bool | CanonicalizationRecoveryAndInterfaceArity; exact Critical equality |
| MergeSignal(signals); MergeSignal(signals,includeFilter,excludeFilter) | same signatures → this Signal | LoggingAndMergeSemantics; null/self safe, include filter repaired, entry owner unchanged |
| MergeSignalAndVerifyFailure(signals) | same → bool | LoggingAndMergeSemantics |
| MergeSignalAndVerifySuccess 1/2/3 args | (Signal[][,bool muteCritical[,string muteMessage]]) → bool | LoggingAndMergeSemantics; PS smoke; false after muted critical operation |
| GetEntries | List<SignalEntry> | CoreAccessorsTagsMetadataAndWrappers |
| SetResult 1/2; GetResult 0/1; HasResult | explicit CLR overloads; unwrap=false; void/object/bool | CoreAccessorsTagsMetadataAndWrappers; GenericCoherence; nested Signals retained unless explicit unwrap; cycles guarded |
| HasPointer/GetPointer/SetPointer | same; setter → operation Signal Result=this | CoreAccessorsTagsMetadataAndWrappers; setter unwraps |
| GetReversePointer/SetReversePointer | same; setter → operation Signal Result=this | CoreAccessorsTagsMetadataAndWrappers; retains reference |
| HasJacket/GetJacket/SetJacket | same; setter → operation Signal Result=this | CoreAccessorsTagsMetadataAndWrappers; null preserves prior jacket |
| HasJacketResult/GetJacketResult 0/1/SetJacketResult | same; getter unwrap=false; setter returns jacket Signal | CoreAccessorsTagsMetadataAndWrappers; missing jacket created |
| SetControl/HasControl/GetControl 0/1 | same; GetControl(bool returnSelfForNullControl) → object | CoreAccessorsTagsMetadataAndWrappers |
| GetResultSignal/GetPointerSignal/GetReversePointerSignal/GetJacketSignal | operation Signal; slots Result/Pointer/ReversePointer/Result | CoreAccessorsTagsMetadataAndWrappers; missing values fail |
| GetLineage | Signal[] | LineageHandlesCollectionCyclesAndDeepChains; iterative/container cycle safe |
| SignalEntry constructors | no-arg and source 3/4/5/6 args; owner,level,message,tags,exception,meta | SourceEntryConstructionAndComparer; PS smoke; Meta.Type, nonempty tag metadata, diagnostic exceptions, normalized message, timestamps |
| SignalEntry fields | Level/Tags/Message/Exception/CreatedDate/ModifiedDate/LastModifiedDate/CreatedBy/LastModifiedBy/IsReadOnly/Signal/Meta | SourceEntryConstructionAndComparer; no Nature/Version/MessageFull |
| SignalEntry.ContainsTag/AddTag/AddProperty/ProcessException | same methods | LoggingAndMergeSemantics; SourceEntryConstructionAndComparer |
| SignalEntry.get_LevelValue/get_MetaContent/get_EmojiTag | LevelValue/MetaContent/EmojiTag properties | SourceEntryConstructionAndComparer; ordinal 0/1/2/3; pure emoji incl SignalType adornment |
| SignalEntry.RemoveLeadingEmoji; Remove-LeadingEmoji; Resolve-StartsWithEmoji | SignalEntry.RemoveLeadingEmoji / Emoji.RemoveLeadingEmoji / Emoji.ResolveStartsWithEmoji | LoggingAndMergeSemantics; surrogate emoji detection repaired |
| Graph.Start(name=Graph,reversePointer=null,setPointer=false) | same → operation Signal Result=Graph | GraphRegistrationAndCompletion; graph central Signal initialized |
| Graph.Finalize | Graph.Complete → operation Signal | GraphRegistrationAndCompletion; explicit authorized naming exception |
| RegisterSignal/UnRegisterSignal/RegisterResultAsSignal/GetKeys/Resolve | same → operation Signals except object[] keys | GraphRegistrationAndCompletion; ordered ignore-case registrations, last wins Warning, original spelling/position preserved |
| CreateGraphForSignal | Graph, sets signal.Pointer | GraphRegistrationAndCompletion; source nonexistent Graph property repaired |
| Graph.ToJson(ignoreInternalObjects=false)/FromJson(json,ignoreInternalObjects=false) | string / operation Signal; bool accepted but safe v2 schema fixed | GraphV2TextLevelsAndV1Diagnostic; GraphSerializationIdentityValidationAndLegacy (name retained for repair coverage) |
| Signal.ToJson/FromJson | acyclic DTO string / Signal; malformed input throws JSON exception | ActualPowerShellAcyclicFixtureReadsAndWritesCanonicalFields; OrdinaryDtoNestedSignalsAreExplicitAndPayloadsCannotMasquerade |

ISignal exposes canonical instance methods, untyped slots/Result, textual Level and List<SignalEntry>; ISignal<T> explicitly hides Result; ISignalEntry exposes the source fields/tag/meta APIs. Factories remain class-only. SignalEntryComparer compares CreatedDate/Message/Level with null safety. Old feedback interfaces/enums/Nature/Version/threshold checks and Named/StartSignal/LogParity are removed. Optional explicit ILogger methods use canonical entry creation; LoggerAdapterUsesCanonicalPipeline covers tag/severity mapping.

## Every utility

| Source utility | C# API/defaults/return | Behavioral test |
|---|---|---|
| Convert-ToDictionary | GraphUtilities.ConvertToDictionary(IEnumerable,keyProperty=Name,valueProperty=null,valueSelector=null,caseSensitive=false,onDuplicate=Overwrite) → Dictionary<string,object> | RowIndexingAllPolicies: whole row/property/delegate precedence, four collisions, case modes, whitespace/absent key, scalar/fixed-array append repair |
| Resolve-PathFromDictionary | SignalPath.Resolve(source: root, path: path, defaultValue: PathDefault.Supplied(value), missingSeverity: null, signalTags: null) → PathResolution | NativeValuePathTests; canonical presence and diagnostic ownership |
| Resolve-InnerPathFromDictionary | SignalPath.Resolve; explicit Status/Signal handling | NativeValuePathTests |
| Invoke-ParseFilterSegment | PathSyntax.ParseFilterSegment → FilterSegment | SelectorsFiltersAndXml; EscapedFilter |
| Get-ResolvedValueFromPathSignal | SignalPath.Resolve → PathResolution | NativeValuePathTests |
| Resolve-PathHydration | HydrationPath.Expand(compactPath: path, signalFirst: true) → Signal | PathsQuotesFallbackNullsAndSymbols |
| Add-PathToDictionary | Mutations.AddPathToDictionary(root,path,value,addStyle=null) → operation Signal | MutationsRollbackIdentityAndLists; MutationQuotedSymbolsAndTransactionalFailures; AppendSupportsWritablePocoHosts |
| Remove-PathFromDictionary | Mutations.RemovePathFromDictionary(root,path) → operation Signal | MutationsRollbackIdentityAndLists; immutable removal rejection |
| Move-PathInDictionary | Mutations.MovePathInDictionary(root,source,destination) → operation Signal | MutationsRollbackIdentityAndLists; JsonKeepsDateLikePayloadStringsAndMoveRejectsAliasedDescendants; FollowupReviewTests built-in scalar/reference rollback |
| Resolve-GraphForJsonArray | GraphUtilities.ResolveGraphForJsonArray(conduction,plan,itemSignal,sourcePath=%.@,graphName=null) → operation Signal Graph Result | BuildersAndForks defaults/explicit SourcePath/NamePath, empty/missing/duplicate IDs, original jacket |
| Resolve-PathGraphForJsonArray | GraphUtilities.ResolvePathGraphForJsonArray(conduction) → operation Signal Graph Result | DeclarativeBuilderDiscoversEveryPlanLocation; PlanDiscoveryUsesSourcePriority; BuildersAndForks template default/explicit/missing token/format errors/ID path |
| Resolve-GraphPlanInjectionContext | GraphUtilities.ResolveGraphPlanInjectionContext(parentPlan,plan,allPlans,signal,parentItem,dynamic) → operation Signal InjectionContext | InjectionAndArbitraryPayloadGraphs; ParentTargetCompositionAndSourceTemplates; Dynamic default, templates, parent composition, jacket fallback, quoted IDs, actual resolved TargetSignal/GraphPointer |
| New-SignalPointerFork | GraphUtilities.NewSignalPointerFork(source,name,reversePointer=null,targetGraph=null,collisionAction=PreserveTarget,excludeKeys=null,copyJacket=false,copyResult=false) → operation Signal new Signal Result | BuildersAndForks; all collisions, prevalidation, shared registered identity/new containers, options/exclusions |
| Convert-JsonToSignalGraph | GraphUtilities.ConvertJsonToSignalGraph(signal) → operation Signal Root Signal Result | InjectionAndArbitraryPayloadGraphs; null/scalar/object/dictionary/root/nested/mixed arrays, original payload refs, stable Root/local [index] names, payload cycles rejected |

The manifest dot-sources all utilities; explicit exports omit Invoke-ParseFilterSegment and internal Resolve-Graph/Resolve-StartsWithEmoji helpers, though C# exposes their ports. Build-generation scripts remain tooling. Inactive source cross-reference linking is not claimed. Foundation wrappers remain external and unmodified.

## Wire/behavior evidence

Textual names canonicalize through one Severity.Validate implementation. Legacy source LevelId is omitted; tags replace old numeric Retry/Verbose/Sensitive severity categories. Direct null/numeric/unknown severity inputs reject before mutation; mutation operations return failure and restore prior state. There is no max-history recalculation to undo recovery.

Ordinary DTO persists current Signal/entry fields, omits ReversePointer/entry owner and retains safe exception diagnostics in Meta. Payload dictionaries keep plain fields; nested Signals require explicit `$signalGraphDto` marker wrappers, with reserved-key dictionary escaping. Nested unmarked source objects remain dictionaries. Graph values/cycles require graph serialization. Actual [powershell-acyclic.json](Tests/fixtures/powershell-acyclic.json) is produced by [New-PowerShellFixture.ps1](Tests/tools/New-PowerShellFixture.ps1) using the real exported PS module, with entry owner nulled before serialization; source stale LevelId is ignored and original result/meta shapes tested. [powershell-scalars.json](Tests/fixtures/powershell-scalars.json) records probed scalar parity. This is distinct from [graph-v2-repair.json](Tests/fixtures/graph-v2-repair.json), an explicitly documented native repair/extension fixture.

Graph envelope version 2 uses textual level/current entries and node IDs, preserves shared Signal/Graph refs/cycles and ordered registration, omits reverse pointers/entry owners and rejects version 1 with an explicit diagnostic. Ordinary payload identity/CLR type activation are excluded. Nested POCO/JToken normalization and date-like strings are tested. Semantic depth is 64 edges; wrapper structure has bounded 208 wire depth. ReviewerDepthRepro checks 24 and boundary 63 nested payload levels plus next-edge writer/reader rejection.

Quoted path punctuation/symbols remain literal. Symbols %=Jacket,*=Pointer,@=Result,#=Grid,~=Control,!=ReversePointer,$=Graph.Signal/Signal self. Provisional :, &, | reject. Filters are conjunctive, =/!= ignore-case, ~= case-sensitive wildcard, ~=i ignore-case; nonempty filter results retain list shape; unmatched filters are Missing. XPath tails return null/one/list converted values, external resolution/DTDs prohibited. Final mutation targets use member/dot indexes; no fallback/XPath writes. Moves use destination indexes after source removal, reject ancestor/aliased descendants, retain identity, and rollback complete built-in writable Signal/entry/Graph state plus dictionary/list contents. POCO/custom subclass transactional members reject; arbitrary ordinary setter side effects are outside guarantees.

Release build/test/pack, isolated 3.0.0 package consumer and fresh-process native PowerShell caller are required. Native PS smoke exercises exact overload binding/null/empty tags/exceptions/return identity and does not load PSLog wrappers. Optional original-source characterization remains separate. No claims of PowerShell Graph serializer parity are made.

Null Tags assignments normalize to empty collections on Signal and SignalEntry; null Signal.Entries assignments also normalize to empty. AddTag can initialize/reuse them safely. Ordinary DTO Entries may be omitted/null to represent no entries; any present non-null value must be an array of valid entry objects with textual severity. Malformed entries/items reject with JsonException instead of dropping feedback. Both serializers and filtered merge behavior are covered in CanonicalReviewTests.

## Breaking path mapping, 2026-12-09

Current candidate 3.0.1-missingpolicy.20261209.1 retains the typed SignalLevel API and removes the old Paths class. Historical signalpath .3 and signallevel .1 evidence remains at its original scope. [Migration and named examples](MIGRATION_3.0.md#explicit-paths--breaking-candidate-2026-12-09) define Resolve/Set/Remove/Append/Move, result accessors and exact diagnostic ownership. NativeValuePathTests covers present-null/default distinctions, ordered alternatives, severity/logger counts, accessor carriers, strict mutation policies and residual setter writes. Existing IDictionaryMutationTests, MutationsRollbackIdentityAndLists, InvalidEntrySeverityRollsBackEarlierAppendWrites and quoted/move suites retain legacy Mutations regressions. Earlier conversion observations remain historical; they are not acceptance of this candidate.

The additive .3 path result includes immutable MissingFilterArrays (CandidatePath/Segment/ArrayKey) for actually visited absent filter-array members, including earlier alternatives before a later Found. NativeValuePathTests covers ordered contexts, absent versus null/empty/unmatched arrays, unchanged errors/defaults and immutable snapshots. Domain severity remains with the consuming operation; see the detailed migration usage.

The missing-policy amendment normalizes omitted/NotSpecified to Critical only after validation at Resolve and Mutations.Apply. Ordinary Missing/Defaulted and UnchangedMissing each retain one Critical diagnostic/event, including defaults; explicit concrete selections and strict no-owner accessors remain intact. SignalLevelTests and the native PowerShell binding fixture cover default/selected policy, ownership and retained identity. Original PowerShell Resolve-GraphForJsonArray NamePath with Default=Name supplies the evidence for the explicit Information selection through the existing graph operation owner. Required graph lookups and ambiguous plan discovery stay Critical; the severity-free legacy Remove terminal quiet/no-op contract stays unchanged. [Current delivery](MIGRATION_3.0.md#missing-policy-delivery--2026-12-09) identifies the new candidate.
